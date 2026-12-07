#!/usr/bin/env python3
"""Measure a real OpenSSH-selected download and replay the exact producer protocol."""

from __future__ import annotations

import argparse
import hashlib
import io
import json
import os
import shlex
import sqlite3
import statistics
import subprocess
import sys
import tarfile
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / "tests/support"))
from ssh_fixture import Fixture, lines


def digest(path: Path) -> str:
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def populate(source: Path, count: int, links: bool) -> dict[str, bytes]:
    source.mkdir()
    names = [f"file-{i:04d}.pick" for i in range(count)]
    names[:6] = [
        "--tag.pick",
        "prefix\n尾%0A.pick",
        r"path\r.pick",
        "MSYNC-END.pick",
        "=leading .pick",
        "CR\r.pick",
    ]
    payloads = {
        name: (b"\x00" + name.encode()) * (1 + i % 16) for i, name in enumerate(names)
    }
    if links:
        payloads = {
            name: f"../packages/app-{i:04d}/bin/tool".encode()
            for i, name in enumerate(names)
        }
    (source / "exclude.md").write_bytes(b"skip")
    for i, (name, data) in enumerate(payloads.items()):
        member = source / name
        if links:
            member.symlink_to(data.decode())
        else:
            member.write_bytes(data)
            member.chmod(0o640 | (0o100 if i % 9 == 0 else 0))
        stamp = 1_700_000_000_123_456_789 + i
        os.utime(member, ns=(stamp, stamp), follow_symlinks=False)
    return payloads


def verify(target: Path, source: Path, payloads: dict[str, bytes]) -> None:
    assert {p.name for p in target.iterdir()} == set(payloads) | {"receiver-only"}
    assert (target / "receiver-only").read_bytes() == b"retain"
    for name, data in payloads.items():
        src, dst = (source / name).lstat(), (target / name).lstat()
        target_file = target / name
        assert (
            os.fsencode(target_file.readlink())
            if target_file.is_symlink()
            else target_file.read_bytes()
        ) == data, name
        assert (src.st_mode, src.st_mtime_ns) == (dst.st_mode, dst.st_mtime_ns), name


def capture_wrapper(fixture: Fixture, control: Path) -> str:
    wrapper = fixture.root / "bin/ssh"
    original = wrapper.read_text()
    wrapper.write_text(
        "#!/bin/sh\nset -eu\nfor arg do last=$arg; done\n"
        f"printf '%s' \"$last\" > {shlex.quote(str(control / 'command'))}\n"
        f'tee {shlex.quote(str(control / "stdin"))} | /usr/bin/ssh "$@"\n'
    )
    return original


def cli(
    binary: Path,
    fixture: Fixture,
    env: dict[str, str],
    script: str,
    telemetry: Path | None = None,
) -> float:
    flags = (
        ["--telemetry-db", str(telemetry), "--telemetry-level", "diagnostics"]
        if telemetry is not None
        else ["--no-telemetry"]
    )
    start = time.perf_counter_ns()
    run = subprocess.run(
        [binary, "--no-config", *flags, "run", script],
        check=False,
        cwd=fixture.root,
        env=env,
        capture_output=True,
        timeout=180,
    )
    elapsed = (time.perf_counter_ns() - start) / 1e6
    if run.returncode or run.stderr:
        raise RuntimeError(f"{run.returncode}: {run.stderr.decode(errors='replace')}")
    return elapsed


def receiver(command: str, inputs: bytes, payloads: dict[str, bytes]) -> float:
    start = time.perf_counter_ns()
    run = subprocess.run(
        ["/bin/sh", "-c", command],
        input=inputs,
        capture_output=True,
        check=True,
        timeout=180,
    )
    elapsed = (time.perf_counter_ns() - start) / 1e6
    _, divider, archive = run.stdout.partition(b"\0\0")
    assert divider and not run.stderr
    with tarfile.open(fileobj=io.BytesIO(archive)) as tar:
        actual: dict[str, bytes] = {}
        for entry in tar:
            name = (
                entry.name.removeprefix("./").replace("%0A", "\n").replace("%25", "%")
            )
            if entry.issym():
                actual[name] = os.fsencode(entry.linkname)
                continue
            content = tar.extractfile(entry)
            assert content is not None
            actual[name] = content.read()
    assert actual == payloads
    return elapsed


def benchmark(args: argparse.Namespace) -> dict[str, object]:
    if args.count < 6 or args.pairs < 1:
        raise ValueError("use at least six files and one pair")
    os.sched_setaffinity(0, {args.cpu})
    output: Path = args.output.resolve()
    output.mkdir(parents=True, exist_ok=True)
    binaries: dict[str, Path] = {
        "control": args.control.resolve(),
        "candidate": args.candidate.resolve(),
    }
    samples: dict[str, list[float]] = {
        arm + "/" + task: [] for arm in binaries for task in ("cli", "producer")
    }
    stats: dict[str, object] = {}
    with Fixture(ROOT / ".temp/selector-perf") as fixture:
        source = fixture.root / "source"
        target = fixture.root / "target"
        target.mkdir()
        (target / "receiver-only").write_bytes(b"retain")
        payloads = populate(source, args.count, args.links)
        (fixture.root / "run.msync").write_text(
            f'let peer = ssh://Perf_Fixture; (peer @ "{source}"/<(?s)^.*\\.pick$>) -> ./target/;\n'
        )
        env = {
            **fixture.environment(),
            "MSYNC_SOURCE_CACHE": "off",
            "MSYNC_JIT_CACHE": "off",
        }
        replays: dict[str, tuple[str, bytes]] = {}
        for arm, binary in binaries.items():
            directory = output / arm
            directory.mkdir(exist_ok=True)
            original = capture_wrapper(fixture, directory)
            try:
                cli(binary, fixture, env, "run.msync")
            finally:
                (fixture.root / "bin/ssh").write_text(original)
            verify(target, source, payloads)
            command, body = (
                (directory / "command").read_text(),
                (directory / "stdin").read_bytes(),
            )
            replays[arm] = (command, body)
            receiver(command, body, payloads)
            stats[arm] = {"sha256": digest(binary), "name_protocol_bytes": len(body)}
        for round_id in range(args.pairs):
            order = tuple(binaries)
            for arm in order if round_id % 2 == 0 else reversed(order):
                for name in payloads:
                    if args.links:
                        (target / name).unlink()
                        (target / name).symlink_to("../wrong")
                    else:
                        (target / name).write_bytes(b"must be replaced")
                calls, log = len(lines(fixture.calls)), len(lines(fixture.log))
                samples[arm + "/cli"].append(
                    cli(binaries[arm], fixture, env, "run.msync")
                )
                verify(target, source, payloads)
                assert lines(fixture.calls)[calls:] == ["ssh"]
                auth = lines(fixture.log)[log:]
                assert sum("Accepted publickey for" in v for v in auth) == 1
                assert sum("Starting session:" in v for v in auth) == 1
            for arm in reversed(order) if round_id % 2 == 0 else order:
                samples[arm + "/producer"].append(receiver(*replays[arm], payloads))
        database = fixture.root / "candidate.sqlite"
        cli(binaries["candidate"], fixture, env, "run.msync", database)
        with sqlite3.connect(database) as db:
            stats["framing"] = db.execute(
                "SELECT value FROM attributes JOIN spans ON id=record_id "
                "WHERE name='transport.selection.write_names' AND key='selection.framing'"
            ).fetchall()
        assert stats["framing"] == [("nul_tar_list",)]
    p50 = {key: statistics.median(values) for key, values in samples.items()}
    return {
        "shape": "symlink-farm" if args.links else "regular-files",
        "count": args.count,
        "pairs": args.pairs,
        "cpu": args.cpu,
        "identity": stats,
        "samples_ms": samples,
        "p50_ms": p50,
        "speedup": {
            n: p50["control/" + n] / p50["candidate/" + n] for n in ("cli", "producer")
        },
    }


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--control", required=True, type=Path)
    parser.add_argument("--candidate", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument("--cpu", type=int, default=3)
    parser.add_argument("--links", action="store_true")
    parser.add_argument("--count", type=int, default=256)
    parser.add_argument("--pairs", type=int, default=5)
    args = parser.parse_args()
    data = benchmark(args)
    (args.output / "results.json").write_text(json.dumps(data, indent=2) + "\n")
    print(json.dumps(data, indent=2))


if __name__ == "__main__":
    main()
