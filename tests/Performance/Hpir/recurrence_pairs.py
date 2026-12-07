"""Measure checked fresh-process recurrence execution with each compiler's own image."""

from __future__ import annotations

import argparse
import hashlib
import itertools
import json
import os
import platform
import random
import statistics
import subprocess
import sys
import tempfile
import time
from pathlib import Path

if sys.platform != "win32":
    import resource

HERE: Path = Path(__file__).resolve().parent
ROOT: Path = HERE.parents[2]
sys.path.insert(0, str(HERE.parent / "NativeJit"))
from journeys import Input, recurrence

Env = dict[str, str]
Sample = dict[str, float]


def sha(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def cache_environment(env: Env, directory: Path) -> Env:
    # Windows resolves its default cache through Known Folders, not XDG.
    if sys.platform == "win32":
        return {
            **env,
            "MSYNC_SOURCE_CACHE": str(directory / "source"),
            "MSYNC_JIT_CACHE": str(directory / "llvm"),
        }
    return {**env, "XDG_CACHE_HOME": str(directory)}


def measure(command: list[str], env: Env, stdin: bytes, oracle: Input) -> Sample:
    if sys.platform != "win32":
        before = resource.getrusage(resource.RUSAGE_CHILDREN)
    start: int = time.perf_counter_ns()
    run: subprocess.CompletedProcess[bytes] = subprocess.run(
        command, input=stdin, env=env, cwd=ROOT, capture_output=True, check=True
    )
    wall: float = (time.perf_counter_ns() - start) / 1e6
    if run.stderr:
        raise ValueError(f"{command}: {run.stderr!r}")
    oracle.check(run.stdout)
    sample: Sample = {"wall_ms": wall}
    if sys.platform != "win32":
        after = resource.getrusage(resource.RUSAGE_CHILDREN)
        sample["cpu_ms"] = 1000 * (
            after.ru_utime - before.ru_utime + after.ru_stime - before.ru_stime
        )
    return sample


def benchmark(args: argparse.Namespace, cache: Path) -> dict[str, object]:
    env: Env = dict(os.environ)
    for name in ("MSYNC_JIT_CACHE", "MSYNC_JIT", "MSYNC_SOURCE_CACHE"):
        env.pop(name, None)
    env = cache_environment(env, cache)
    if args.cache == "off":
        env.update(MSYNC_SOURCE_CACHE="off", MSYNC_JIT_CACHE="off")
    source: Path = (HERE.parent / "NativeJit/recurrence.msync").relative_to(ROOT)
    if args.cpu is not None:
        os.sched_setaffinity(0, {args.cpu})
    root: Path = args.output.resolve()
    root.mkdir(exist_ok=True, parents=True)
    identity: dict[str, object] = {}
    commands: dict[str, list[str]] = {}
    for arm, binary in (("control", args.control), ("candidate", args.candidate)):
        binary = binary.resolve()
        artifact: Path = root / (arm + ".mexe")
        subprocess.run(
            [
                binary,
                "--no-config",
                "--no-telemetry",
                "compile",
                source,
                "--prepare",
                "-o",
                artifact,
            ],
            cwd=ROOT,
            check=True,
            env=env,
        )
        identity[arm] = {"binary_sha256": sha(binary), "artifact_sha256": sha(artifact)}
        commands[arm] = [
            str(binary),
            "--no-config",
            "--no-telemetry",
            "run",
            str(source if args.route == "source" else artifact),
        ]
    commands["control-repeat"] = commands["control"]
    oracle: Input = recurrence(args.iterations, args.initial)
    initial_text: str = repr(args.initial).removesuffix(".0")
    stdin: bytes = f"{args.iterations}\n{initial_text}\n".encode()

    def invoke(arm: str) -> Sample:
        if args.cache == "cold":
            with tempfile.TemporaryDirectory(dir=cache) as empty:
                return measure(
                    commands[arm], cache_environment(env, Path(empty)), stdin, oracle
                )
        return measure(commands[arm], env, stdin, oracle)

    for arm in ("control", "candidate"):
        invoke(arm)
    names: tuple[str, ...] = ("control", "control-repeat", "candidate")
    blocks: list[dict[str, Sample]] = []
    orders: list[tuple[str, ...]] = []
    rng: random.Random = random.Random(args.seed)
    while len(blocks) < args.blocks:
        permutations: list[tuple[str, ...]] = list(itertools.permutations(names))
        rng.shuffle(permutations)
        for order in permutations[: args.blocks - len(blocks)]:
            blocks.append({arm: invoke(arm) for arm in order})
            orders.append(order)
    medians: dict[str, Sample] = {
        arm: {
            k: statistics.median(row[arm][k] for row in blocks) for k in blocks[0][arm]
        }
        for arm in names
    }
    ratios: dict[str, Sample] = {
        arm: {
            k: statistics.median(row["control"][k] / row[arm][k] for row in blocks)
            for k in blocks[0][arm]
        }
        for arm in ("control-repeat", "candidate")
    }
    return {
        "route": args.route,
        "cache": args.cache,
        "source": str(source),
        "source_sha256": sha(ROOT / source),
        "inputs": stdin.decode(),
        "oracle": oracle.expected,
        "cpu": args.cpu,
        "platform": platform.platform(),
        "blocks": args.blocks,
        "seed": args.seed,
        "identity": identity,
        "median_ms": medians,
        "median_within_block_speedup": ratios,
        "orders": orders,
        "raw": blocks,
    }


def main() -> None:
    parser: argparse.ArgumentParser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--control", type=Path, required=True)
    parser.add_argument("--candidate", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--route", choices=("bound", "source"), default="bound")
    parser.add_argument(
        "--cpu", type=int, help="pin to this CPU on hosts with sched_setaffinity"
    )
    parser.add_argument("--cache", choices=("warm", "cold", "off"), default="off")
    parser.add_argument("--iterations", type=int, default=1_000_000)
    parser.add_argument("--initial", type=float, default=0.0)
    parser.add_argument("--blocks", type=int, default=18)
    parser.add_argument("--seed", type=int, default=67)
    args: argparse.Namespace = parser.parse_args()
    if args.cpu is not None and not hasattr(os, "sched_setaffinity"):
        parser.error("--cpu requires a host with sched_setaffinity")
    local: Path = ROOT / ".temp"
    local.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=local, prefix="recurrence-cache-") as cache:
        result: dict[str, object] = benchmark(args, Path(cache))
    (args.output / "samples.json").write_text(json.dumps(result, indent=2) + "\n")
    print(
        json.dumps({k: result[k] for k in ("median_ms", "median_within_block_speedup")})
    )


if __name__ == "__main__":
    main()
