#!/usr/bin/env python3
"""Report checked benchmark receipts without pooling unlike workload cells."""

from __future__ import annotations

import argparse
import json
import math
import statistics
from collections import Counter
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any

from Corpus.catalog import DIAGNOSTIC_CASES


@dataclass
class Cell:
    group: str
    scope: str
    metric: str = "wall_ms"
    role: str = "core"
    status: str = "complete"
    paired: bool = False
    samples: dict[str, list[float]] = field(default_factory=dict)
    receipts: list[str] = field(default_factory=list)

    def result(self) -> dict[str, Any]:
        medians = {
            name: sorted(values)[(len(values) - 1) // 2]
            if self.group == "session"
            else statistics.median(values)
            for name, values in self.samples.items()
            if values
        }
        baseline = medians.get("baseline")
        current = medians.get("current")
        change: float | None = None
        speedup: float | None = None
        method = "single-image snapshot"
        if baseline is not None and current is not None and baseline > 0:
            before, after = self.samples["baseline"], self.samples["current"]
            if (
                self.paired
                and len(before) == len(after)
                and all(value > 0 for value in before)
            ):
                change = statistics.median(
                    (b / a - 1) * 100 for a, b in zip(before, after, strict=True)
                )
                method = "median paired percent change"
                if all(value > 0 for value in after):
                    speedup = statistics.median(
                        a / b for a, b in zip(before, after, strict=True)
                    )
            else:
                change = (current / baseline - 1) * 100
                method = "ratio of p50s (unpaired)"
                if current > 0:
                    speedup = baseline / current
        return {
            "group": self.group,
            "scope": self.scope,
            "metric": self.metric,
            "role": self.role,
            "status": self.status,
            "p50": medians,
            "sample_counts": {
                name: len(values) for name, values in self.samples.items()
            },
            "change_percent": change,
            "speedup": speedup,
            "change_method": method,
            "receipts": self.receipts,
        }


def arm(name: str) -> str:
    return "baseline" if name in {"baseline", "before"} else "current"


class Reporter:
    def __init__(self) -> None:
        self.cells: dict[tuple[str, str, str], Cell] = {}
        self.coverage: list[dict[str, Any]] = []
        self.visited: set[Path] = set()

    def add(
        self,
        group: str,
        scope: str,
        image: str,
        values: list[float],
        path: Path,
        *,
        paired: bool = False,
        role: str = "core",
        status: str = "complete",
        metric: str = "wall_ms",
    ) -> None:
        key = (group, scope, metric)
        cell = self.cells.setdefault(
            key, Cell(group, scope, metric, role, status, paired)
        )
        name = arm(image)
        if name in cell.samples:
            raise ValueError(
                f"Duplicate {name} observations for {group}/{scope}/{metric}; keep separate experiments in separate reports"
            )
        cell.samples[name] = values
        cell.receipts.append(str(path))
        if status != "complete":
            cell.status = status

    def load(
        self, path: Path, group: str | None = None, image: str = "current"
    ) -> None:
        path = path.resolve()
        if path.is_dir():
            path /= "result.json"
        if path in self.visited:
            return
        self.visited.add(path)
        data: dict[str, Any] = json.loads(path.read_text(encoding="utf-8"))
        status = data.get("status", "complete" if "functional" in data else "unknown")
        self.coverage.append(
            {
                "receipt": str(path),
                "status": status,
                "coverage": data.get("coverage"),
                "error": data.get("error"),
            }
        )
        if "groups" in data:
            self.suite(data, path.parent)
        elif "cases" in data and "variants" in data:
            self.applications(data, path)
        elif "samples" in data and "transport" in data:
            self.io(data, path)
        elif "windows" in data:
            self.session(data, path, image)
        elif "records" in data and "samples_per_image" in data:
            self.editor(data, path)
        elif "measurements" in data:
            self.measurements(
                data,
                path,
                group or ("interactive" if "observations_ms" in data else "cli"),
            )
        else:
            self.coverage[-1]["status"] = "unsupported-schema"
            self.coverage[-1]["reporting"] = (
                "unsupported receipt schema; no measurements silently inferred"
            )

    def suite(self, data: dict[str, Any], directory: Path) -> None:
        for group in data["groups"]:
            if group["status"] == "unsupported":
                self.coverage.append(
                    {
                        "group": group["name"],
                        "status": "unsupported",
                        "reason": group.get("reason"),
                    }
                )
            for command in group.get("commands", []):
                path = directory / command["receipt"]
                if path.is_file():
                    self.load(path, group["name"], command["name"].split("-", 1)[0])
                else:
                    self.coverage.append({"receipt": str(path), "status": "missing"})

    def measurements(self, data: dict[str, Any], path: Path, group: str) -> None:
        for row in data["measurements"]:
            for field_name, metric in (
                ("milliseconds", "wall_ms"),
                ("cpu_milliseconds", "cpu_ms"),
            ):
                if field_name in row:
                    self.add(
                        group,
                        row["case"],
                        row["image"],
                        row[field_name],
                        path,
                        paired=group in {"cli", "interactive"},
                        status=data.get("status", "unknown"),
                        metric=metric,
                    )

    def applications(self, data: dict[str, Any], path: Path) -> None:
        single = len(data["variants"]) == 1
        for case in data["cases"]:
            identity = "/".join(
                str(case.get(key, "reference"))
                for key in ("case", "distribution", "scale", "seed")
            )
            for route, result in case.get("routes", {}).items():
                for image, timing in result.get("timings", {}).items():
                    self.add(
                        "applications",
                        f"{identity}/{route}",
                        "current" if single else image,
                        timing["samples_ms"],
                        path,
                        paired=True,
                        role="diagnostic"
                        if case["case"] in DIAGNOSTIC_CASES
                        else case.get("role", "core"),
                        status=result.get("status", "unknown"),
                    )

    def io(self, data: dict[str, Any], path: Path) -> None:
        grouped: dict[tuple[str, str, str], list[tuple[int, float]]] = {}
        for row in data["samples"]:
            scope = "/".join(
                str(row[key]) for key in ("transport", "profile", "seed", "phase")
            )
            for field_name, metric in (("elapsed_ms", "wall_ms"), ("cpu_ms", "cpu_ms")):
                if field_name in row:
                    grouped.setdefault((scope, row["image"], metric), []).append(
                        (row["pair"], row[field_name])
                    )
        for (scope, image, metric), values in grouped.items():
            self.add(
                "io",
                scope,
                image,
                [value for _, value in sorted(values)],
                path,
                paired=True,
                status=data.get("status", "unknown"),
                metric=metric,
            )

    def editor(self, data: dict[str, Any], path: Path) -> None:
        grouped: dict[tuple[str, str], list[tuple[int, float]]] = {}
        for row in data["records"]:
            for name, value in row["observation"].items():
                if name.endswith("_ms") and isinstance(value, (int, float)):
                    grouped.setdefault(
                        (f"{row['case']}/{name}", row["image"]), []
                    ).append((row["sample"], float(value)))
        for (scope, image), values in grouped.items():
            self.add(
                "editor",
                scope,
                image,
                [value for _, value in sorted(values)],
                path,
                paired=True,
                status=data.get("status", "unknown"),
            )

    def session(self, data: dict[str, Any], path: Path, image: str) -> None:
        prefix = f"{data['case']}/{data['mode']}"
        self.add("session", f"{prefix}/startup", image, [data["startup_ms"]], path)
        for window in data["windows"]:
            first, last = window["submissions"]
            scope = f"{prefix}/submissions-{first}-{last}"
            values = [
                sample["milliseconds"]
                for sample in data["samples"]
                if first <= sample["submission"] <= last
            ]
            self.add("session", scope, image, values, path)


def report(inputs: list[Path], target_speedup: float | None = None) -> dict[str, Any]:
    if target_speedup is not None and (
        not math.isfinite(target_speedup) or target_speedup <= 0
    ):
        raise ValueError("Target speedup must be a positive finite ratio")
    reporter = Reporter()
    for path in inputs:
        reporter.load(path)
    cells = [cell.result() for cell in reporter.cells.values()]
    counts: Counter[str] = Counter(row["status"] for row in reporter.coverage)
    ranges: list[dict[str, Any]] = []
    for group, role, metric in sorted(
        {(cell["group"], cell["role"], cell["metric"]) for cell in cells}
    ):
        scoped = [
            cell
            for cell in cells
            if (cell["group"], cell["role"], cell["metric"]) == (group, role, metric)
        ]
        matched = [
            cell["change_percent"]
            for cell in scoped
            if cell["change_percent"] is not None and cell["status"] == "complete"
        ]
        ranges.append(
            {
                "group": group,
                "role": role,
                "metric": metric,
                "observed_cells": len(scoped),
                "completed_cells": sum(cell["status"] == "complete" for cell in scoped),
                "matched_cells": len(matched),
                "improved_cells": sum(value < 0 for value in matched),
                "change_percent_range": [min(matched), max(matched)]
                if matched
                else None,
            }
        )
        if target_speedup is not None:
            ratios = [
                cell["speedup"]
                for cell in scoped
                if cell["status"] == "complete" and cell["speedup"] is not None
            ]
            ranges[-1].update(
                target_speedup=target_speedup,
                measured_ratios=len(ratios),
                target_met_cells=sum(ratio >= target_speedup for ratio in ratios),
            )
    return {
        "schema": 1,
        "measurement": "Telemetry-off invocation/request latency from existing checked receipts; negative change is faster. Unlike cases, distributions, routes, transports and session ages remain separate. No universal pooled score.",
        "oracle_status": "All loaded receipts completed their harness checks"
        if counts.keys() <= {"complete"}
        else "Partial/failed coverage; inspect receipts before claiming acceptance",
        "coverage_counts": dict(counts),
        "coverage": reporter.coverage,
        "group_ranges": ranges,
        "cells": cells,
    }


def markdown(data: dict[str, Any]) -> str:
    lines = [
        "# Benchmark comparison",
        "",
        data["measurement"],
        "",
        data["oracle_status"],
        "",
    ]
    targets = [row for row in data["group_ranges"] if "target_speedup" in row]
    if targets:
        lines += [
            f"Target: **{targets[0]['target_speedup']:g}×** baseline / current on each measured cell.",
            "Counts refer only to these receipts; latency, CPU, and diagnostic workloads are separate.",
            "",
            "| Group | Role | Metric | Reached target | Measured ratios | Observed cells |",
            "| --- | --- | --- | ---: | ---: | ---: |",
        ]
        lines.extend(
            f"| {r['group']} | {r['role']} | {r['metric']} | {r['target_met_cells']} | {r['measured_ratios']} | {r['observed_cells']} |"
            for r in targets
        )
        lines.append("")
    lines += [
        "| Group | Cell | Metric | Baseline p50 | Current p50 | Change | Speedup | Basis | Status |",
        "| --- | --- | --- | ---: | ---: | ---: | ---: | --- | --- |",
    ]
    for row in data["cells"]:
        p50 = row["p50"]
        before = f"{p50['baseline']:.3f}" if "baseline" in p50 else "—"
        after = f"{p50['current']:.3f}" if "current" in p50 else "—"
        change = (
            f"{row['change_percent']:+.1f}%"
            if row["change_percent"] is not None
            else "—"
        )
        role = " [diagnostic]" if row["role"] != "core" else ""
        ratio = f"{row['speedup']:.2f}×" if row["speedup"] is not None else "—"
        lines.append(
            f"| {row['group']} | {row['scope']}{role} | {row['metric']} | {before} | {after} | {change} | {ratio} | {row['change_method']} | {row['status']} |"
        )
    return "\n".join(lines) + "\n"


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "receipts",
        type=Path,
        nargs="+",
        help="Suite directory/result.json or standalone group receipt",
    )
    parser.add_argument("--json", type=Path, help="Write inspectable cell report")
    parser.add_argument(
        "--target-speedup",
        type=float,
        help="Count cells reaching this baseline/current time ratio",
    )
    parser.add_argument(
        "--markdown", type=Path, help="Write Markdown table; otherwise print it"
    )
    options = parser.parse_args()
    if options.target_speedup is not None and not (
        0 < options.target_speedup < math.inf
    ):
        parser.error("--target-speedup must be a positive finite ratio")
    data = report(options.receipts, options.target_speedup)
    if options.json:
        options.json.parent.mkdir(parents=True, exist_ok=True)
        options.json.write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8")
    text = markdown(data)
    if options.markdown:
        options.markdown.parent.mkdir(parents=True, exist_ok=True)
        options.markdown.write_text(text, encoding="utf-8")
    else:
        print(text, end="")


if __name__ == "__main__":
    main()
