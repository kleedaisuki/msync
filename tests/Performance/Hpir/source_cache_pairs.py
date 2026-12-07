"""Fresh Native CLI: paired uncached, empty-cache, and warm source boundaries."""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import random
import resource
import shutil
import statistics
import subprocess
import sys
import time
from pathlib import Path
from typing import Any

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / "tests/Performance/Corpus"))
from collections_workloads import cases
from model import Fixture


def digest(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def measure(
    binary: Path,
    cache: Path | str,
    command: str,
    script: Path,
    fixture: Fixture,
    trace: Path | None = None,
) -> dict[str, float]:
    recording = (
        ["--trace", str(trace), "--telemetry-level", "phases"]
        if trace
        else ["--no-telemetry"]
    )
    args = [str(binary), "--no-config", *recording, command, str(script)]
    environment = {**os.environ, "MSYNC_SOURCE_CACHE": str(cache)}
    start_cpu = resource.getrusage(resource.RUSAGE_CHILDREN)
    start = time.monotonic_ns()
    run = subprocess.run(
        args,
        cwd=script.parent,
        env=environment,
        input=fixture.stdin,
        capture_output=True,
        check=False,
        text=True,
        timeout=120,
    )
    wall_ns = time.monotonic_ns() - start
    cpu = resource.getrusage(resource.RUSAGE_CHILDREN)
    expected = f"{script}: valid\n" if command == "check" else fixture.stdout
    assert (run.returncode, run.stdout, run.stderr) == (0, expected, ""), (args, run)
    return {
        "wall_ms": wall_ns / 1e6,
        "cpu_ms": 1000
        * (cpu.ru_utime + cpu.ru_stime - start_cpu.ru_utime - start_cpu.ru_stime),
    }


def fixtures(work: Path) -> dict[str, tuple[str, Fixture]]:
    result = {
        "check-small": ("check", Fixture("input.bin -> output.bin;\n")),
        "check-batch": (
            "check",
            Fixture(
                "".join(f"source-{i}.bin -> destination-{i}.bin;\n" for i in range(128))
            ),
        ),
    }
    for case in cases():
        if case.name in {"set-dedup", "bplus-inventory"}:
            fixture = case.generate(work, case.default_size, 17)
            result[f"run-{case.name}"] = ("run", fixture)
            result[f"check-{case.name}"] = ("check", fixture)
    return result


def compare(
    control: Path, candidate: Path, work: Path, pairs: int, selected: set[str]
) -> dict[str, Any]:
    work.mkdir(parents=True, exist_ok=True)
    report: dict[str, Any] = {
        "control_sha256": digest(control),
        "candidate_sha256": digest(candidate),
        "cpu_affinity": sorted(os.sched_getaffinity(0)),
        "seed": 17,
        "blocks": pairs,
        "cells": {},
    }
    rng = random.Random(17)
    for name, (command, fixture) in fixtures(work).items():
        if selected and name not in selected:
            continue
        directory = work / name
        directory.mkdir(exist_ok=True)
        script = directory / "program.msync"
        script.write_text(fixture.source, encoding="utf-8")
        warm = directory / "warm"
        cold = directory / "cold"
        if warm.exists():
            shutil.rmtree(warm)
        measure(candidate, warm, command, script, fixture)
        trace = directory / "phases.jsonl"
        trace.unlink(missing_ok=True)
        measure(candidate, warm, command, script, fixture, trace)
        observations = [json.loads(row) for row in trace.read_text().splitlines()]
        hits = [
            row for row in observations if row["name"] == "compiler.source_cache.read"
        ]
        assert len(hits) == 1, (name, hits)
        if hits[0]["attributes"]["cache.outcome"] != "hit":
            decisions = [
                row
                for row in observations
                if row["name"] == "compiler.source_cache.store"
            ]
            assert name in {"check-small", "check-batch"} and decisions[0][
                "attributes"
            ]["cache.outcome"] in {"direct-compile-cheaper", "stored"}, (
                name,
                decisions,
            )
        samples: list[dict[str, dict[str, float]]] = []
        for _ in range(pairs):
            order = ["control", "candidate-off", "candidate-cold", "candidate-warm"]
            rng.shuffle(order)
            block: dict[str, dict[str, float]] = {}
            for arm in order:
                if arm == "candidate-cold" and cold.exists():
                    shutil.rmtree(cold)
                binary = control if arm == "control" else candidate
                cache = (
                    warm
                    if arm == "candidate-warm"
                    else cold
                    if arm == "candidate-cold"
                    else "off"
                )
                block[arm] = measure(binary, cache, command, script, fixture)
            samples.append(block)
        medians = {
            arm: {
                k: statistics.median(row[arm][k] for row in samples)
                for k in ("wall_ms", "cpu_ms")
            }
            for arm in samples[0]
        }
        ratios = {
            arm: {
                k: statistics.median(row["control"][k] / row[arm][k] for row in samples)
                for k in ("wall_ms", "cpu_ms")
            }
            for arm in samples[0]
        }
        expected = f"{script}: valid\n" if command == "check" else fixture.stdout
        report["cells"][name] = {
            "source_sha256": digest(script),
            "stdout_sha256": hashlib.sha256(expected.encode()).hexdigest(),
            "checked_input_bytes": len(fixture.stdin.encode()),
            "samples": samples,
            "median": medians,
            "paired_control_over_arm": ratios,
            "observed_lookup": {
                k: v
                for k, v in hits[0].items()
                if k in {"attributes", "metrics", "duration_ns"}
            },
            "phases": [
                {k: row[k] for k in ("name", "duration_ns", "status") if k in row}
                for row in observations
                if row["name"]
                in (
                    "source.read",
                    "compiler.source_cache.lookup",
                    "compiler.source_cache.key",
                    "compiler.source_cache.private_store",
                    "compiler.source_cache.store",
                    "compiler.source_cache.read",
                    "compiler.hpir.image.decode",
                    "prepare",
                    "execute",
                )
            ],
        }
        print(name, json.dumps(medians), flush=True)
    return report


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--control", type=Path, required=True)
    parser.add_argument("--candidate", type=Path, required=True)
    parser.add_argument("--work", type=Path, required=True)
    parser.add_argument("--pairs", type=int, default=9)
    parser.add_argument("--case", action="append", default=[])
    args = parser.parse_args()
    work = args.work.resolve()
    if args.pairs < 1:
        parser.error("--pairs must be positive")
    result = compare(
        args.control.resolve(),
        args.candidate.resolve(),
        work,
        args.pairs,
        set(args.case),
    )
    (work / "samples.json").write_text(json.dumps(result, indent=2) + "\n")


if __name__ == "__main__":
    main()
