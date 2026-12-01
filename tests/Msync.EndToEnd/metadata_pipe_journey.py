#!/usr/bin/env python3
"""Compare Linux metadata flags and stdout failure semantics against a fixed CLI."""

from __future__ import annotations

import argparse
import errno
import hashlib
import json
import os
import pty
import re
import subprocess
import sys
from pathlib import Path
from typing import Any

ROOT: Path = Path(__file__).resolve().parents[2]


def close_stdout() -> None:
    os.close(1)


def invoke(
    binary: Path, arguments: list[str], sink: str, work: Path, mode: str = "auto"
) -> dict[str, Any]:
    environment = dict(
        os.environ,
        MSYNC_JIT=mode,
        MSYNC_JIT_CACHE="off",
        MSYNC_LLVM_LIBRARY=str(work / "not-present.so"),
    )
    command = [str(binary), *arguments]
    output = b""
    if sink == "pipe":
        result = subprocess.run(
            command,
            cwd=work,
            stdin=subprocess.DEVNULL,
            capture_output=True,
            timeout=30,
            check=False,
            env=environment,
        )
        output = result.stdout
    elif sink == "file":
        path = work / "version.out"
        path.write_bytes(b"old unrelated bytes")
        path.chmod(0o640)
        with path.open("wb") as stream:
            result = subprocess.run(
                command,
                cwd=work,
                stdin=subprocess.DEVNULL,
                stdout=stream,
                stderr=subprocess.PIPE,
                timeout=30,
                check=False,
                env=environment,
            )
        output = path.read_bytes()
        assert path.stat().st_mode & 0o777 == 0o640
    elif sink == "full":
        with Path("/dev/full").open("wb", buffering=0) as stream:
            result = subprocess.run(
                command,
                cwd=work,
                stdin=subprocess.DEVNULL,
                stdout=stream,
                stderr=subprocess.PIPE,
                timeout=30,
                check=False,
                env=environment,
            )
    elif sink == "closed":
        result = subprocess.run(
            command,
            cwd=work,
            stdin=subprocess.DEVNULL,
            stdout=None,
            stderr=subprocess.PIPE,
            preexec_fn=close_stdout,
            timeout=30,
            check=False,
            env=environment,
        )
    elif sink == "broken-pipe":
        read, write = os.pipe()
        os.close(read)
        try:
            result = subprocess.run(
                command,
                cwd=work,
                stdin=subprocess.DEVNULL,
                stdout=write,
                stderr=subprocess.PIPE,
                timeout=30,
                check=False,
                env=environment,
            )
        finally:
            os.close(write)
    elif sink == "tty":
        master, slave = pty.openpty()
        try:
            result = subprocess.run(
                command,
                cwd=work,
                stdin=subprocess.DEVNULL,
                stdout=slave,
                stderr=subprocess.PIPE,
                timeout=30,
                check=False,
                env=environment,
            )
            os.close(slave)
            slave = -1
            while True:
                try:
                    chunk = os.read(master, 4096)
                except OSError as error:
                    if error.errno == errno.EIO:
                        break
                    raise
                if not chunk:
                    break
                output += chunk
        finally:
            os.close(master)
            if slave != -1:
                os.close(slave)
    else:
        raise ValueError(sink)
    return {
        "command": command,
        "sink": sink,
        "jit_mode": mode,
        "exit_code": result.returncode,
        "stdout": output.decode("utf-8", errors="backslashreplace"),
        "stderr": result.stderr.decode("utf-8", errors="backslashreplace"),
    }


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--baseline", type=Path, required=True)
    parser.add_argument("--candidate", type=Path, required=True)
    parser.add_argument("--work", type=Path, required=True)
    args = parser.parse_args()
    work = args.work.resolve()
    if (
        not sys.platform.startswith("linux")
        or not work.is_relative_to(ROOT / ".temp")
        or work.exists()
    ):
        parser.error("Require Linux and a new repository .temp directory")
    work.mkdir(parents=True)
    baseline, candidate = args.baseline.resolve(), args.candidate.resolve()
    report: dict[str, Any] = {
        "status": "running",
        "measurement": "Exact CLI/descriptor compatibility, not timing. Invalid LLVM override verifies metadata does not initialize guest compilation.",
        "images": {
            name: {
                "path": str(binary),
                "sha256": hashlib.sha256(binary.read_bytes()).hexdigest(),
            }
            for name, binary in (("baseline", baseline), ("candidate", candidate))
        },
        "cases": [],
    }
    try:
        control = invoke(baseline, ["--version"], "pipe", work)
        assert (
            control["exit_code"] == 0
            and not control["stderr"]
            and re.fullmatch(r"msync \d+\.\d+\.\d+\n", control["stdout"])
        ), control
        options: list[list[str]] = [
            ["--version"],
            ["-V"],
            ["--no-config", "--version"],
            ["--version", "--no-config"],
            ["--no-telemetry", "-V"],
            ["--version", "--no-telemetry"],
            ["--no-config", "-V", "--no-telemetry"],
            ["--no-telemetry", "--no-config", "--version"],
            ["--", "--version"],
            ["--unknown-option", "-V"],
            ["--color", "always", "--version"],
            ["--trace", str(work / "must-not-exist.jsonl"), "--version"],
            ["--version", "--help"],
            ["--help", "-V"],
            ["--version", "--language-server"],
            ["--language-server", "-V"],
            ["--Version"],
            ["--version=1"],
        ]
        tests = [(arguments, "pipe", "auto") for arguments in options]
        tests.extend(
            ([flag], sink, mode)
            for flag in ("--version", "-V")
            for sink in ("file", "tty", "broken-pipe", "closed", "full")
            for mode in ("auto", "off", "force", "llvm")
        )
        tests.extend(
            ([flag], "pipe", mode)
            for flag in ("--version", "-V")
            for mode in ("off", "force", "llvm")
        )
        for arguments, sink, mode in tests:
            before = invoke(baseline, arguments, sink, work, mode)
            after = invoke(candidate, arguments, sink, work, mode)
            row = {
                "arguments": arguments,
                "sink": sink,
                "jit_mode": mode,
                "baseline": before,
                "candidate": after,
            }
            report["cases"].append(row)
            assert all(
                before[key] == after[key] for key in ("exit_code", "stdout", "stderr")
            ), row
        assert not (work / "must-not-exist.jsonl").exists()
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
