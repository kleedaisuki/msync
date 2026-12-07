"""Fresh-process source cache identity, diagnostics, optional storage and context binding."""

from __future__ import annotations

import argparse
import json
import os
import subprocess
import tempfile
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from typing import Any

ROOT = Path(__file__).resolve().parents[2]
Event = dict[str, Any]
SETUP = (
    "let CacheSet = $std::containers::Set; let test_set = CacheSet::new(Number); "
    "CacheSet::insert(test_set, 1); CacheSet::remove(test_set, 1);\n"
)


def run(
    binary: Path,
    cwd: Path,
    cache: Path | str,
    source: Path,
    optimization: int = 2,
    stdin: str = "",
    command: str = "run",
) -> tuple[subprocess.CompletedProcess[str], list[Event]]:
    trace = cwd / "run.jsonl"
    trace.unlink(missing_ok=True)
    result = subprocess.run(
        [
            str(binary),
            "--no-config",
            "--color",
            "never",
            "--telemetry-level",
            "phases",
            "--trace",
            str(trace),
            command,
            f"-O{optimization}",
            str(source),
        ],
        cwd=cwd,
        env={**os.environ, "MSYNC_SOURCE_CACHE": str(cache)},
        input=stdin,
        text=True,
        capture_output=True,
        timeout=60,
        check=False,
    )
    return result, [json.loads(row) for row in trace.read_text().splitlines()]


def event(rows: list[Event], name: str) -> Event:
    [row] = [row for row in rows if row["name"] == name]
    return row


def verify(binary: Path, work: Path) -> None:
    cache = work / "cache"
    source = work / "move.msync"
    source.write_text(SETUP + "input.bin -> output.bin;\n", encoding="utf-8")
    for directory, content, outcome in (
        ("a", b"first", "miss"),
        ("b", b"second", "hit"),
    ):
        cwd = work / directory
        cwd.mkdir()
        (cwd / "input.bin").write_bytes(content)
        result, rows = run(binary, cwd, cache, source)
        assert result.returncode == 0, result.stderr
        assert (cwd / "output.bin").read_bytes() == content
        assert (
            event(rows, "compiler.source_cache.read")["attributes"]["cache.outcome"]
            == outcome
        )
        assert event(rows, "prepare")["status"] == "ok"
        assert any(row["name"] == "compiler.analyze" for row in rows) == (
            outcome == "miss"
        )
    result, rows = run(binary, work / "b", cache, source, command="check")
    assert result.returncode == 0 and result.stdout == f"{source}: valid\n", result
    assert (
        event(rows, "compiler.source_cache.read")["attributes"]["cache.use"]
        == "successful-check"
    )
    assert not any(
        row["name"] in ("compiler.analyze", "prepare", "compiler.hpir.image.decode")
        for row in rows
    )
    original = source.stat()
    source.write_text(SETUP + "input.bin -> output.two;\n", encoding="utf-8")
    os.utime(source, ns=(original.st_atime_ns, original.st_mtime_ns))
    result, rows = run(binary, work / "a", cache, source)
    assert (
        result.returncode == 0 and (work / "a/output.two").read_bytes() == b"first"
    ), result
    assert (
        event(rows, "compiler.source_cache.read")["attributes"]["cache.outcome"]
        == "miss"
    )
    result, rows = run(binary, work / "a", cache, source, optimization=0)
    assert (
        result.returncode == 0
        and event(rows, "compiler.source_cache.read")["attributes"]["cache.outcome"]
        == "miss"
    )
    # Successful compilation can be reused even when the subsequent run fails on user input.
    source = work / "bad.msync"
    source.write_text(
        SETUP
        + "let s? = $std::io::read_line();\nif s is not null { $std::io::println((s as Number) as String); };\n"
    )
    cold, rows = run(binary, work, cache, source, stdin="bad\n")
    assert (
        cold.returncode == 1 and "E0300" in cold.stderr and "s as Number" in cold.stderr
    ), cold
    assert (
        event(rows, "compiler.source_cache.store")["attributes"]["cache.outcome"]
        == "stored"
    )
    warm, rows = run(binary, work, cache, source, stdin="bad\n")
    assert (warm.returncode, warm.stderr) == (cold.returncode, cold.stderr)
    assert (
        event(rows, "compiler.source_cache.read")["attributes"]["cache.outcome"]
        == "hit"
    )
    recovered, _ = run(binary, work, cache, source, stdin="42\n")
    assert recovered.returncode == 0 and recovered.stdout == "42\n", recovered
    renamed = work / "moved.msync"
    source.rename(renamed)
    failed, rows = run(binary, work, cache, renamed, stdin="bad\n")
    assert failed.returncode == 1 and str(renamed) in failed.stderr, failed
    assert (
        event(rows, "compiler.source_cache.read")["attributes"]["cache.outcome"]
        == "miss"
    )
    for entry in cache.glob("source-*"):
        data = bytearray(entry.read_bytes())
        data[-1] ^= 0x80
        entry.write_bytes(data)
    result, rows = run(binary, work, cache, renamed, stdin="17\n")
    assert result.returncode == 0 and result.stdout == "17\n", result
    assert (
        event(rows, "compiler.source_cache.read")["attributes"]["cache.reason"]
        == "entry-authentication"
    )
    invalid, rows = run(binary, work, renamed, renamed, stdin="19\n")
    assert invalid.returncode == 0 and invalid.stdout == "19\n"
    assert event(rows, "run")["status"] == "ok"
    assert (
        event(rows, "compiler.source_cache.store")["attributes"]["cache.outcome"]
        == "write-failed"
    )
    renamed.write_text('let n: Number = "x";\n')
    broken, rows = run(binary, work, cache, renamed)
    assert (
        broken.returncode == 1
        and str(renamed) in broken.stderr
        and '"x"' in broken.stderr
    ), broken
    assert not any(row["name"] == "compiler.source_cache.store" for row in rows)
    bypass, rows = run(binary, work, "off", renamed)
    assert (bypass.returncode, bypass.stderr) == (broken.returncode, broken.stderr)
    assert (
        event(rows, "compiler.source_cache.lookup")["attributes"]["cache.reason"]
        == "configured-off"
    )


def verify_coincident_writers(binary: Path, work: Path) -> None:
    script = work / "shared.msync"
    script.write_text(SETUP + '$std::io::println("shared");\n')
    cache = work / "parallel-cache"
    roots = [work / f"writer-{i}" for i in range(3)]
    for root in roots:
        root.mkdir()
    with ThreadPoolExecutor(max_workers=len(roots)) as pool:
        jobs = [pool.submit(run, binary, root, cache, script) for root in roots]
        for job in jobs:
            result, _ = job.result()
            assert (result.returncode, result.stdout, result.stderr) == (
                0,
                "shared\n",
                "",
            )
    resumed, rows = run(binary, roots[0], cache, script)
    assert resumed.returncode == 0 and resumed.stdout == "shared\n"
    assert (
        event(rows, "compiler.source_cache.read")["attributes"]["cache.outcome"]
        == "hit"
    )
    assert len(list(cache.iterdir())) == 2, list(cache.iterdir())


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--binary", required=True, type=Path)
    args = parser.parse_args()
    temporary = ROOT / ".temp"
    temporary.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=temporary) as work:
        verify(args.binary.resolve(), Path(work))
        verify_coincident_writers(args.binary.resolve(), Path(work))
    print(
        "Source cache: content, origin, level, fresh effects, diagnostics, recovery and storage passed."
    )


if __name__ == "__main__":
    main()
