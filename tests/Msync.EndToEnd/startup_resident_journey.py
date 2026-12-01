#!/usr/bin/env python3
"""Measure startup-only mapping residency after real Linux REPL and LSP startup."""

from __future__ import annotations

import argparse
import errno
import itertools
import json
import os
import random
import sqlite3
import statistics
import struct
import subprocess
import sys
import time
from contextlib import closing
from hashlib import sha256
from pathlib import Path
from typing import Any, TypedDict, cast

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tests/Performance"))

from interactive import Lsp
from journeys import Image
from repl_tail import load_terminal

PAGE = os.sysconf("SC_PAGE_SIZE")
PRESENT = 1 << 63


class Summary(TypedDict):
    medians: dict[str, float | int]
    paired_readiness_change_percent: float


def image_pages(binary: Path) -> tuple[int, int]:
    data = binary.read_bytes()
    assert data[:7] == b"\x7fELF\x02\x01\x01"
    table, = struct.unpack_from("<Q", data, 40)
    stride, count, string_index = struct.unpack_from("<HHH", data, 58)

    def header(index: int) -> tuple[int, ...]:
        return struct.unpack_from("<IIQQQQIIQQ", data, table + index * stride)

    strings = header(string_index)
    names = data[strings[4]:strings[4] + strings[5]]
    for index in range(count):
        name, _, _, _, offset, *_ = header(index)
        if names[name:names.index(0, name)] != b".msync.startup":
            continue
        magic, size, words, *_ = struct.unpack_from("<5Q", data, offset)
        assert magic == 0x315452415453534D
        start = offset + ((40 + words * 8 + 4095) // 4096) * 4096
        first = ((start + PAGE - 1) // PAGE) * PAGE
        end = ((start + size) // PAGE) * PAGE
        assert first < end
        return first, end
    raise AssertionError(f"startup image not found in {binary}")


def residency(binary: Path, pid: int, pages: tuple[int, int]) -> dict[str, int]:
    proc = Path("/proc") / str(pid)
    assert (proc / "exe").resolve() == binary
    first, end = pages
    inode = binary.stat().st_ino
    for line in (proc / "maps").read_text().splitlines():
        pointers, flags, offset, _, mapped_inode, *_ = line.split()
        if int(mapped_inode) != inode or "w" in flags or "x" in flags:
            continue
        lo, hi = (int(value, 16) for value in pointers.split("-"))
        start = int(offset, 16)
        if start > first or start + hi - lo < end:
            continue
        with (proc / "pagemap").open("rb") as table:
            table.seek(((lo + first - start) // PAGE) * 8)
            entries = table.read(((end - first) // PAGE) * 8)
        mapped_bytes = sum(bool(entry & PRESENT) for (entry,) in struct.iter_unpack("<Q", entries)) * PAGE
        stats = dict(line.split(":", 1) for line in (proc / "smaps_rollup").read_text().splitlines()[1:] if ":" in line)
        return {
            "image_pages_bytes": end - first,
            "image_resident_bytes": mapped_bytes,
            **{name + "_kib": int(stats[name].split()[0]) for name in ("Rss", "Pss", "Pss_Anon", "Pss_File")},
        }
    raise AssertionError(f"read-only startup image is not mapped in pid {pid}")


def repl(binary: Path, work: Path, pages: tuple[int, int]) -> dict[str, float | int]:
    terminal_type = load_terminal()
    started = time.perf_counter_ns()
    terminal = terminal_type(binary, work, ("--no-config", "--no-telemetry", "repl"), no_color=False)
    try:
        terminal.prompt(0)
        latency = (time.perf_counter_ns() - started) / 1e6
        memory = residency(binary, terminal.process.pid, pages)
        offset = len(terminal.plain)
        terminal.key(b"21 * 2")
        terminal.send(b"\r")
        terminal.prompt(terminal.line("42", offset))
    finally:
        terminal.finish(work / "terminal.log")
    assert terminal.process.returncode == 0
    return {"readiness_ms": latency, **memory}


def lsp(binary: Path, work: Path, pages: tuple[int, int], digest: str) -> dict[str, float | int]:
    client = Lsp(Image("measured", str(binary), "0.9.6", digest, binary.stat().st_size, {}), work)
    try:
        latency = client.initialize()
        memory = residency(binary, client.process.pid, pages)
        uri = (work / "editor.msync").as_uri()
        client.send("textDocument/didOpen", {
            "textDocument": {"uri": uri, "languageId": "msync", "version": 1, "text": "let leaf = ./item.txt;\n"}
        })
        _, hover = client.request("textDocument/hover", {"textDocument": {"uri": uri}, "position": {"line": 0, "character": 5}})
        assert "leaf: Path" in hover["contents"]["value"], hover
        client.close()
    finally:
        if client.process.poll() is None:
            client.abort()
    return {"readiness_ms": latency, **memory}


def arm_summary(base: list[dict[str, float | int]], other: list[dict[str, float | int]]) -> Summary:
    return {
        "medians": {key: statistics.median(sample[key] for sample in other) for key in other[0]},
        "paired_readiness_change_percent": statistics.median(
            100 * (y["readiness_ms"] / x["readiness_ms"] - 1) for x, y in zip(base, other, strict=True)
        ),
    }


def packet(message: dict[str, object]) -> bytes:
    payload = json.dumps(message, separators=(",", ":")).encode()
    return f"Content-Length: {len(payload)}\r\n\r\n".encode() + payload


def lsp_recorded(binary: Path, work: Path) -> dict[str, object]:
    db = work / "editor.sqlite"
    requests: list[dict[str, object]] = [
        {"jsonrpc": "2.0", "id": 1, "method": "initialize", "params": {"capabilities": {}}},
        {"jsonrpc": "2.0", "method": "initialized", "params": {}},
        {"jsonrpc": "2.0", "id": 2, "method": "shutdown", "params": {}},
        {"jsonrpc": "2.0", "method": "exit", "params": {}},
    ]
    reply = subprocess.run([binary, "--language-server", "--telemetry-level", "diagnostics", "--telemetry-db", db],
                           cwd=work, input=b"".join(map(packet, requests)), capture_output=True, timeout=30, check=True)
    assert not reply.stderr and b'"capabilities":' in reply.stdout and b'"id":2,"result":null' in reply.stdout
    with closing(sqlite3.connect(db)) as connection:
        (record, status), = connection.execute(
            "SELECT id, status FROM records WHERE name='startup.native.release'"
        ).fetchall()
        attributes: dict[str, str] = dict(connection.execute("SELECT key,value FROM attributes WHERE record_id=?", (record,)))
        metrics: dict[str, int] = dict(connection.execute("SELECT key,value_int FROM metrics WHERE record_id=?", (record,)))
        (root_status,), = connection.execute("SELECT status FROM records WHERE kind='span' AND parent_span_id IS NULL").fetchall()
    assert status == root_status == "ok" and attributes["startup.host"] == "language-server"
    assert metrics["image.advised_bytes"] > 0 and metrics["duration_ns"] > 0
    return {"status": status, "attributes": attributes, "metrics": metrics}


def repl_recorded(binary: Path, work: Path, libc_failure: Path | None) -> dict[str, Any]:
    trace = work / ("repl-eio.jsonl" if libc_failure else "repl.jsonl")
    env = dict(os.environ)
    if libc_failure is not None:
        env["LD_PRELOAD"] = str(libc_failure)
    reply = subprocess.run([binary, "--no-config", "--color", "never", "--telemetry-level", "diagnostics",
                            "--trace", trace, "repl"], cwd=work, env=env,
                           input=b'let impossible: Number = "text";\n21 * 2\n/quit\n',
                           capture_output=True, timeout=30, check=True)
    assert reply.stdout == b"42\n" and b"E0203" in reply.stderr and b"<repl:1>" in reply.stderr
    records = [cast(dict[str, Any], json.loads(line)) for line in trace.read_text().splitlines()]
    result, = [event for event in records if event["name"] == "startup.native.release"]
    assert result["attributes"]["startup.host"] == "repl"
    assert result["metrics"]["image.page_bytes"] > 0 and result["metrics"]["duration_ns"] > 0
    if libc_failure is None:
        assert result["status"] == "ok"
        assert result["metrics"]["image.advised_bytes"] == result["metrics"]["image.page_bytes"]
    else:
        assert result["status"] == "error" and result["metrics"]["image.advised_bytes"] == 0
        assert result["error_chain"][0]["raw_os_error"] == errno.EIO
    return result


def error_interposer(work: Path, bytes_to_advise: int) -> Path:
    source, library = work / "madvise-failure.c", work / "madvise-failure.so"
    source.write_text(f"""#define _GNU_SOURCE
#include <errno.h>
#include <sys/mman.h>
#include <sys/syscall.h>
#include <unistd.h>

int madvise(void *addr, size_t length, int advice)
{{
    if (advice == MADV_DONTNEED && length == {bytes_to_advise}) {{
        errno = EIO;
        return -1;
    }}
    return (int)syscall(SYS_madvise, addr, length, advice);
}}
""")
    subprocess.run(["cc", "-shared", "-fPIC", "-o", library, source], check=True)
    return library


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--binary", required=True, type=Path)
    parser.add_argument("--baseline", required=True, type=Path)
    parser.add_argument("--work", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument("--blocks", type=int, default=24)
    args = parser.parse_args()
    base, current, work, output = (path.resolve() for path in (args.baseline, args.binary, args.work, args.output))
    assert args.blocks > 0 and args.blocks % 6 == 0
    arms = [base, base, current]
    hashes = [sha256(binary.read_bytes()).hexdigest() for binary in arms]
    ranges = [image_pages(binary) for binary in arms]
    work.mkdir(parents=True, exist_ok=True)
    orders = list(itertools.permutations(range(3))) * (args.blocks // 6)
    random.Random(90123).shuffle(orders)
    results: dict[str, object] = {}
    for mode in ("repl", "lsp"):
        measured: list[list[dict[str, float | int]]] = [[], [], []]
        for order in orders:
            for index in order:
                directory = work / mode / str(index)
                directory.mkdir(parents=True, exist_ok=True)
                row = (repl(arms[index], directory, ranges[index]) if mode == "repl"
                       else lsp(arms[index], directory, ranges[index], hashes[index]))
                measured[index].append(row)
        summary = [arm_summary(measured[0], row) for row in measured]
        assert summary[0]["medians"]["image_resident_bytes"] == ranges[0][1] - ranges[0][0]
        assert summary[2]["medians"]["image_resident_bytes"] == 0
        results[mode] = {"summary": summary, "samples": measured}
        print(mode, json.dumps(summary), flush=True)
    faults = error_interposer(work, ranges[2][1] - ranges[2][0])
    results.update(lsp_recorded=lsp_recorded(current, work), repl_recorded=repl_recorded(current, work, None),
                   repl_errno=repl_recorded(current, work, faults))
    output.write_text(json.dumps({"images": hashes, "orders": orders, "results": results}, indent=2) + "\n")
    print("PASS: real REPL and LSP residency, exact replies and observable advisory failure")


if __name__ == "__main__":
    main()
