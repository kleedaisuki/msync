#!/usr/bin/env python3
"""Check frozen HPIR integer tables, source identities and owning decode failures."""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import sqlite3
import struct
import subprocess
import sys
from contextlib import closing
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any

ROOT: Path = Path(__file__).resolve().parents[2]
SOURCE: str = """fn make(seed: Number) {
    let value = seed;
    fn add(step: Number) -> Number { value = value + step; value };
    add
};
let add = make(3);
let line? = $std::io::read_line();
if line is null {
    $std::io::println("missing");
} else {
    let n = line as Number;
    let rows = $std::ranges::materialize([object { n: n }, object { n: n + 1 }]);
    let total = 0;
    for row in rows { total = total + add(row::n); };
    $std::io::println(total as String);
};
"""


@dataclass
class Wire:
    data: bytes
    at: int = 0
    offsets: list[dict[str, Any]] = field(default_factory=list)
    sources: list[str] = field(default_factory=list)

    def integer(self) -> int:
        value = int(struct.unpack_from("<i", self.data, self.at)[0])
        self.at += 4
        return value

    def byte(self) -> int:
        value = self.data[self.at]
        self.at += 1
        return value

    def text(self) -> str:
        size = self.integer()
        value = self.data[self.at : self.at + size * 2].decode(
            "utf-16le", errors="surrogatepass"
        )
        self.at += size * 2
        return value

    def table(self, kind: str, extent: int = 0, owner: str = "") -> None:
        count_at = self.at
        count = self.integer()
        values = [self.integer() for _ in range(count)]
        self.offsets.append(
            {
                "kind": kind,
                "count_at": count_at,
                "data_at": count_at + 4,
                "values": values,
                "extent": extent,
                "owner": owner,
            }
        )

    def skip_table(self, width: int) -> None:
        count = self.integer()
        self.at += count * width

    def walk(self) -> None:
        assert self.data[:9] == b"MSHPIR\0\x08\x00"
        self.at = 9
        assert self.byte() == 0, (
            "This fixture intentionally inspects a relocatable image"
        )
        self.byte()
        self.integer()
        for _ in range(self.integer()):
            extent = self.integer()
            self.integer()
            self.table("layout base pointer", extent)
            self.table("layout borrow", extent)
        self.skip_table(8)
        for _ in range(self.integer()):
            service = self.byte()
            self.integer()
            self.byte()
            self.skip_table(1)
            if service == 9:  # ProcessStart's additional typed argument vector.
                self.skip_table(1)
        for _ in range(self.integer()):
            self.text()
        self.skip_table(6)
        self.table("type cells")
        self.integer()
        self.byte()
        for _ in range(self.integer()):
            owner = self.text()
            extent = self.integer()
            self.byte()
            self.skip_table(5)
            self.skip_table(21)
            for _ in range(self.integer()):
                self.integer()
                self.table("call arguments", extent, owner)
            for _ in range(self.integer()):
                self.integer()
                self.sources.append(self.text())
                self.integer()
                self.integer()
            for _ in range(self.integer()):
                self.integer()
                self.table("base root", extent, owner)
                self.table("borrowed root", extent, owner)
        assert [self.integer(), self.integer(), self.integer()] == [0, 0, 0], (
            "No effects/selectors are used by this fixture"
        )
        assert self.at == len(self.data)

    def counters(self) -> dict[str, int]:
        recent: str | None = None
        reused = materialized = units = 0
        for source in self.sources:
            count = len(source.encode("utf-16le", errors="surrogatepass")) // 2
            units += count
            if count <= 256 and source == recent:
                reused += 1
            else:
                materialized += 1
                if count <= 256:
                    recent = source
        tables = [table for table in self.offsets if table["values"]]
        return {
            "decode.offset_tables": len(tables),
            "decode.offset_values": sum(len(table["values"]) for table in tables),
            "decode.bulk_offset_tables": len(tables)
            if sys.byteorder == "little"
            else 0,
            "decode.source_identity_reuses": reused,
            "decode.source_identity_materializations": materialized,
            "decode.source_identity_code_units": units,
        }


def invoke(
    binary: Path,
    work: Path,
    arguments: list[str],
    stdin: str = "",
    database: Path | None = None,
) -> dict[str, Any]:
    flags = (
        ["--no-telemetry"]
        if database is None
        else ["--telemetry-db", str(database), "--telemetry-level", "diagnostics"]
    )
    argv = [str(binary), "--no-config", "--color", "never", *flags, *arguments]
    result = subprocess.run(
        argv,
        cwd=work,
        input=stdin,
        text=True,
        capture_output=True,
        timeout=60,
        check=False,
        env={**os.environ, "MSYNC_JIT": "off", "MSYNC_JIT_CACHE": "off"},
    )
    row: dict[str, Any] = {
        "command": argv,
        "exit_code": result.returncode,
        "stdout": result.stdout,
        "stderr": result.stderr,
    }
    if database:
        with closing(sqlite3.connect(database)) as sql:
            assert sql.execute(
                "SELECT status,exporter_error FROM sessions"
            ).fetchall() == [("complete", None)]
            row["decode_metrics"] = dict(
                sql.execute(
                    "SELECT m.key,SUM(m.value_int) FROM records r JOIN metrics m ON r.id=m.record_id WHERE r.name='compiler.hpir.image.decode' GROUP BY m.key"
                )
            )
            row["failed_spans"] = sql.execute(
                "SELECT name FROM spans WHERE status='error'"
            ).fetchall()
            row["artifact_paths"] = sql.execute(
                "SELECT value FROM attributes WHERE key='artifact.path'"
            ).fetchall()
    return row


def run_case(
    baseline: Path, candidate: Path, work: Path, long_name: bool
) -> dict[str, Any]:
    directory = (
        work / ("long-" + "a" * 145) / ("nested-" + "b" * 120) if long_name else work
    )
    directory.mkdir(parents=True)
    source = directory / "frozen 𐐀.msync"
    source.write_text(SOURCE, encoding="utf-8")
    artifact = work / "frozen.mso"
    prepare = invoke(
        baseline, work, ["compile", "-O2", str(source), "-o", str(artifact)]
    )
    assert prepare["exit_code"] == 0 and not prepare["stderr"], prepare
    data = artifact.read_bytes()
    wire = Wire(data)
    wire.walk()
    expected = wire.counters()
    cases: list[dict[str, Any]] = []
    for name, binary in (("baseline", baseline), ("candidate", candidate)):
        good = invoke(
            binary, work, ["run", str(artifact)], "5\n", work / f"{name}-valid.sqlite"
        )
        assert (good["exit_code"], good["stdout"], good["stderr"]) == (0, "22\n", ""), (
            good
        )
        listing = invoke(binary, work, ["disassemble", str(artifact), "--json"])
        assert listing["exit_code"] == 0
        bad_value = invoke(binary, work, ["run", str(artifact)], "bad\n")
        begin = SOURCE.index("line as Number")
        location = f"source offset {begin}..{begin + len('line as Number')}"
        assert (
            bad_value["exit_code"] != 0
            and "E0300" in bad_value["stderr"]
            and str(source) in bad_value["stderr"]
            and location in bad_value["stderr"]
        ), bad_value
        row: dict[str, Any] = {
            "image": name,
            "valid": good,
            "listing_sha256": hashlib.sha256(listing["stdout"].encode()).hexdigest(),
            "source_failure": bad_value,
        }
        cases.append(row)
        if name == "candidate":
            assert all(
                good["decode_metrics"].get(key) == value
                for key, value in expected.items()
            ), (expected, good)
    assert cases[0]["listing_sha256"] == cases[1]["listing_sha256"]
    assert cases[0]["source_failure"]["stderr"] == cases[1]["source_failure"]["stderr"]
    root = next(
        table
        for table in reversed(wire.offsets)
        if table["kind"] == "base root" and table["values"]
    )
    truncated = work / "truncated-root.mso"
    truncated.write_bytes(data[: root["data_at"] + 4 * len(root["values"]) - 1])
    corrupt = bytearray(data)
    struct.pack_into("<i", corrupt, root["data_at"], -1)
    invalid = work / "invalid-root.mso"
    invalid.write_bytes(corrupt)
    count = bytearray(data)
    struct.pack_into("<i", count, root["count_at"], 2147483647)
    huge = work / "oversized-root-count.mso"
    huge.write_bytes(count)
    failures: list[dict[str, Any]] = []
    violations: list[str] = []
    for malformed in (truncated, invalid, huge):
        for name, binary in (("baseline", baseline), ("candidate", candidate)):
            row = invoke(
                binary,
                work,
                ["run", str(malformed)],
                "5\n",
                work / f"{name}-{malformed.stem}.sqlite",
            )
            failures.append({"artifact": malformed.name, "image": name, **row})
            assert (
                row["exit_code"] != 0
                and not row["stdout"]
                and malformed.name in row["stderr"]
            ), row
            assert ("artifact.read",) in row["failed_spans"] and (
                "compiler.hpir.image.decode",
            ) in row["failed_spans"], row
            cause = (
                f"Invalid HPIR base root in '{root['owner']}' offset -1 (extent {root['extent']})"
                if malformed == invalid
                else "HPIR image table length exceeds remaining data"
            )
            assert (
                cause in row["stderr"] and (str(malformed),) in row["artifact_paths"]
            ), row
            if name == "candidate" and "error[E0401]" not in row["stderr"]:
                violations.append(f"{malformed.name}: missing owning E0401")
    recovery = invoke(candidate, work, ["run", str(artifact)], "5\n")
    assert (recovery["exit_code"], recovery["stdout"], recovery["stderr"]) == (
        0,
        "22\n",
        "",
    ), recovery
    assert artifact.read_bytes() == data
    return {
        "status": "failed" if violations else "complete",
        "violations": violations,
        "artifact_sha256": hashlib.sha256(data).hexdigest(),
        "expected_decode_metrics": expected,
        "root_table": root,
        "cases": cases,
        "failures": failures,
        "recovery": recovery,
    }


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--baseline", type=Path, required=True)
    parser.add_argument("--candidate", type=Path, required=True)
    parser.add_argument("--work", type=Path, required=True)
    args = parser.parse_args()
    work = args.work.resolve()
    if not work.is_relative_to(ROOT / ".temp") or work.exists():
        parser.error("Require new repository .temp work directory")
    work.mkdir(parents=True)
    report: dict[str, Any] = {
        "status": "running",
        "measurement": "Independent frozen-wire/value/diagnostic acceptance, no timing claims",
        "cases": [],
    }
    try:
        for name, long_name in (("short", False), ("long", True)):
            report["cases"].append(
                run_case(
                    args.baseline.resolve(),
                    args.candidate.resolve(),
                    work / name,
                    long_name,
                )
            )
        assert all(case["status"] == "complete" for case in report["cases"]), report[
            "cases"
        ]
        report["status"] = "complete"
    except Exception as error:
        report.update(status="failed", error=str(error))
        raise
    finally:
        (work / "result.json").write_text(
            json.dumps(report, indent=2) + "\n", encoding="utf-8"
        )
        print(work / "result.json")


if __name__ == "__main__":
    main()
