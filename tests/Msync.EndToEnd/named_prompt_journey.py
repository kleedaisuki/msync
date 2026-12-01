#!/usr/bin/env python3
"""Exercise named nullable input through foreground handoff and earlier-source failure."""
from __future__ import annotations

import argparse
import asyncio
import hashlib
import json
import os
import statistics
import time
from pathlib import Path
from typing import Any

from terminal_journey import Terminal

ROOT: Path = Path(__file__).resolve().parents[2]
OPTIONS: tuple[str, ...] = ("--no-config", "--no-telemetry", "--color", "never")


def terminal(binary: Path, directory: Path, rounds: int) -> dict[str, Any]:
    session: Terminal = Terminal(binary, directory, (*OPTIONS, "repl"))
    samples: list[dict[str, float]] = []
    try:
        session.prompt(0)
        for _ in range(rounds):
            session.key(b'let value? = $std::io::prompt($std::string::concat("DATA", "? "));')
            start: int = len(session.plain)
            begin: int = time.perf_counter_ns()
            session.send(b"\r")
            session.until(lambda: "DATA? " in session.plain[start:], "named program prompt")
            admission: float = (time.perf_counter_ns() - begin) / 1e6
            start = len(session.plain)
            begin = time.perf_counter_ns()
            session.send("实际输入🙂\ttext\r".encode())
            session.prompt(start)
            handoff: float = (time.perf_counter_ns() - begin) / 1e6
            observation: float = session.evaluate(
                r'match value { <^实际输入🙂\ttext$> => { "got:ok" }, _ => { "got:bad" } }', "got:ok")
            samples.append({"admission_ms": admission, "handoff_ms": handoff, "observation_ms": observation})
        session.key(b'let empty? = $std::io::prompt("EOF? ");')
        start = len(session.plain)
        session.send(b"\r")
        session.until(lambda: "EOF? " in session.plain[start:], "named EOF prompt")
        start = len(session.plain)
        session.send(b"\x04")
        session.prompt(start)
        session.evaluate('if empty is null { "EOF_OK" } else { "bad" }', "EOF_OK")
        session.key(b'let canceled? = $std::io::prompt("WAIT! ");')
        start = len(session.plain)
        session.send(b"\r")
        session.until(lambda: "WAIT! " in session.plain[start:], "named cancellation prompt")
        start = len(session.plain)
        session.send(b"\x03")
        session.until(lambda: "operation cancelled" in session.plain[start:], "named input cancellation")
        session.prompt(start)
        session.evaluate('"after-read-cancel"', "after-read-cancel")
    finally:
        session.finish(directory / "named-prompt-pty.raw")
    assert session.process.returncode == 0, session.plain
    return {"named_unicode_tab_regex": True, "named_eof": True, "named_ctrl_c_recovery": True,
        "samples": samples, "p50": {key: statistics.median(sample[key] for sample in samples) for key in samples[0]}}


async def failed_bytes(binary: Path, directory: Path) -> dict[str, bool]:
    trace: Path = directory / "failed-input.jsonl"
    process: asyncio.subprocess.Process = await asyncio.create_subprocess_exec(str(binary), "--no-config", "--color", "never",
        "--telemetry-level", "diagnostics", "--trace", str(trace), "repl", cwd=directory,
        stdin=asyncio.subprocess.PIPE, stdout=asyncio.subprocess.PIPE, stderr=asyncio.subprocess.PIPE)
    assert process.stdin is not None and process.stdout is not None and process.stderr is not None
    definition: bytes = b'fn saved_input() -> String? { $std::io::read_line() }; "DEFINED"\n'
    try:
        process.stdin.write(definition)
        await process.stdin.drain()
        assert await asyncio.wait_for(process.stdout.readline(), 15) == b"DEFINED\n"
        process.stdin.write(b'let pending? = saved_input(); $std::io::println("AFTER_STORE");\n')
        await process.stdin.drain()
        assert await asyncio.wait_for(process.stdout.readline(), 15) == b"AFTER_STORE\n"
        process.stdin.write(b"\xff\n")
        await process.stdin.drain()
        lines: list[bytes] = []
        while True:
            line: bytes = await asyncio.wait_for(process.stderr.readline(), 15)
            assert line, b"".join(lines)
            lines.append(line)
            if b"caused by:" in line:
                break
        error: bytes = b"".join(lines)
        assert b"error[E0300]" in error and b"[FF]" in error and b"<repl:1>" in error and definition.strip() in error, error
        process.stdin.write(b'"RECOVERED"\n/quit\n')
        await process.stdin.drain()
        output, errors = await asyncio.wait_for(process.communicate(), 15)
        assert process.returncode == 0 and output == b"RECOVERED\n" and not errors, (process.returncode, output, errors)
        (directory / "failed-input.stderr").write_bytes(error)
    finally:
        if process.returncode is None:
            process.kill()
            await process.wait()
    records: list[dict[str, Any]] = [json.loads(line) for line in trace.read_text().splitlines()]
    handoffs: list[dict[str, Any]] = [record for record in records if record.get("name") == "hpir.session.input_handoff"]
    assert any(record["status"] == "error" and record["attributes"].get("source.file") == "<repl:1>" for record in handoffs), handoffs
    assert any(record["status"] == "ok" and record["attributes"].get("input.outcome") == "retained-failure" for record in handoffs), handoffs
    return {"guest_store_did_not_demand": True, "earlier_source_E0300_excerpt_cause": True,
        "failed_receipt_revisit_not_new_failure": True, "same_session_recovery": True}



async def retained_scalar(binary: Path, directory: Path, target: str) -> dict[str, bool]:
    trace: Path = directory / f"retained-{target.lower()}.jsonl"
    process: asyncio.subprocess.Process = await asyncio.create_subprocess_exec(str(binary), "--no-config", "--color", "never",
        "--telemetry-level", "diagnostics", "--trace", str(trace), "repl", cwd=directory,
        stdin=asyncio.subprocess.PIPE, stdout=asyncio.subprocess.PIPE, stderr=asyncio.subprocess.PIPE)
    assert process.stdin is not None and process.stdout is not None and process.stderr is not None
    default: str = "0" if target == "Number" else "false"
    source: str = (f"let value? = $std::io::read_line(); let parsed = if value is null {{ {default} }} "
        f'else {{ value as {target} }}; $std::io::println("AFTER_STORE"); null')
    text: str = "not-a-number" if target == "Number" else "not-a-bool"
    try:
        process.stdin.write((source + "\n" + text + "\n").encode())
        await process.stdin.drain()
        assert await asyncio.wait_for(process.stdout.readline(), 15) == b"AFTER_STORE\n"
        process.stdin.write(b'$std::io::println("BEFORE_DEMAND"); parsed\n')
        await process.stdin.drain()
        assert await asyncio.wait_for(process.stdout.readline(), 15) == b"BEFORE_DEMAND\n"
        lines: list[bytes] = []
        while True:
            line: bytes = await asyncio.wait_for(process.stderr.readline(), 15)
            assert line, b"".join(lines)
            lines.append(line)
            if b"this runtime operation failed" in line:
                break
        error: bytes = b"".join(lines)
        assert b"error[E0300]" in error and b"<repl:1>" in error and f"value as {target}".encode() in error, error
        assert text.encode() in error and (b"invariant numeric text" if target == "Number" else b"nonemptiness") in error, error
        process.stdin.write(b'"RECOVERED"\n/quit\n')
        await process.stdin.drain()
        output, errors = await asyncio.wait_for(process.communicate(), 15)
        assert process.returncode == 0 and output == b"RECOVERED\n" and not errors, (process.returncode, output, errors)
        (directory / f"retained-{target.lower()}.stderr").write_bytes(error)
    finally:
        if process.returncode is None:
            process.kill()
            await process.wait()
    records: list[dict[str, Any]] = [json.loads(line) for line in trace.read_text().splitlines()]
    parses: list[dict[str, Any]] = [record for record in records if record.get("name") == "hpir.scalar.parse"]
    assert len(parses) == 1, parses
    parse: dict[str, Any] = parses[0]
    assert parse["status"] == "error" and parse["attributes"].get("source.file") == "<repl:1>", parse
    assert parse["attributes"].get("parse.result") == target and parse["attributes"].get("diagnostic.code") == "E0300", parse
    assert "parse.origin.function" in parse["attributes"] and "parse.origin.instruction" in parse["metrics"], parse
    return {f"retained_{target.lower()}_earlier_source_hint_recovery": True}


def main() -> None:
    parser: argparse.ArgumentParser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--binary", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--rounds", type=int, default=9)
    arguments: argparse.Namespace = parser.parse_args()
    binary: Path = arguments.binary.resolve()
    output: Path = arguments.output.resolve()
    output.parent.mkdir(parents=True, exist_ok=True)
    directory: Path = ROOT / ".temp/named-prompt-journey" / str(time.time_ns())
    directory.mkdir(parents=True)
    result: dict[str, Any] = {"binary": str(binary), "binary_sha256": hashlib.sha256(binary.read_bytes()).hexdigest(),
        "cpu_affinity": sorted(os.sched_getaffinity(0)), "rounds": arguments.rounds,
        "artifact_directory": str(directory), **terminal(binary, directory, arguments.rounds),
        **asyncio.run(failed_bytes(binary, directory)),
        **asyncio.run(retained_scalar(binary, directory, "Number")),
        **asyncio.run(retained_scalar(binary, directory, "Bool"))}
    output.write_text(json.dumps(result, indent=2, ensure_ascii=False) + "\n")
    print(json.dumps(result, indent=2, ensure_ascii=False))


if __name__ == "__main__":
    main()
