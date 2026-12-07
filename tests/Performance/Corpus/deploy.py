"""Time source verification, packaging, deployment and execution as one workflow."""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import random
import statistics
import subprocess
import tempfile
import time
from pathlib import Path

import collections_workloads
import compute
from model import Case

ROOT: Path = Path(__file__).resolve().parents[3]
CASES: dict[str, Case] = {
    case.name: case for case in (*compute.cases(), *collections_workloads.cases())
}


def digest(path: Path) -> str:
    with path.open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest()


def invoke(
    binary: Path, cwd: Path, cache: Path, args: tuple[str, ...], stdin: str = ""
) -> bytes:
    result = subprocess.run(
        [binary, "--no-config", "--no-telemetry", *args],
        cwd=cwd,
        input=stdin.encode(),
        capture_output=True,
        env={
            **os.environ,
            "MSYNC_SOURCE_CACHE": str(cache),
            "MSYNC_JIT": "auto",
            "MSYNC_JIT_CACHE": "off",
        },
        check=True,
    )
    if result.stderr:
        raise ValueError(f"{args}: {result.stderr!r}")
    return result.stdout


def sample(binary: Path, case: Case, work: Path, seed: int) -> float:
    with tempfile.TemporaryDirectory(dir=work) as temporary:
        root = Path(temporary)
        author, target, cache = (root / part for part in ("author", "staging", "cache"))
        author.mkdir()
        target.mkdir()
        local = case.generate(author, case.default_size, seed)
        deployed = case.generate(target, case.default_size, seed + 1)
        if local.source != deployed.source:
            raise ValueError(
                "This workflow needs two runtime input streams for one unchanged program"
            )
        (author / "app.msync").write_text(local.source, encoding="utf-8")
        (author / "publish.msync").write_text(
            "app.mexe -> ../staging/app.mexe;", encoding="utf-8"
        )
        start = time.perf_counter_ns()
        checked = invoke(binary, author, cache, ("check", "app.msync"))
        first = invoke(binary, author, cache, ("run", "app.msync"), local.stdin)
        compiled = invoke(
            binary,
            author,
            cache,
            ("compile", "--prepare", "app.msync", "-o", "app.mexe"),
        )
        published = invoke(binary, author, cache, ("run", "publish.msync"))
        second = invoke(binary, target, cache, ("run", "app.mexe"), deployed.stdin)
        ms = (time.perf_counter_ns() - start) / 1e6
        if checked != b"app.msync: valid\n" or compiled or published:
            raise ValueError(
                f"Unexpected check, compile or deployment receipt: {checked!r} {compiled!r} {published!r}"
            )
        if first != local.stdout.encode() or second != deployed.stdout.encode():
            raise ValueError(
                "The local and deployed outputs must match their independent oracles"
            )
        if (target / "app.mexe").read_bytes() != (author / "app.mexe").read_bytes():
            raise ValueError("Deployment changed the program payload")
        return ms


def main() -> None:
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--baseline", required=True, type=Path)
    p.add_argument("--candidate", required=True, type=Path)
    p.add_argument(
        "--workload", choices=("numeric-record-stream", "set-dedup"), required=True
    )
    p.add_argument("--samples", type=int, default=13)
    p.add_argument("--cpu", type=int)
    p.add_argument("--output", type=Path, required=True)
    opts = p.parse_args()
    if opts.samples < 1:
        p.error("--samples must be positive")
    if opts.cpu is not None:
        os.sched_setaffinity(0, {opts.cpu})
    case = CASES[opts.workload]
    binaries = {
        "baseline": opts.baseline.resolve(),
        "candidate": opts.candidate.resolve(),
    }
    rows: list[dict[str, float]] = []
    rng = random.Random(42)
    scratch = ROOT / ".temp"
    scratch.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=scratch) as work:
        for i in range(opts.samples + 1):
            order = list(binaries)
            rng.shuffle(order)
            row = {
                arm: sample(binaries[arm], case, Path(work), seed=17) for arm in order
            }
            if i:
                rows.append(row)
    summary = {arm: statistics.median(row[arm] for row in rows) for arm in binaries}
    report = {
        "workload": case.name,
        "size": case.default_size,
        "seed_local": 17,
        "seed_deployed": 18,
        "binary_sha256": {arm: digest(path) for arm, path in binaries.items()},
        "affinity": sorted(os.sched_getaffinity(0))
        if hasattr(os, "sched_getaffinity")
        else None,
        "pairs_ms": rows,
        "median_ms": summary,
        "median_paired_speedup": statistics.median(
            row["baseline"] / row["candidate"] for row in rows
        ),
    }
    opts.output.parent.mkdir(exist_ok=True, parents=True)
    opts.output.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(case.name, summary, report["median_paired_speedup"])


if __name__ == "__main__":
    main()
