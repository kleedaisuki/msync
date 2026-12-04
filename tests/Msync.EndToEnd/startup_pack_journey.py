#!/usr/bin/env python3
"""Verify the real MSBuild startup producer and the resulting native CLI."""

from __future__ import annotations

import argparse
import json
import os
import struct
import subprocess
import xml.etree.ElementTree as ET
from hashlib import sha256
from pathlib import Path
from typing import Any, NamedTuple

ROOT: Path = Path(__file__).resolve().parents[2]
MAGIC: int = 0x315452415453534D


class Section(NamedTuple):
    offset: int
    size: int
    kind: int
    address: int
    flags: int


def sections(binary: bytes) -> dict[str, Section]:
    assert binary[:7] == b"\x7fELF\x02\x01\x01"
    table: int = struct.unpack_from("<Q", binary, 40)[0]
    stride, count, string_index = struct.unpack_from("<HHH", binary, 58)
    headers = [struct.unpack_from("<IIQQQQIIQQ", binary, table + i * stride) for i in range(count)]
    strings = headers[string_index]
    names = binary[strings[4]:strings[4] + strings[5]]
    result: dict[str, Section] = {}
    for row in headers:
        name = names[row[0]:names.index(0, row[0])].decode("utf-8")
        result[name] = Section(row[4], row[5], row[1], row[3], row[2])
    return result


def hydration_symbol(binary: bytes, tables: dict[str, Section]) -> tuple[int, int]:
    machine, = struct.unpack_from("<H", binary, 18)
    relative_kind = {62: 8, 183: 1027}[machine]
    rela = tables[".rela.dyn"]
    relative: dict[int, int] = {
        address: addend
        for address, info, addend in struct.iter_unpack("<QQQ", binary[rela.offset:rela.offset + rela.size])
        if info == relative_kind
    }

    def offset(address: int) -> int:
        return next(
            sec.offset + address - sec.address for sec in tables.values()
            if sec.kind != 8 and sec.flags & 2 and sec.address <= address < sec.address + sec.size
        )

    def pointer(address: int) -> int:
        absolute = relative.get(address)
        return absolute if absolute is not None else int(struct.unpack_from("<Q", binary, offset(address))[0])

    modules = tables["__modules"]
    headers = {
        pointer(modules.address + i)
        for i in range(0, modules.size, 8)
    } - {0}
    header, = headers
    rows, stride, kind = struct.unpack_from("<HBB", binary, offset(header) + 12)
    assert (stride, kind) == (16, 1)
    row, = (
        header + 16 + i * stride for i in range(rows)
        if struct.unpack_from("<I", binary, offset(header) + 16 + i * stride)[0] == 207
    )
    size, = struct.unpack_from("<I", binary, offset(row) + 4)
    return offset(pointer(row + 8)), size


def digest(path: Path) -> str:
    return sha256(path.read_bytes()).hexdigest()


def invoke(argv: list[str], work: Path, environment: dict[str, str]) -> subprocess.CompletedProcess[bytes]:
    return subprocess.run(argv, cwd=work, env=environment, capture_output=True, timeout=120, check=False)


def task_project(path: Path) -> None:
    project = ET.Element("Project")
    task = ET.SubElement(project, "UsingTask", {
        "TaskName": "StartupPackTask", "TaskFactory": "RoslynCodeTaskFactory",
        "AssemblyFile": "$(MSBuildToolsPath)/Microsoft.Build.Tasks.Core.dll",
    })
    body = ET.SubElement(task, "Task")
    ET.SubElement(body, "Code", {
        "Type": "Class", "Language": "cs", "Source": str(ROOT / "src/Msync.Cli/Native/StartupPackTask.cs"),
    })
    for target, attributes in (("Reserve", {"NativeObject": "$(NativeObject)", "AssemblyOutput": "$(AssemblyOutput)"}),
                               ("Pack", {"Executable": "$(Executable)", "ReceiptOutput": "$(ReceiptOutput)"})):
        ET.SubElement(ET.SubElement(project, "Target", {"Name": target}), "StartupPackTask", attributes)
    ET.ElementTree(project).write(path, encoding="utf-8", xml_declaration=True)


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--binary", type=Path, required=True)
    parser.add_argument("--reference", type=Path, required=True)
    parser.add_argument("--native-object", type=Path, required=True)
    parser.add_argument("--dotnet", type=Path, default=Path("dotnet"))
    parser.add_argument("--work", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    binary, reference, native = args.binary.resolve(), args.reference.resolve(), args.native_object.resolve()
    work, output = args.work.resolve(), args.output.resolve()
    work.mkdir(parents=True, exist_ok=True)
    output.parent.mkdir(parents=True, exist_ok=True)
    temporary = work / "msbuild-temp"
    temporary.mkdir(exist_ok=True)
    environment = dict(os.environ, TMPDIR=str(temporary), MSYNC_JIT_CACHE="off")
    project = work / "startup-pack.proj"
    task_project(project)
    dotnet = str(args.dotnet.resolve()) if args.dotnet != Path("dotnet") else "dotnet"
    log_index = 0

    def msbuild(target: str, properties: dict[str, Path]) -> subprocess.CompletedProcess[bytes]:
        nonlocal log_index
        cmd = [dotnet, "msbuild", str(project), f"-t:{target}", "-v:minimal"]
        cmd.extend(f"-p:{name}={value}" for name, value in properties.items())
        result = invoke(cmd, work, environment)
        (work / f"msbuild-{log_index:02d}-{target}.log").write_bytes(result.stdout + result.stderr)
        log_index += 1
        return result

    assembly = work / "reserve.S"
    assert msbuild("Reserve", {"NativeObject": native, "AssemblyOutput": assembly}).returncode == 0
    reserve_before = (digest(assembly), assembly.stat().st_mtime_ns)
    assert msbuild("Reserve", {"NativeObject": native, "AssemblyOutput": assembly}).returncode == 0
    assert reserve_before == (digest(assembly), assembly.stat().st_mtime_ns)
    payload = binary.read_bytes()
    tables = sections(payload)
    assert ".symtab" not in tables, "Exercise the stock stripped Native AOT publication."
    reservation = tables[".msync.startup"]
    offset = reservation.offset
    marker, image_bytes, bitmap_words, pointer_sites, stream_commands = struct.unpack_from("<5Q", payload, offset)
    assert reservation.kind == 1 and marker == MAGIC
    assert image_bytes == sections(native.read_bytes())[".hydrated"].size
    assert bitmap_words == (image_bytes + 511) // 512
    receipt = work / "idempotent.json"
    pack_before = (digest(binary), binary.stat().st_mtime_ns, binary.stat().st_mode)
    assert msbuild("Pack", {"Executable": binary, "ReceiptOutput": receipt}).returncode == 0
    assert pack_before == (digest(binary), binary.stat().st_mtime_ns, binary.stat().st_mode)
    data_offset, data_size = hydration_symbol(payload, tables)
    stream_bytes, = struct.unpack_from("<i", payload, data_offset + 4)
    fixup_entries = (data_size - stream_bytes) // 4
    pack_receipt = json.loads(receipt.read_text())
    assert pack_receipt["elf_sha256"] == pack_before[0]
    assert pack_receipt["stream_bytes"] == stream_bytes > 8
    assert pack_receipt["fixup_table_entries"] == fixup_entries > 0
    corrupt = work / "corrupt-msync"
    damaged = bytearray(payload)
    image = offset + ((40 + bitmap_words * 8 + 4095) // 4096) * 4096
    damaged[image] ^= 1
    corrupt.write_bytes(damaged)
    corrupt_before = digest(corrupt)
    rejected = msbuild("Pack", {"Executable": corrupt})
    assert rejected.returncode != 0 and b"MSYNCSTARTUP002" in rejected.stdout + rejected.stderr
    assert b"Previously packed startup data" in rejected.stdout + rejected.stderr
    assert corrupt_before == digest(corrupt)
    for label, corruption_offset, invalid, cause in (
        ("stream-size", data_offset + 4, struct.pack("<i", data_size + 1), b"stream length is outside"),
        ("relocation-index", data_offset + 8, b"\xfa\xff\xff\xff", b"relocation index is outside"),
    ):
        damaged = bytearray(payload)
        damaged[corruption_offset:corruption_offset + len(invalid)] = invalid
        malformed = work / f"{label}-msync"
        malformed.write_bytes(damaged)
        malformed_before = digest(malformed)
        rejected = msbuild("Pack", {"Executable": malformed})
        diagnostic = rejected.stdout + rejected.stderr
        assert rejected.returncode != 0 and b"MSYNCSTARTUP002" in diagnostic
        assert str(malformed).encode() in diagnostic and cause in diagnostic
        assert malformed_before == digest(malformed)
    unpacked = work / "unpacked-msync"
    payload_without_marker = bytearray(payload)
    struct.pack_into("<Q", payload_without_marker, offset, 0)
    unpacked.write_bytes(payload_without_marker)
    unpacked.chmod(0o755)
    source = work / "unicode.msync"
    source.write_text('$std::io::println("hello \U00010400");\n', encoding="utf-8")
    bad_source = work / "failure.msync"
    bad_source.write_text('let impossible: Number = "text"; impossible;\n', encoding="utf-8")
    startup_error = invoke([str(unpacked), "--no-config", "--no-telemetry", "run", str(source)], work, environment)
    assert startup_error.returncode == 1 and not startup_error.stdout
    assert b"MSYNCSTARTUP003: missing packed startup data in the CLI executable" in startup_error.stderr
    outcomes: dict[str, Any] = {}
    for case, command, path in (("unicode", "run", source), ("diagnostic", "check", bad_source)):
        argv = ["--no-config", "--no-telemetry", command, str(path)]
        original = invoke([str(reference), *argv], work, environment)
        current = invoke([str(binary), *argv], work, environment)
        assert (original.returncode, original.stdout, original.stderr) == (current.returncode, current.stdout, current.stderr)
        if case == "unicode":
            assert current.returncode == 0 and current.stdout == "hello \U00010400\n".encode() and not current.stderr
        else:
            assert current.returncode == 1 and b"error[E0203]" in current.stderr and str(path).encode() in current.stderr
        trace = work / f"{case}.jsonl"
        recorded = invoke([str(binary), "--no-config", "--telemetry-level", "diagnostics", "--trace", str(trace),
                           command, str(path)], work, environment)
        assert (recorded.returncode, recorded.stdout, recorded.stderr) == (current.returncode, current.stdout, current.stderr)
        rows = [json.loads(line) for line in trace.read_text().splitlines()]
        root, = [row for row in rows if row["kind"] == "span" and row["parent_span_id"] is None]
        native_events = [row for row in rows if row["name"] in {
            "startup.native.materialize", "startup.native.copy", "startup.native.rebase"}]
        native = {row["name"]: row for row in native_events}
        assert len(native) == len(native_events)
        assert all(row["span_id"] == root["span_id"] and row["status"] == "ok" for row in native.values())
        timing: dict[str, int | str]
        if "startup.native.materialize" in native:
            assert len(native) == 1
            materialized = native["startup.native.materialize"]
            metrics = materialized["metrics"]
            assert root["attributes"]["startup.native.strategy"] == materialized["attributes"]["strategy"] == "fused-avx2"
            assert metrics["image.bytes"] == image_bytes and metrics["stream.commands_offline"] == stream_commands
            assert metrics["bitmap.words"] == bitmap_words and metrics["pointer.sites"] == pointer_sites
            assert metrics["duration_ns"] > 0 and metrics["relocation.lanes"] == 4
            timing = {"strategy": "fused-avx2", "materialize_ns": metrics["duration_ns"]}
        else:
            copy = native["startup.native.copy"]
            rebase = native["startup.native.rebase"]
            assert root["attributes"].get("startup.native.strategy", "scalar") == "scalar"
            assert copy["metrics"]["image.bytes"] == image_bytes and copy["metrics"]["stream.commands_offline"] == stream_commands
            assert rebase["metrics"]["bitmap.words"] == bitmap_words and rebase["metrics"]["pointer.sites"] == pointer_sites
            assert copy["metrics"]["duration_ns"] > 0 and rebase["metrics"]["duration_ns"] > 0
            timing = {"strategy": "scalar", "copy_ns": copy["metrics"]["duration_ns"], "rebase_ns": rebase["metrics"]["duration_ns"]}
        assert root["status"] == ("ok" if current.returncode == 0 else "error")
        outcomes[case] = {"exit": current.returncode, "stdout": current.stdout.decode(), "stderr": current.stderr.decode(),
                          **timing}
    output.write_text(json.dumps({"status": "complete", "binary_sha256": digest(binary), "reference_sha256": digest(reference),
                                  "hydrated_bytes": image_bytes, "bitmap_words": bitmap_words, "pointer_sites": pointer_sites,
                                  "stream_commands": stream_commands, "stream_bytes": stream_bytes,
                                  "fixup_table_entries": fixup_entries, "malformed_hydration_rejected": True,
                                  "reserve_idempotent": True, "pack_idempotent": True,
                                  "corruption_rejected_without_mutation": True, "unpacked_runtime_diagnostic": startup_error.stderr.decode(),
                                  "journeys": outcomes}, indent=2) + "\n")
    print("PASS: stripped native startup producer, exact Unicode/diagnostic CLI, idempotence and atomic failure")


if __name__ == "__main__":
    main()
