"""Measure just snapshot ownership in one compiler-produced image on one runtime."""

from __future__ import annotations

import argparse
import hashlib
import itertools
import json
import os
import random
import re
import resource
import sqlite3
import statistics
import struct
import subprocess
import sys
import time
from pathlib import Path

HERE: Path = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "Corpus"))
from compute import cases
from model import Fixture


def downgraded(program: bytes, layout: int) -> bytes:
    """Replace one exact word field with the old borrowed field in a trusted v8 fixture."""
    if program[:9] != b"MSHPIR\0\x08\x00":
        raise ValueError("This controlled representation probe requires HPIR 8")
    count: int = struct.unpack_from("<I", program, 15)[0]
    offset: int = 19
    for index in range(count):
        size, align, exact = struct.unpack_from("<III", program, offset)
        start: int = offset + 8
        offset = start + 4 + 4 * exact
        borrows: int = struct.unpack_from("<I", program, offset)[0]
        offset += 4 + 4 * borrows
        if index != layout:
            continue
        if (size, align) != (8, 8) or program[start:offset] != struct.pack(
            "<III", 1, 0, 0
        ):
            raise ValueError(f"Expected a single exact root at layout {index}")
        return program[:start] + struct.pack("<III", 0, 1, 0) + program[offset:]
    raise ValueError(f"Missing layout {layout}")


def run(binary: Path, cwd: Path, *args: str, stdin: str = "") -> str:
    result: subprocess.CompletedProcess[str] = subprocess.run(
        [binary, "--no-config", *args],
        cwd=cwd,
        input=stdin,
        text=True,
        capture_output=True,
        check=True,
        env={**os.environ, "MSYNC_SOURCE_CACHE": "off", "MSYNC_JIT": "auto"},
    )
    if result.stderr:
        raise ValueError(result.stderr)
    return result.stdout


def sample(binary: Path, cwd: Path, image: str, fixture: Fixture) -> dict[str, float]:
    before = resource.getrusage(resource.RUSAGE_CHILDREN)
    start: int = time.perf_counter_ns()
    actual: str = run(binary, cwd, "--no-telemetry", "run", image, stdin=fixture.stdin)
    wall: float = (time.perf_counter_ns() - start) / 1e6
    after = resource.getrusage(resource.RUSAGE_CHILDREN)
    if actual != fixture.stdout:
        raise ValueError(f"{image}: {actual!r}, expected {fixture.stdout!r}")
    return {
        "wall_ms": wall,
        "cpu_ms": 1000
        * (after.ru_utime - before.ru_utime + after.ru_stime - before.ru_stime),
    }


def counters(binary: Path, cwd: Path, arm: str, fixture: Fixture) -> dict[str, int]:
    db: Path = cwd / f"{arm}.sqlite"
    db.unlink(missing_ok=True)
    actual: str = run(
        binary,
        cwd,
        "run",
        f"{arm}.mexe",
        "--telemetry-level",
        "profile",
        "--telemetry-db",
        str(db),
        stdin=fixture.stdin,
    )
    if actual != fixture.stdout:
        raise ValueError(f"{arm} profile failed its independent oracle")
    with sqlite3.connect(db) as connection:
        return dict(
            connection.execute("""
            SELECT key, SUM(value_int) FROM metrics JOIN records ON record_id=id
            WHERE name='vm.function' AND key IN ('gc_borrow_candidates','gc_borrow_owner_binary_searches',
            'gc_collections','gc_traced_edges','gc_reclaimed_objects','gc_indexed_objects','native_heap_objects',
            'gc_borrow_prefix_attempts','gc_borrow_prefix_headers','gc_borrow_prefix_matches','gc_workspace_peak_bytes')
            GROUP BY key""")
        )


def main() -> None:
    parser: argparse.ArgumentParser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--binary", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--rows", type=int, default=32768)
    parser.add_argument("--blocks", type=int, default=24)
    parser.add_argument("--cpu", type=int, required=True)
    args: argparse.Namespace = parser.parse_args()
    binary, output = args.binary.resolve(), args.output.resolve()
    output.mkdir(parents=True, exist_ok=True)
    os.sched_setaffinity(0, {args.cpu})
    case = next(case for case in cases() if case.name == "numeric-record-stream")
    assert case.contrast is not None
    fixture: Fixture = case.contrast[1](output, args.rows, 17)
    (output / "rows.msync").write_text(fixture.source)
    run(
        binary,
        output,
        "--no-telemetry",
        "compile",
        "rows.msync",
        "--prepare",
        "-o",
        "exact.mexe",
    )
    text: str = run(binary, output, "--no-telemetry", "disassemble", "exact.mexe")
    [layout] = re.findall(r"^import %\d+ RangeBufferGrow:(\d+) ", text, re.MULTILINE)
    exact: bytes = (output / "exact.mexe").read_bytes()
    borrow: bytes = downgraded(exact, int(layout))
    (output / "borrow.mexe").write_bytes(borrow)
    old: str = run(binary, output, "--no-telemetry", "disassemble", "borrow.mexe")
    exact_line: str = f"layout @{layout} size=8 alignment=8 roots=[0] borrows=[]"
    if exact_line not in text or old != text.replace(
        exact_line, exact_line.replace("roots=[0] borrows=[]", "roots=[] borrows=[0]")
    ):
        raise ValueError(
            "Representation control changed the disassembly beyond the buffer root"
        )
    profile: dict[str, dict[str, int]] = {
        arm: counters(binary, output, arm, fixture) for arm in ("borrow", "exact")
    }
    for arm in ("borrow", "exact"):
        sample(binary, output, f"{arm}.mexe", fixture)
    names: tuple[str, ...] = ("borrow", "repeat", "exact")
    rng: random.Random = random.Random(917)
    orders: list[tuple[str, ...]] = []
    while len(orders) < args.blocks:
        cycle: list[tuple[str, ...]] = list(itertools.permutations(names))
        rng.shuffle(cycle)
        orders.extend(cycle[: args.blocks - len(orders)])
    blocks: list[dict[str, dict[str, float]]] = [
        {
            arm: sample(
                binary,
                output,
                ("borrow" if arm == "repeat" else arm) + ".mexe",
                fixture,
            )
            for arm in order
        }
        for order in orders
    ]
    paired = {
        arm: {
            k: statistics.median(row["borrow"][k] / row[arm][k] for row in blocks)
            for k in ("wall_ms", "cpu_ms")
        }
        for arm in ("repeat", "exact")
    }
    p50 = {
        arm: {
            k: statistics.median(row[arm][k] for row in blocks)
            for k in ("wall_ms", "cpu_ms")
        }
        for arm in names
    }
    digests: dict[str, str] = {
        p.name: hashlib.sha256(p.read_bytes()).hexdigest()
        for p in (
            binary,
            output / "exact.mexe",
            output / "borrow.mexe",
            output / "rows.msync",
        )
    }
    receipt: dict[str, object] = {
        "cpu": args.cpu,
        "rows": args.rows,
        "hashes": digests,
        "stdout": fixture.stdout,
        "stdin": fixture.stdin,
        "profile": profile,
        "p50": p50,
        "median_within_block_speedup": paired,
        "orders": orders,
        "raw": blocks,
    }
    (output / "receipt.json").write_text(json.dumps(receipt, indent=2) + "\n")
    print(
        json.dumps(
            {k: receipt[k] for k in ("profile", "p50", "median_within_block_speedup")},
            indent=2,
        )
    )


if __name__ == "__main__":
    main()
