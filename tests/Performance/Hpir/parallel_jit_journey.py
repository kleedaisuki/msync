#!/usr/bin/env python3
"""Check partitioned ORC execution and the linked-object cache on one bound artifact."""

from __future__ import annotations

import argparse
import gzip
import json
import os
import subprocess
from dataclasses import dataclass
from hashlib import sha256
from pathlib import Path
from typing import Any, cast


@dataclass(frozen=True)
class Case:
    binary: Path
    library: Path | None
    artifact: Path
    input: bytes
    expected: bytes
    work: Path
    launcher: Path | None = None

    def execute(
        self, name: str, mode: str, cache: str, payload: bytes | None = None
    ) -> tuple[subprocess.CompletedProcess[bytes], list[dict[str, Any]]]:
        trace = self.work / f"{name}.jsonl"
        env = os.environ | {"MSYNC_JIT": mode, "MSYNC_JIT_CACHE": cache}
        if self.library is None:
            env.pop("MSYNC_LLVM_LIBRARY", None)
        else:
            env["MSYNC_LLVM_LIBRARY"] = str(self.library)
        command: list[str | Path] = [] if self.launcher is None else [self.launcher]
        command += [
            self.binary, "--no-config", "--telemetry-level", "diagnostics", "--trace", trace, "run", self.artifact,
        ]
        input_file = self.work / f"{name}.stdin"
        input_file.write_bytes(self.input if payload is None else payload)
        with input_file.open("rb") as stdin:
            result = subprocess.run(
                command, cwd=self.work, env=env, stdin=stdin, capture_output=True,
                timeout=90, check=False,
            )
        (self.work / f"{name}.stdout").write_bytes(result.stdout)
        (self.work / f"{name}.stderr").write_bytes(result.stderr)
        if not trace.is_file():
            raise RuntimeError(f"No {name} trace from {self.binary}: exit {result.returncode}, stderr={result.stderr!r}")
        records = [cast(dict[str, Any], json.loads(line)) for line in trace.read_text(encoding="utf-8").splitlines()]
        with gzip.open(str(trace) + ".gz", "wb") as target:
            target.write(trace.read_bytes())
        trace.unlink()
        return result, records

    def check_output(self, result: subprocess.CompletedProcess[bytes]) -> None:
        assert (result.returncode, result.stdout, result.stderr) == (0, self.expected, b""), result


def events(records: list[dict[str, Any]], name: str) -> list[dict[str, Any]]:
    return [record for record in records if record["name"] == name]


def cache_read(records: list[dict[str, Any]], outcome: str) -> None:
    reads = events(records, "hpir.llvm.cache.read")
    assert len(reads) == 1, events(records, "hpir.llvm.cache.open")
    assert reads[0]["attributes"]["cache.outcome"] == outcome, reads


def digests(directory: Path) -> dict[str, tuple[str, int]]:
    return {
        str(path.relative_to(directory)): (sha256(path.read_bytes()).hexdigest(), path.stat().st_mtime_ns)
        for path in sorted(directory.rglob("*")) if path.is_file()
    }


def interval(record: dict[str, Any]) -> tuple[int, int]:
    start = int(record["start_unix_ns"])
    return start, start + int(record["duration_ns"])


def parallel_phases(records: list[dict[str, Any]]) -> dict[str, Any]:
    decision, = events(records, "hpir.llvm.partition.decision")
    ready, = events(records, "hpir.llvm.partition.ready")
    extracts = events(records, "hpir.llvm.partition.extract")
    generated = [
        record for record in events(records, "hpir.llvm.partition.codegen")
        if record["attributes"]["native.phase.reason"] == "machine-code"
    ]
    assert decision["attributes"]["native.phase.reason"] == "coarse-module", decision
    assert ready["attributes"]["native.phase.reason"] == "all-symbols-ready" and ready["status"] == "ok", ready
    assert len(extracts) == len(generated) >= 2
    assert all(record["status"] == "ok" and record["metrics"]["object.bytes"] > 0 for record in generated)
    assert any(record["attributes"].get("source.context") == "function" for record in generated), generated
    times = [interval(record) for record in generated]
    assert any(max(left[0], right[0]) < min(left[1], right[1])
               for i, left in enumerate(times) for right in times[i+1:]), times
    return {"decision": decision, "partitions": generated, "ready": ready, "machine_codegen_overlapped": True}


def prepare_fixture(binary: Path, work: Path, name: str) -> tuple[Path, bytes, bytes]:
    from cache_journey import workload

    data = workload(name, work, 128)
    source, portable, bound = (work / f"workload.{suffix}" for suffix in ("msync", "mso", "mexe"))
    source.write_text(data.source, encoding="utf-8", newline="\n")
    for step, subject, output in (("compile", source, portable), ("bind-ir", portable, bound)):
        subprocess.run(
            (binary, "--no-config", "--no-telemetry", step, subject, "-o", output),
            cwd=work, check=True, timeout=90,
        )
    expected = data.expected.replace("\n", "\r\n") if os.name == "nt" else data.expected
    return bound, data.stdin.encode("utf-8"), expected.encode("utf-8")


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--binary", required=True, type=Path)
    parser.add_argument("--library", type=Path)
    parser.add_argument("--launcher", type=Path, help="Prepend an executable launcher such as /usr/bin/qemu-aarch64")
    parser.add_argument("--fixture", choices=("set-dedup", "bplus-inventory"))
    parser.add_argument("--artifact", type=Path)
    parser.add_argument("--stdin", type=Path)
    parser.add_argument("--expected", type=Path)
    parser.add_argument("--work", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument("--invalid-input", action="store_true", help="Also test invalid numeric first line and a valid retry")
    args = parser.parse_args()
    if args.fixture is None and not (args.artifact and args.stdin and args.expected):
        parser.error("provide --fixture, or all of --artifact, --stdin and --expected")
    if args.fixture is not None and (args.artifact or args.stdin or args.expected or args.launcher):
        parser.error("--fixture builds locally without a launcher or pre-built inputs")
    work = args.work.resolve()
    work.mkdir(parents=True, exist_ok=True)
    cache = work / "cache"
    cache.mkdir(mode=0o700)
    binary = args.binary.resolve()
    if args.fixture is not None:
        artifact, payload, expected = prepare_fixture(binary, work, args.fixture)
    else:
        artifact, payload, expected = args.artifact.resolve(), args.stdin.read_bytes(), args.expected.read_bytes()
    case = Case(binary, args.library.resolve() if args.library else None, artifact,
                payload, expected, work,
                args.launcher.resolve() if args.launcher else None)
    cold, trace = case.execute("cold", "llvm", str(cache))
    case.check_output(cold)
    cache_read(trace, "miss")
    assert events(trace, "hpir.llvm.cache.write")[0]["attributes"]["cache.outcome"] == "stored"
    summary = parallel_phases(trace)
    stored = digests(cache)
    assert stored

    warm, trace = case.execute("warm", "llvm", str(cache))
    case.check_output(warm)
    cache_read(trace, "hit")
    assert not events(trace, "hpir.llvm.compile") and not events(trace, "hpir.llvm.partition.codegen")
    assert digests(cache) == stored

    if args.invalid_input:
        payload = b"invalid\n"
        baseline, _ = case.execute("failure-interpreter", "off", "off", payload)
        invalid, trace = case.execute("failure-orc", "llvm", str(cache), payload)
        assert invalid.returncode == baseline.returncode == 1
        assert not invalid.stdout and invalid.stderr == baseline.stderr
        assert b"E0300" in invalid.stderr and b"workload.msync" in invalid.stderr
        root, = [rec for rec in trace if rec["kind"] == "span" and rec["parent_span_id"] is None]
        assert root["status"] == "error"
        retry, _ = case.execute("retry", "llvm", str(cache))
        case.check_output(retry)
        assert digests(cache) == stored
        summary["failure_oracle"] = invalid.stderr.decode("utf-8")
    summary.update(binary_sha256=sha256(case.binary.read_bytes()).hexdigest(),
                   artifact_sha256=sha256(case.artifact.read_bytes()).hexdigest(), cache=stored,
                   output_sha256=sha256(cold.stdout).hexdigest())
    if case.launcher is not None:
        summary["launcher"] = str(case.launcher)
    args.output.write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
    print("PASS: actual parallel ORC code generation, cache link-only warm run, exact independent output")


if __name__ == "__main__":
    main()
