#!/usr/bin/env python3
"""Exercise authenticated ORC object reuse through independent real CLI processes."""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import sqlite3
import subprocess
import sys
from concurrent.futures import ThreadPoolExecutor
from contextlib import closing
from dataclasses import asdict, dataclass
from pathlib import Path
from time import perf_counter_ns
from typing import Any

from type_fixtures import fixtures
from types_matrix import CliImage, digest, freeze_cli, read_profile

HERE: Path = Path(__file__).resolve().parent
ROOT: Path = HERE.parents[2]
sys.path.insert(0, str(HERE.parent / "Corpus"))
from collections_workloads import _dedup, _inventory
from compute import _hysteresis


@dataclass(frozen=True)
class Workload:
    source: str
    stdin: str
    expected: str


def workload(name: str, work: Path, size: int) -> Workload:
    generate = {
        "signal-hysteresis": _hysteresis,
        "set-dedup": _dedup,
        "bplus-inventory": _inventory,
    }
    if name in generate:
        fixture = generate[name](work, size, 503)
        return Workload(fixture.source, fixture.stdin, fixture.stdout)
    fixture = next(value for value in fixtures(size) if value.name == name)
    return Workload(fixture.source, f"{size}\n", fixture.expected)


def command(image: CliImage, arguments: list[str]) -> list[str]:
    return [
        *([image.host] if image.host else []),
        image.executable,
        "--no-config",
        "--color",
        "never",
        *arguments,
    ]


def prepare(image: CliImage, work: Path, data: Workload) -> tuple[Path, Path]:
    work.mkdir(parents=True)
    source = work / "workload.msync"
    artifacts: list[Path] = []
    for variant, text in (
        ("original", data.source),
        ("changed", data.source + '\n$std::io::println("cache-variant");\n'),
    ):
        source.write_text(text, encoding="utf-8")
        portable, bound = work / f"{variant}.mso", work / f"{variant}.mexe"
        for arguments in (
            ["compile", "-O2", source.name, "-o", portable.name],
            ["bind-ir", portable.name, "-o", bound.name],
        ):
            result = subprocess.run(
                command(image, ["--no-telemetry", *arguments]),
                cwd=work,
                capture_output=True,
                check=False,
                timeout=180,
                env={**os.environ, "MSYNC_JIT_CACHE": "off"},
            )
            if result.returncode or result.stderr:
                raise RuntimeError(
                    f"Preparation failed: {result.args!r}: {result.stdout!r}; {result.stderr!r}"
                )
        portable.unlink()
        artifacts.append(bound)
    source.unlink()
    return artifacts[0], artifacts[1]


def observations(path: Path) -> dict[str, Any]:
    with closing(sqlite3.connect(path.as_uri() + "?mode=ro", uri=True)) as sql:
        rows = sql.execute("SELECT id,name,status FROM spans").fetchall()
        attributes: dict[int, dict[str, str]] = {}
        metrics: dict[int, dict[str, int]] = {}
        for record, key, value in sql.execute(
            "SELECT record_id,key,value FROM attributes"
        ):
            attributes.setdefault(record, {})[key] = value
        for record, key, value in sql.execute(
            "SELECT record_id,key,value FROM metrics"
        ):
            if record in attributes:
                metrics.setdefault(record, {})[key] = int(value)
    return {
        "cache": [
            {
                "name": name,
                "status": status,
                "attributes": attributes.get(record, {}),
                "metrics": metrics.get(record, {}),
            }
            for record, name, status in rows
            if name.startswith("hpir.llvm.cache.")
        ],
        "compile": sum(name == "hpir.llvm.compile" for _, name, _ in rows),
        "load_objects": sum(name == "hpir.llvm.load_objects" for _, name, _ in rows),
    }


def execute(
    image: CliImage,
    artifact: Path,
    data: Workload,
    work: Path,
    name: str,
    store: Path | str | None,
    *,
    profile: bool = True,
    expected: str | None = None,
    xdg: Path | None = None,
) -> dict[str, Any]:
    database = work / f"{name}.sqlite"
    environment = dict(os.environ, MSYNC_JIT="llvm")
    environment.pop("MSYNC_JIT_CACHE", None)
    if store is not None:
        environment["MSYNC_JIT_CACHE"] = str(store)
    if xdg is not None:
        environment["XDG_CACHE_HOME"] = str(xdg)
    flags = (
        ["--telemetry-db", str(database), "--telemetry-level", "diagnostics"]
        if profile
        else ["--no-telemetry"]
    )
    argv = command(image, [*flags, "run", str(artifact)])
    started = perf_counter_ns()
    result = subprocess.run(
        argv,
        cwd=work,
        input=data.stdin,
        capture_output=True,
        text=True,
        encoding="utf-8",
        check=False,
        timeout=180,
        env=environment,
    )
    row: dict[str, Any] = {
        "name": name,
        "command": argv,
        "cwd": str(work),
        "cache_policy": str(store) if store is not None else "default",
        "exit_code": result.returncode,
        "stdout": result.stdout,
        "stderr": result.stderr,
        "elapsed_ms": (perf_counter_ns() - started) / 1e6,
        "recording": profile,
    }
    if (
        result.returncode
        or result.stderr
        or result.stdout != (data.expected if expected is None else expected)
    ):
        raise RuntimeError(f"CLI oracle failure: {row!r}")
    if profile:
        summary = read_profile(database, "llvm")
        summary["logical_flow_records"] = len(summary.pop("logical_flow"))
        row.update(observations(database), profile=summary)
    return row


def reads(row: dict[str, Any]) -> list[dict[str, Any]]:
    return [value for value in row["cache"] if value["name"] == "hpir.llvm.cache.read"]


def expect(row: dict[str, Any], outcome: str, reason: str | None = None) -> None:
    found = reads(row)
    assert len(found) == 1 and found[0]["attributes"].get("cache.outcome") == outcome, (
        row
    )
    if reason is not None:
        assert found[0]["attributes"].get("cache.reason") == reason, row
    assert row["compile"] == (1 if outcome == "miss" else 0), row
    assert row["load_objects"] == (1 if outcome == "hit" else 0), row
    assert row["profile"]["metrics"].get("machine_instructions", 0) > 0, row


def entries(store: Path) -> dict[str, str]:
    return {
        path.name: digest(path)
        for path in sorted(store.iterdir())
        if re.fullmatch(r"object-[0-9a-f]{2}", path.name)
    }


def entry_keys(store: Path) -> set[str]:
    return {
        path.read_bytes()[8:40].hex()
        for path in store.iterdir()
        if re.fullmatch(r"object-[0-9a-f]{2}", path.name)
    }


def private_store(store: Path) -> None:
    assert (store / "local-key").stat().st_size == 32
    assert all(
        path.name == "local-key" or re.fullmatch(r"object-[0-9a-f]{2}", path.name)
        for path in store.iterdir()
    ), store
    if os.name != "nt":
        assert store.stat().st_mode & 0o077 == 0
        assert all(path.stat().st_mode & 0o077 == 0 for path in store.iterdir())


def exercise(
    image: CliImage,
    root: Path,
    name: str,
    size: int,
    workers: int,
    result: dict[str, Any],
) -> None:
    work = root / name
    data = workload(name, work, size)
    original, changed = prepare(image, work / "program", data)
    launch = work / "unrelated"
    launch.mkdir()
    store = work / "cache"
    records: list[dict[str, Any]] = []
    result.update(
        status="running",
        source_sha256=hashlib.sha256(data.source.encode()).hexdigest(),
        original_sha256=digest(original),
        changed_sha256=digest(changed),
        records=records,
    )

    def run(
        label: str,
        artifact: Path = original,
        cache: Path | str | None = store,
        *,
        profile: bool = True,
        expected: str | None = None,
        xdg: Path | None = None,
    ) -> dict[str, Any]:
        row = execute(
            image,
            artifact,
            data,
            launch,
            label,
            cache,
            profile=profile,
            expected=expected,
            xdg=xdg,
        )
        records.append(row)
        return row

    cold, hit = run("cold"), run("hit")
    expect(cold, "miss", "empty-slot")
    expect(hit, "hit")
    if name in ("bplus-inventory", "set-dedup"):
        assert hit["profile"]["metrics"].get("machine_allocations_ready", 0) > 0, hit
    assert (
        cold["profile"]["logical_flow_sha256"] == hit["profile"]["logical_flow_sha256"]
    )
    before = entries(store)
    disabled = run("disabled", cache="off")
    assert (
        disabled["compile"] == 1
        and disabled["load_objects"] == 0
        and not reads(disabled)
    ), disabled
    assert any(
        value["attributes"].get("cache.reason") == "configured-off"
        for value in disabled["cache"]
    ), disabled
    assert entries(store) == before
    unavailable = work / "not-a-directory"
    unavailable.write_bytes(b"receiver-owned sentinel")
    skipped = run("unavailable-store", cache=unavailable)
    assert (
        skipped["compile"] == 1 and skipped["load_objects"] == 0 and not reads(skipped)
    ), skipped
    assert any(
        value["attributes"].get("cache.reason") == "store-unavailable"
        for value in skipped["cache"]
    ), skipped
    assert unavailable.read_bytes() == b"receiver-owned sentinel"

    changed_expected = data.expected + "cache-variant\n"
    altered = run("changed-cold", changed, expected=changed_expected)
    expect(altered, "miss")
    assert reads(altered)[0]["attributes"].get("cache.reason") in (
        "empty-slot",
        "different-key",
    )
    expect(run("changed-hit", changed, expected=changed_expected), "hit")
    run("restore-original")
    observed = run("original-rehit")
    expect(observed, "hit")

    observed_keys = entry_keys(store)
    run("uninstrumented-cold", profile=False)
    assert entry_keys(store) != observed_keys, (
        "Observed and unobserved machine code must have different identities"
    )
    unobserved_entries = entries(store)
    run("uninstrumented-hit", profile=False)
    assert entries(store) == unobserved_entries
    run("observed-restored")
    expect(run("observed-rehit"), "hit")

    slot = reads(observed)[0]["metrics"]["cache.slot"]
    target = store / f"object-{slot:02x}"
    damaged = bytearray(target.read_bytes())
    at = len(damaged) // 2
    assert 48 <= at < len(damaged) - 32
    damaged[at] ^= 0x80
    target.write_bytes(damaged)
    corruption = run("corrupt-refresh")
    expect(corruption, "miss", "entry-authentication")
    assert any(
        value["attributes"].get("cache.outcome") == "stored"
        for value in corruption["cache"]
    ), corruption
    expect(run("refreshed-hit"), "hit")

    races = work / "concurrent-cache"
    with ThreadPoolExecutor(max_workers=workers) as pool:
        pending = [
            pool.submit(
                execute, image, original, data, launch, f"writer-{index}", races
            )
            for index in range(workers)
        ]
        writers = [future.result() for future in pending]
    records.extend(writers)
    assert any(row["compile"] for row in writers)
    for row in writers:
        outcome = reads(row)[0]["attributes"]["cache.outcome"]
        expect(row, outcome, "empty-slot" if outcome == "miss" else None)
    expect(run("concurrent-final", cache=races), "hit")
    with ThreadPoolExecutor(max_workers=workers) as pool:
        pending = [
            pool.submit(
                execute, image, original, data, launch, f"reader-{index}", races
            )
            for index in range(workers)
        ]
        readers = [future.result() for future in pending]
    records.extend(readers)
    for row in readers:
        expect(row, "hit")
    private_store(races)
    private_store(store)

    if os.name != "nt":
        xdg = work / "xdg"
        expect(run("default-cold", cache=None, xdg=xdg), "miss", "empty-slot")
        expect(run("default-hit", cache=None, xdg=xdg), "hit")
        private_store(xdg / "msync/llvm-cache")
    else:
        result["default_directory"] = (
            "Not asserted: Windows uses the actual account LocalApplicationData"
        )
    result["status"] = "complete"


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--binary", type=Path, required=True)
    parser.add_argument("--dotnet", type=Path)
    parser.add_argument("--work", type=Path, required=True)
    parser.add_argument(
        "--case",
        choices=(
            "signal-hysteresis",
            "word32",
            "string",
            "set-dedup",
            "bplus-inventory",
        ),
        action="append",
    )
    parser.add_argument("--size", type=int, default=1024)
    parser.add_argument("--workers", type=int, default=4)
    args = parser.parse_args()
    work = args.work.resolve()
    if (
        not work.is_relative_to(ROOT / ".temp")
        or work.exists()
        or args.size < 1
        or args.workers < 1
    ):
        parser.error("Require new .temp work directory and positive size/workers")
    work.mkdir(parents=True)
    report: dict[str, Any] = {
        "status": "running",
        "measurement": "Independent-process functional/cache acceptance, not paired latency or throughput evidence. All profiles use diagnostics. Original source/object inputs are absent; observed/unobserved code identities stay separate.",
        "cases": [],
        "configuration": {
            key: str(value) if isinstance(value, Path) else value
            for key, value in vars(args).items()
        },
    }
    output = work / "result.json"
    try:
        image = freeze_cli(
            args.binary.resolve(),
            "current",
            work,
            args.dotnet.resolve() if args.dotnet else None,
        )
        report["image"] = asdict(image)
        for name in args.case or ("signal-hysteresis", "word32"):
            row: dict[str, Any] = {"case": name}
            report["cases"].append(row)
            exercise(image, work, name, args.size, args.workers, row)
            output.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
            print(
                f"PASS {name}: independent processes, exact oracle, cache identity/authentication, refresh and concurrency",
                flush=True,
            )
        report["status"] = "complete"
    except Exception as error:
        report.update(status="failed", error=str(error))
        raise
    finally:
        output.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
        print(output, flush=True)


if __name__ == "__main__":
    main()
