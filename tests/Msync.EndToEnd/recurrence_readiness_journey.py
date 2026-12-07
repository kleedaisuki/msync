"""Check ready numeric loops and preserve deferred parse failures across CLI routes."""

from __future__ import annotations

import argparse
import json
import os
import subprocess
from dataclasses import dataclass
from pathlib import Path
from tempfile import TemporaryDirectory
from typing import Any

ROOT = Path(__file__).resolve().parents[2]
RECURRENCE = ROOT / "tests/Performance/NativeJit/recurrence.msync"
Row = dict[str, Any]


@dataclass(frozen=True)
class Case:
    stdin: str
    stdout: str
    failure: tuple[str, str] | None = None
    probe: str | None = None


def invoke(
    binary: Path, work: Path, *args: str, stdin: str = ""
) -> subprocess.CompletedProcess[str]:
    return subprocess.run(
        [str(binary), "--no-config", "--color", "never", *args],
        check=False,
        cwd=work,
        env={**os.environ, "MSYNC_SOURCE_CACHE": str(work / "cache")},
        input=stdin,
        capture_output=True,
        encoding="utf-8",
        timeout=30,
    )


def traced(
    binary: Path, work: Path, *args: str, stdin: str
) -> tuple[subprocess.CompletedProcess[str], list[Row]]:
    trace = work / "run.jsonl"
    trace.unlink(missing_ok=True)
    flags = ("--trace", str(trace), "--telemetry-level", "diagnostics")
    result = invoke(binary, work, *flags, *args, stdin=stdin)
    return result, [json.loads(line) for line in trace.read_text().splitlines()]


def check_parse(
    failure: Row, identity: str, offset: int, spelling: str, reason: str
) -> None:
    attrs = failure["attributes"]
    assert attrs["diagnostic.code"] == "E0300", failure
    assert Path(attrs["source.file"]).name == identity, failure
    assert int(attrs["source.offset"]) == offset, failure
    assert int(attrs["source.length"]) == len(spelling), failure
    assert any(reason in cause["message"] for cause in failure["error_chain"]), failure


def check_probe(events: list[Row], script: Path, expected: str) -> None:
    [probe] = [r for r in events if r["name"] == "hpir.future.try_number"]
    attrs = probe["attributes"]
    assert attrs["function.name"] == "accumulate", probe
    assert Path(attrs["source.file"]).name == script.name, probe
    assert (attrs["probe.outcome"], probe["status"]) == (expected, "ok"), probe
    functions = {
        r["attributes"]["function.name"]: r["metrics"]
        for r in events
        if r["name"] == "vm.function"
    }
    gate = functions["accumulate"]
    if expected == "InvalidText":
        assert gate["future_number_probe_misses"] == 1, gate
        assert functions.get("accumulate.ready", {}).get("calls", 0) == 0, functions
        return
    assert gate["future_number_probe_hits"] == 1, gate
    raw = functions["accumulate.ready"]
    assert raw["calls"] == 1 and raw["future_lift_nodes"] == 0, raw


def check(
    binary: Path,
    work: Path,
    program: Path,
    script: Path,
    source: str,
    case: Case,
    level: str,
) -> None:
    result, events = traced(binary, work, level, "run", program.name, stdin=case.stdin)
    assert result.stdout == case.stdout, (case, result.stdout, result.stderr)
    if case.probe is not None:
        check_probe(events, script, case.probe)
    status: list[str] = [r["status"] for r in events if r["name"] == "run"]
    if case.failure is None:
        assert (result.returncode, result.stderr, status) == (0, "", ["ok"]), result
        return
    token, spelling = case.failure
    offset = source.index(spelling)
    end = offset + len(spelling)
    reason = f"Cannot cast String '{token}' to Number"
    assert result.returncode == 1 and status == ["error"], (result, status)
    assert f"error[E0300]: {reason}" in result.stderr, result.stderr
    if script == program:
        row = source.count("\n", 0, offset) + 1
        col = offset - source.rfind("\n", 0, offset)
        assert f"{script.name}:{row}:{col}" in result.stderr, result.stderr
        assert source.splitlines()[row - 1] in result.stderr, result.stderr
        assert "^" * len(spelling) in result.stderr, result.stderr
    else:
        assert f"{script.name} (source offset {offset}..{end})" in result.stderr, (
            result.stderr
        )
    for phase in ("hpir.scalar.parse", "execute"):
        [failure] = [r for r in events if r["name"] == phase and r["status"] == "error"]
        check_parse(failure, script.name, offset, spelling, reason)


def verify(
    binary: Path,
    work: Path,
    name: str,
    source: str,
    cases: tuple[Case, ...],
    level: str = "-O2",
) -> None:
    script = work / f"{name}.msync"
    artifact = script.with_suffix(".mexe")
    # Keep compiler offsets in exactly the source text used by the independent oracle.
    script.write_text(source, encoding="utf-8", newline="\n")
    result = invoke(
        binary,
        work,
        "--no-telemetry",
        level,
        "compile",
        script.name,
        "--prepare",
        "-o",
        artifact.name,
    )
    assert result.returncode == 0, result.stderr
    for program in (script, artifact):
        if program == artifact:
            script.unlink()
        for case in cases:
            check(binary, work, program, script, source, case, level)


def check_retained_error(binary: Path, work: Path) -> None:
    assignment = (
        "let a? = $std::io::read_line(); let b? = $std::io::read_line(); "
        'if a? or b? { $std::io::println("missing"); } else { '
        'keeper::n = b as Number; $std::io::println("stored"); };'
    )
    lines = (
        "let keeper = object { n: 1 };",
        assignment,
        "one",
        "bad",
        "keeper::n",
        "19+23",
    )
    result, records = traced(binary, work, "repl", stdin="\n".join(lines) + "\n")
    assert (result.returncode, result.stdout) == (0, "stored\n42\n"), result
    cast = "b as Number"
    offset = assignment.index(cast)
    assert result.stderr.count("error[E0300]") == 1, result.stderr
    assert f"<repl:2>:1:{offset + 1}" in result.stderr and cast in result.stderr, (
        result.stderr
    )
    chain = [
        r
        for r in records
        if r["name"] == "repl.submission"
        and r["attributes"].get("submission.kind") == "input"
    ]
    assert [r["status"] for r in chain] == ["ok", "ok", "error", "ok"], chain
    [parse] = [
        r
        for r in records
        if r["name"] == "hpir.scalar.parse" and r["status"] == "error"
    ]
    assert chain[2]["attributes"]["submission.source"] == "<repl:3>", chain
    for failure in (parse, chain[2]):
        check_parse(
            failure, "<repl:2>", offset, cast, "Cannot cast String 'bad' to Number"
        )


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--binary", type=Path, required=True)
    binary: Path = parser.parse_args().binary.resolve(strict=True)
    work_root = ROOT / ".temp"
    work_root.mkdir(exist_ok=True)
    source = RECURRENCE.read_text(encoding="utf-8")
    # Keep both malformed input texts distinct: the count fails before initial.
    cases = (
        Case("", "missing inputs\n"),
        Case("bad-count\n", "missing inputs\n"),
        Case("bad-count\nbad-initial\n", "armed\n", ("bad-count", "count as Number")),
        Case(
            "0\nbad-initial\n",
            "armed\n",
            ("bad-initial", "initial as Number"),
            "InvalidText",
        ),
        Case("0\n-0\n", "armed\n-0\n0\n"),
        Case("0\n -2.5e-2 \n", "armed\n-0.025\n0\n", probe="General"),
        Case("2\nNaN\n", "armed\nNaN\n2\n"),
        Case("4096\n4\n", "armed\n3.1250000505500126\n373\n", probe="ShortInteger"),
        Case("2\n16\n", "armed\n12.125\n2\n"),
        Case("2\n3\n", "armed\n3.2500000006125003\n0\n"),
    )
    guarded = source.replace(
        "    let i = 0;",
        """    $std::io::println("inside");
    if count == 0 { return object { value: 17, wraps: 0 }; };
    let i = 0;""",
    )
    with TemporaryDirectory(prefix="recurrence-readiness-", dir=work_root) as tmp:
        verify(binary, Path(tmp), "recurrence", source, cases)
        verify(
            binary,
            Path(tmp),
            "conditional-use",
            guarded,
            (
                Case("0\nbad-initial\n", "armed\ninside\n17\n0\n"),
                Case(
                    "1\nbad-initial\n",
                    "armed\ninside\n",
                    ("bad-initial", "initial as Number"),
                ),
                Case("1\n4\n", "armed\ninside\n2.75\n1\n"),
            ),
        )
        reversed_guard = source.replace(
            "if count? or initial?", "if initial? or count?"
        )
        verify(
            binary,
            Path(tmp),
            "reversed-guard",
            reversed_guard,
            (
                Case(
                    "bad-count\nbad-initial\n",
                    "armed\n",
                    ("bad-initial", "initial as Number"),
                ),
                Case("1\n4\n", "armed\n2.75\n1\n"),
            ),
        )
        fields = Path(__file__).parent / "fixtures/readiness_object_field_loop.msync"
        for level in ("-O0", "-O2"):
            verify(
                binary,
                Path(tmp),
                "field-loop",
                fields.read_text(encoding="utf-8"),
                (
                    Case("one\n2\n", "before\nhigh\n"),
                    Case("one\nbad\n", "before\n", ("bad", "b as Number")),
                ),
                level,
            )
        check_retained_error(binary, Path(tmp))
    print(
        "PASS: input readiness, unused casts, source diagnostics and detached execution"
    )


if __name__ == "__main__":
    main()
