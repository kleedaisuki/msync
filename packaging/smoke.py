#!/usr/bin/env python3
"""Exercise a packaged executable through source and both binary IR stages."""

from __future__ import annotations

import argparse
import json
import os
import shutil
import sqlite3
import subprocess
import sys
import tempfile
from collections.abc import Sequence
from contextlib import closing
from functools import partial
from pathlib import Path
from typing import Any

from llvm_runtime import VERSION as LLVM_VERSION

ROOT = Path(__file__).resolve().parents[1]


def run(
    binary: Path, arguments: Sequence[str], cwd: Path, runner: Path | None = None
) -> str:
    prefix = [str(runner)] if runner else []
    result = subprocess.run(
        [*prefix, str(binary), *arguments, "--no-config"],
        cwd=cwd,
        check=True,
        capture_output=True,
        text=True,
        encoding="utf-8",
    )
    return result.stdout


def journey(binary: Path, workspace: Path, runner: Path | None = None) -> None:
    execute = partial(run, binary, cwd=workspace, runner=runner)
    payload = "installed artifact payload 可莉\n".encode()
    (workspace / "source.txt").write_bytes(payload)
    source = workspace / "sync.msync"
    source.write_text(
        "fn copy_one(source: Path, destination: Path) { source -> destination };\ncopy_one(source.txt, output.txt);\n",
        encoding="utf-8",
    )
    execute(["check", "sync.msync"])
    execute(["run", "sync.msync", "--dry-run"])
    assert not (workspace / "output.txt").exists(), "Dry-run wrote destination"
    execute(["compile", "sync.msync", "-o", "sync.mso"])
    execute(["bind-ir", "sync.mso", "-o", "sync.mexe"])
    execute(["plan-ir", "sync.mexe"])
    assert not (workspace / "output.txt").exists(), (
        "Compilation/binding executed a transfer"
    )
    execute(["run", "sync.msync"])
    assert (workspace / "output.txt").read_bytes() == payload
    source.unlink()
    for artifact in ("sync.mso", "sync.mexe"):
        (workspace / "output.txt").unlink()
        execute(["run", artifact])
        assert (workspace / "output.txt").read_bytes() == payload, artifact
    (workspace / "output.txt").unlink()
    execute(["run-ir", "sync.mexe"])
    assert (workspace / "output.txt").read_bytes() == payload
    database = workspace / "telemetry.sqlite"
    execute(
        [
            "run",
            "sync.mso",
            "--telemetry-db",
            str(database),
            "--telemetry-level",
            "diagnostics",
        ]
    )
    with closing(sqlite3.connect(database)) as connection:
        assert connection.execute("PRAGMA application_id").fetchone() == (0x4D53594E,)
        assert connection.execute("PRAGMA user_version").fetchone() == (1,)
        assert connection.execute("SELECT status FROM sessions").fetchall() == [
            ("complete",)
        ]
        names = {row[0] for row in connection.execute("SELECT name FROM records")}
        assert {"run", "hpir.effect.transfer"} <= names, names
    print(
        "PASS: packaged source, dry-run, source-free .mso/.mexe, bound IR bytes and native SQLite telemetry"
    )


def standard_library(binary: Path, workspace: Path, runner: Path | None = None) -> None:
    workspace.mkdir()
    shutil.copyfile(ROOT / "packaging/stdlib-smoke.msync", workspace / "stdlib.msync")
    run(binary, ["run", "stdlib.msync"], workspace, runner)
    outputs: dict[str, bytes] = {
        "payload": b"installed standard library",
        "status": b"ready",
        "windows-spelling": rb"D:\Code\agents\target\new\runtime\artifacts",
        "quoted-content": b'say "hello"',
    }
    for name, expected in outputs.items():
        assert (workspace / "std-output" / name).read_bytes() == expected, name
    print(
        "PASS: packaged standard library, recursive directory creation and exact output bytes"
    )


def llvm_launch(
    binary: Path, workspace: Path, trace: Path, environment: dict[str, str],
    runner: Path | None,
) -> list[dict[str, Any]]:
    prefix: list[str] = [str(runner)] if runner else []
    result: subprocess.CompletedProcess[str] = subprocess.run(
        [*prefix, str(binary), "--no-config", "run-ir", "numeric.mexe", "--trace", str(trace), "--telemetry-level", "diagnostics"],
        cwd=workspace,
        env=environment,
        check=True,
        capture_output=True,
        text=True,
        encoding="utf-8",
        timeout=120,
    )
    expected = "1249975000\n0\nsuccess\nfolder/file.txt\nfolder/file.txt\n"
    assert result.stdout == expected and not result.stderr, result
    records: list[dict[str, Any]] = [json.loads(line) for line in trace.read_text(encoding="utf-8").splitlines()]
    assert any(
        row.get("name") == "hpir.execute" and isinstance(attributes := row.get("attributes"), dict)
        and attributes.get("dispatch.engine") == "machine.llvm" and attributes.get("jit.backend") == "llvm"
        for row in records
    ), "Packaged typed journey did not execute the LLVM backend"
    expected_inline = {"process.exit_code", "process.success", "path.Qualify"}
    observed_inline = {
        row["attributes"]["native.name"]
        for row in records
        if row["name"] == "vm.native" and row["metrics"].get("machine_inline_calls", 0) > 0
    }
    assert expected_inline <= observed_inline, expected_inline - observed_inline
    assert records[-1].get("status") == "ok", records[-1]
    return records


def string_literal(value: str) -> str:
    return '"' + value.replace('"', '""') + '"'


def llvm_jit(binary: Path, workspace: Path, runner: Path | None = None) -> None:
    workspace.mkdir()
    source: Path = workspace / "numeric.msync"
    executable = runner if runner is not None else binary
    args = [str(binary), "--version"] if runner is not None else ["--version"]
    child_args = ", ".join(map(string_literal, args))
    source.write_text(
        "fn select(flag: Bool) -> Connection { if flag { ssh://jit-types.invalid } else { $wsl } };\n"
        'fn project(connection: Connection) -> String { (connection @ "folder/file.txt") as String };\n'
        "fn status(child: Process) -> Number { child::exit_code };\n"
        "fn passed(child: Process) -> Bool { child::success };\n"
        f"let executable: Path = {string_literal(str(executable))};\n"
        f"let child = release executable({child_args});\n"
        "let ready = child::exit_code;\n"
        "let i = 0; let total = 0;\n"
        "loop { if i >= 50000 { break; }; total = total + i; i = i + 1; };\n"
        "$std::io::println(total as String);\n"
        "$std::io::println(status(child) as String);\n"
        'if passed(child) { $std::io::println("success"); } else { $std::io::println("failure"); };\n'
        "$std::io::println(project(select(ready == 0)));\n"
        "$std::io::println(project(select(ready != 0)));\n",
        encoding="utf-8",
    )
    run(binary, ["compile", source.name, "-O2", "-o", "numeric.mso"], workspace, runner)
    run(binary, ["bind-ir", "numeric.mso", "-o", "numeric.mexe"], workspace, runner)
    source.unlink()
    (workspace / "numeric.mso").unlink()
    cache: Path = (workspace / "object-cache").resolve()
    environment: dict[str, str] = {**os.environ, "MSYNC_JIT": "llvm", "MSYNC_JIT_CACHE": str(cache)}
    environment.pop("MSYNC_LLVM_LIBRARY", None)
    records: list[dict[str, Any]] = llvm_launch(binary, workspace, workspace / "jit.jsonl", environment, runner)
    digest_backend: str = "platform-sha256" if binary.suffix == ".exe" else "llvm-sha256-v1"
    llvm_digest(records, digest_backend)
    library: Path = binary.parent / ("LLVM-C.dll" if binary.suffix == ".exe" else "libLLVM.so.22.1")
    assert any(
        row.get("name") == "hpir.llvm.compile" and isinstance(attributes := row.get("attributes"), dict)
        and attributes.get("llvm.version") == LLVM_VERSION
        and Path(str(attributes.get("llvm.library"))).resolve() == library.resolve()
        for row in records
    ), "LLVM compilation did not use the packaged, pinned adjacent library"
    assert any(
        row["name"] == "hpir.llvm.cache.open" and row["attributes"].get("cache.outcome") == "available"
        and Path(row["attributes"]["cache.directory"]).resolve() == cache
        for row in records
    ), "LLVM did not open the isolated package-smoke cache"
    assert any(
        row["name"] == "hpir.llvm.cache.read" and row["attributes"].get("cache.outcome") == "miss"
        for row in records
    ), "First LLVM launch did not begin with a fresh cache"
    assert any(
        row["name"] == "hpir.llvm.cache.write" and row["attributes"].get("cache.outcome") == "stored"
        and row["metrics"].get("cache.entry_bytes", 0) > 0 and row["metrics"].get("cache.objects", 0) > 0
        for row in records
    ), "First LLVM launch did not store reusable native objects"
    ir_work: set[str] = {"hpir.machine.emit.function", "hpir.llvm.compile", "hpir.llvm.parse", "hpir.llvm.optimize", "hpir.llvm.add_module", "hpir.llvm.materialize"}
    assert ir_work.issubset(row["name"] for row in records), "Cold LLVM launch did not expose actual IR compilation phases"
    assert any(
        row["name"] == "hpir.machine.emit"
        and row["metrics"].get("process.projection_sites", 0) > 0
        and row["metrics"].get("connection.remote_qualification_sites", 0) > 0
        for row in records
    ), "Cold LLVM launch did not emit native Process and Connection sites"
    cached: list[dict[str, Any]] = llvm_launch(binary, workspace, workspace / "jit-cached.jsonl", environment, runner)
    llvm_digest(cached, digest_backend)
    assert any(
        row["name"] == "hpir.llvm.cache.read" and row["attributes"].get("cache.outcome") == "hit"
        and row["metrics"].get("cache.entry_bytes", 0) > 0 and row["metrics"].get("cache.objects", 0) > 0
        for row in cached
    ), "Second fresh LLVM process did not read stored native objects"
    assert any(
        row["name"] == "hpir.llvm.load_objects" and row["attributes"].get("objects.published") == "true"
        and row["attributes"].get("llvm.version") == LLVM_VERSION
        and row["metrics"].get("input.bytes", 0) > 0 and row["metrics"].get("objects.added", 0) > 0
        and row["metrics"].get("object.bytes", 0) > 0 and row["metrics"].get("object.text_bytes", 0) > 0
        for row in cached
    ), "Second LLVM process did not link and publish positive native-object/text bytes"
    assert not ir_work.intersection(row["name"] for row in cached), "Cached LLVM launch repeated IR emission or compilation"
    print("PASS: packaged LLVM ORC stores/reloads source-free numeric, process and connection machine code")


def llvm_digest(records: list[dict[str, Any]], backend: str) -> None:
    phases: set[str] = {"hpir.llvm.cache.identity", "hpir.llvm.cache.authenticate"}
    observed: set[str] = {
        row["name"] for row in records
        if row.get("attributes", {}).get("cache.digest.backend") == backend
    }
    assert phases <= observed, f"LLVM identity/authentication did not use {backend}: {phases - observed}"


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--binary", required=True, type=Path)
    parser.add_argument("--runner", type=Path)
    args = parser.parse_args()
    runner: Path | None = args.runner
    if runner is not None and runner.is_file():
        runner = runner.resolve()
    elif runner is not None:
        executable = shutil.which(str(runner))
        if executable is None:
            parser.error(f"Runner not found: {runner}")
        runner = Path(executable).absolute()
    temporary = ROOT / ".temp"
    temporary.mkdir(exist_ok=True)
    workspace: Path = Path(tempfile.mkdtemp(prefix="package-smoke-", dir=temporary))
    try:
        binary = args.binary.resolve()
        journey(binary, workspace, runner)
        standard_library(binary, workspace / "stdlib", runner)
        llvm_jit(binary, workspace / "llvm", runner)
    except Exception:
        print(f"Package smoke diagnostics retained in {workspace}", file=sys.stderr)
        raise
    else:
        shutil.rmtree(workspace)


if __name__ == "__main__":
    main()
