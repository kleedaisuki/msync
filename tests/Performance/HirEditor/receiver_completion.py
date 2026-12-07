#!/usr/bin/env python3
"""Measure receiver completion on a populated lexical scope through real JSON-RPC."""

from __future__ import annotations

import argparse
import hashlib
import json
import random
import statistics
import sys
import time
from pathlib import Path
from typing import Any

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / "tests/Msync.EndToEnd"))
from lsp_analysis_journey import notify
from lsp_latency import Client


def observe(binary: Path, rows: int, repeats: int) -> dict[str, Any]:
    source = "\n".join(
        f"let setting_{i} = object {{ size: {i}, enabled: true }};" for i in range(rows)
    )
    source += "\nsetting_0::"
    uri = "file:///editor/settings.msync"
    client = Client(binary, server_arguments=("--no-telemetry", "--no-config"))
    try:
        client.request("initialize", {"capabilities": {}})
        started = time.monotonic_ns()
        notify(client, uri, 1, source, opening=True)
        args = {
            "textDocument": {"uri": uri},
            "position": {"line": rows, "character": 11},
        }
        replies: list[float] = []
        digest = ""
        for _ in range(repeats + 1):
            result, elapsed = client.request("textDocument/completion", args)
            items = result["items"] if isinstance(result, dict) else result
            assert sorted(x["label"] for x in items) == ["enabled", "size"], items
            actual = hashlib.sha256(
                json.dumps(
                    sorted(items, key=lambda x: x["label"]), sort_keys=True
                ).encode()
            ).hexdigest()
            if replies:
                assert actual == digest
            else:
                first = (time.monotonic_ns() - started) / 1e6
                digest = actual
            replies.append(elapsed)
        return {"sha256": digest, "open_and_first_ms": first, "warm_ms": replies[1:]}
    finally:
        client.close()


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--baseline", type=Path, required=True)
    parser.add_argument("--candidate", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--blocks", type=int, default=9)
    parser.add_argument("--rows", type=int, default=256)
    parser.add_argument("--repeats", type=int, default=12)
    parser.add_argument(
        "--aa", action="store_true", help="Include an identical baseline in each block."
    )
    args = parser.parse_args()
    if min(args.rows, args.repeats, args.blocks) < 1:
        parser.error("rows, repeats and blocks must be positive")
    binaries = {
        "baseline": args.baseline.resolve(),
        "candidate": args.candidate.resolve(),
    }
    if args.aa:
        binaries["identical"] = binaries["baseline"]
    ids = {k: hashlib.sha256(v.read_bytes()).hexdigest() for k, v in binaries.items()}
    blocks: list[dict[str, Any]] = []
    rng = random.Random(9485)
    for _ in range(args.blocks):
        names = list(binaries)
        rng.shuffle(names)
        observations = {k: observe(binaries[k], args.rows, args.repeats) for k in names}
        a, b = observations["baseline"], observations["candidate"]
        assert all(obs["sha256"] == a["sha256"] for obs in observations.values())
        blocks.append(
            observations
            | {
                "warm_speedup": statistics.median(a["warm_ms"])
                / statistics.median(b["warm_ms"])
            }
        )
    report = {
        "images": ids,
        "rows": args.rows,
        "repeats": args.repeats,
        "blocks": blocks,
        "paired_warm_speedup": statistics.median(b["warm_speedup"] for b in blocks),
    }
    if args.aa:
        report["paired_aa_speedup"] = statistics.median(
            statistics.median(b["baseline"]["warm_ms"])
            / statistics.median(b["identical"]["warm_ms"])
            for b in blocks
        )
    args.output.parent.mkdir(exist_ok=True, parents=True)
    args.output.write_text(json.dumps(report, indent=2) + "\n")
    print(report["paired_warm_speedup"])


if __name__ == "__main__":
    main()
