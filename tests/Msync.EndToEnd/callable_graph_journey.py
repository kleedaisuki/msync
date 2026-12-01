"""Exercise callable graph analysis through real source and source-free HPIR routes."""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import subprocess
from dataclasses import dataclass
from pathlib import Path
from typing import Any


@dataclass(frozen=True)
class Case:
    name: str
    source: str
    expected: str


CASES: tuple[Case, ...] = (
    Case(
        "copied-closure",
        "let operation = fn(n: Number) { n + 1 }; let copied = operation; operation = fn(n: Number) { n + 2 }; copied(2) * 10 + operation(2)",
        "34",
    ),
    Case(
        "factory-cells",
        "fn make(seed: Number) { let value = seed; object { get: fn { value }, set: fn(n: Number) { value = n; } } }; let a = make(1); let b = make(2); a::set(7); a::get() * 10 + b::get()",
        "72",
    ),
    Case(
        "field-alias",
        "let state = object { operation: fn(n: Number) { n + 1 } }; let alias = state; alias::operation = fn(n: Number) { n + 2 }; state::operation(2)",
        "4",
    ),
    Case(
        "same-name-independent",
        'let a = object { operation: fn { 1 } }; let b = object { operation: fn { "two" } }; a::operation()',
        "1",
    ),
    Case(
        "captured-writer",
        "let operation = fn(n: Number) { n + 1 }; fn replace() { operation = fn(n: Number) { n + 2 }; }; replace(); operation(2)",
        "4",
    ),
    Case(
        "branch-closure",
        "fn choose(flag: Bool) { if flag { fn(n: Number) { n + 1 } } else { fn(n: Number) { n + 2 } } }; choose(true)(2) * 10 + choose(false)(2)",
        "34",
    ),
    Case(
        "early-return-closure",
        "fn choose(flag: Bool) { if flag { return fn(n: Number) { n + 1 }; }; fn(n: Number) { n + 2 } }; choose(true)(2) * 10 + choose(false)(2)",
        "34",
    ),
    Case(
        "call-scope-results",
        "object Factory { make: fn(n: Number) { object { value: n, read: fn { value } } } }; let a = Factory::make(7); a::read()",
        "7",
    ),
    Case(
        "branch-scope-results",
        "fn choose(flag: Bool) { if flag { object { value: 7 } } else { object { other: false, value: 8 } } }; choose(true)::value * 10 + choose(false)::value",
        "78",
    ),
    Case(
        "transform-callback-snapshot",
        "let operation = fn(n: Number) { n + 1 }; let pending = $std::ranges::transform([1], fn(n: Number) { operation(n) }); operation = fn(n: Number) { n + 2 }; $std::ranges::first(pending)",
        "2",
    ),
    Case(
        "transform-field-snapshot",
        "let state = object { operation: fn(n: Number) { n + 1 } }; let alias = state; let pending = $std::ranges::transform([1], fn(n: Number) { state::operation(n) }); alias::operation = fn(n: Number) { n + 2 }; $std::ranges::first(pending)",
        "2",
    ),
    Case(
        "unreachable-writer",
        "let operation = fn { [1] }; let pending = operation(); if false { operation = fn { [2] }; }; $std::ranges::first(pending)",
        "1",
    ),
)


def invoke(
    binary: Path,
    work: Path,
    arguments: list[str],
    mode: str = "auto",
    host: Path | None = None,
) -> dict[str, Any]:
    result = subprocess.run(
        [
            *([str(host)] if host else []),
            str(binary),
            "--no-config",
            "--no-telemetry",
            "--color",
            "never",
            *arguments,
        ],
        cwd=work,
        capture_output=True,
        check=False,
        env={**os.environ, "MSYNC_JIT": mode},
        timeout=120,
    )
    row: dict[str, Any] = {
        "command": arguments,
        "mode": mode,
        "exit": result.returncode,
        "stdout": result.stdout.decode(),
        "stderr": result.stderr.decode(),
    }
    if result.returncode or result.stdout or result.stderr:
        raise RuntimeError(json.dumps(row))
    return row


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--binary", type=Path, required=True)
    parser.add_argument("--host", type=Path)
    parser.add_argument("--work", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    binary = args.binary.resolve()
    host = args.host.resolve() if args.host else None
    work_root = args.work.resolve()
    rows: list[dict[str, Any]] = []
    for case in CASES:
        work = work_root / case.name
        work.mkdir(parents=True, exist_ok=True)
        (work / "workload.msync").write_text(
            "let outcome = { "
            + case.source
            + " }; (outcome as String) -> ./oracle.txt;\n"
        )
        for level in (0, 2):
            invoke(
                binary,
                work,
                ["compile", f"-O{level}", "workload.msync", "-o", "program.mso"],
                host=host,
            )
            invoke(
                binary, work, ["bind", "program.mso", "-o", "program.mexe"], host=host
            )
            for route in ("workload.msync", "program.mso", "program.mexe"):
                for mode in ("off", "auto"):
                    (work / "oracle.txt").unlink(missing_ok=True)
                    row = invoke(binary, work, ["run", f"-O{level}", route], mode, host)
                    actual = (work / "oracle.txt").read_text()
                    if actual != case.expected:
                        raise RuntimeError(
                            f"{case.name} {level}/{route}/{mode}: {actual!r} != {case.expected!r}"
                        )
                    row.update(case=case.name, level=level, oracle=actual)
                    rows.append(row)
        print("PASS", case.name, flush=True)
    report = {
        "binary_sha256": hashlib.sha256(binary.read_bytes()).hexdigest(),
        "host": str(host) if host else None,
        "compiler_sha256": hashlib.sha256(
            (binary.parent / "Msync.Compiler.dll").read_bytes()
        ).hexdigest()
        if host
        else None,
        "journeys": rows,
        "case_count": len(CASES),
        "count": len(rows),
    }
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(report, indent=2) + "\n")


if __name__ == "__main__":
    main()
