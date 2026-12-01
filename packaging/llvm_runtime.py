#!/usr/bin/env python3
"""Build and stage the pinned, target-native LLVM ORC runtime dependency."""

from __future__ import annotations

import argparse
import ctypes
import hashlib
import json
import os
import platform
import re
import shutil
import subprocess
import sys
import tarfile
import urllib.request
from collections.abc import Sequence
from pathlib import Path
from typing import Any, cast

import llvm_orc
import llvm_sha256

ROOT: Path = Path(__file__).resolve().parents[1]
MANIFEST: Path = Path(__file__).with_name("llvm-runtime.json")
CONFIG: dict[str, Any] = json.loads(MANIFEST.read_text(encoding="utf-8"))
VERSION: str = str(CONFIG["version"])
VARIANT: str = VERSION + "-" + str(CONFIG["variant"])
FILENAMES: dict[str, str] = cast(dict[str, str], CONFIG["filenames"])
RECEIPT: str = "llvm-runtime.json"
NOTICES: str = "LLVM-THIRD-PARTY-NOTICES.txt"


def bridge_identity() -> dict[str, str]:
    return {
        "abi": str(CONFIG["bridge"]["abi"]),
        "source_sha256": sha256(Path(__file__).parent / CONFIG["bridge"]["source"]),
        "cmake_sha256": sha256(Path(__file__).parent / CONFIG["bridge"]["cmake"]),
    }


def orc_bridge_identity() -> dict[str, str]:
    return {
        "abi": str(CONFIG["orc_bridge"]["abi"]),
        "source_sha256": sha256(Path(__file__).parent / CONFIG["orc_bridge"]["source"]),
    }


def write_notices(source: Path, destination: Path) -> None:
    paths: tuple[str, ...] = (
        "llvm/lib/Support/BLAKE3/LICENSE", "llvm/lib/Support/COPYRIGHT.regex",
        "llvm/lib/Support/xxhash.cpp", "llvm/lib/Support/MD5.cpp",
        "llvm/lib/Support/SHA1.cpp", "llvm/lib/Support/SHA256.cpp",
        "llvm/lib/Support/regstrlcpy.c", "llvm/lib/Support/ConvertUTF.cpp",
        "llvm/include/llvm/Support/ConvertUTF.h", "llvm/include/llvm/ADT/bit.h",
    )
    sections: list[str] = [f"Third-party notices carried by the pinned LLVM {VERSION} sources."]
    for relative in paths:
        text: str = (source / relative).read_text(encoding="utf-8")
        if relative.endswith((".cpp", ".c", ".h")):
            comments: list[str] = []
            remaining: str = text.lstrip()
            while remaining.startswith(("//", "/*")):
                separator: str = "\n" if remaining.startswith("//") else "*/"
                comment, _, remaining = remaining.partition(separator)
                comments.append(comment + separator)
                remaining = remaining.lstrip()
            text = "".join(comments)
        sections.append(f"\n{'=' * 78}\n{relative}\n{'=' * 78}\n{text}")
    (destination / NOTICES).write_text("\n".join(sections), encoding="utf-8")


def sha256(path: Path) -> str:
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def runtime_requirements(path: Path, rid: str) -> dict[str, Any]:
    if rid.startswith("win-"):
        imports: str = subprocess.check_output(["dumpbin", "/nologo", "/dependents", str(path)], text=True)
        return {"format": "PE", "needed": re.findall(r"(?mi)^\s+([\w.-]+\.dll)\s*$", imports)}
    dynamic: str = subprocess.check_output(["readelf", "--wide", "--dynamic", str(path)], text=True)
    versions: str = subprocess.check_output(["readelf", "--wide", "--version-info", str(path)], text=True)
    symbols: str = subprocess.check_output(["readelf", "--wide", "--dyn-syms", str(path)], text=True)
    required: list[tuple[int, ...]] = [tuple(map(int, match.split("."))) for match in re.findall(r"\bGLIBC_([\d.]+)", versions)]
    floor: str = ".".join(map(str, max(required)))
    return {
        "format": "ELF", "needed": re.findall(r"Shared library: \[([^\]]+)\]", dynamic),
        "glibc_floor": floor,
        "glibc_floor_symbols": re.findall(r"\b([^\s@]+)@GLIBC_" + re.escape(floor) + r"\b", symbols),
    }


def host_rid() -> str:
    system: str | None = {"Linux": "linux", "Windows": "win"}.get(platform.system())
    machine: str | None = {"x86_64": "x64", "amd64": "x64", "aarch64": "arm64", "arm64": "arm64"}.get(platform.machine().lower())
    rid: str = f"{system}-{machine}"
    if rid not in FILENAMES:
        raise ValueError(f"Unsupported LLVM runtime build host: {platform.platform()}")
    return rid


def execute(arguments: Sequence[str]) -> None:
    print("+ " + " ".join(arguments), flush=True)
    subprocess.run(arguments, cwd=ROOT, check=True)


def configure_msvc() -> None:
    if os.name != "nt" or shutil.which("cl") is not None:
        return
    base: str = os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)")
    vswhere: Path = Path(base) / "Microsoft Visual Studio/Installer/vswhere.exe"
    installation: str = subprocess.check_output(
        [str(vswhere), "-latest", "-products", "*", "-requires", "Microsoft.VisualStudio.Component.VC.Tools.x86.x64", "-property", "installationPath"],
        text=True,
    ).strip()
    if not installation:
        raise ValueError("LLVM runtime build needs Visual Studio's x64 C++ toolchain")
    script: Path = Path(installation) / "Common7/Tools/VsDevCmd.bat"
    shell: str = os.environ.get("ComSpec", "cmd.exe")
    # cmd.exe owns the quoting after /c; list2cmdline would backslash-escape those quotes.
    command: str = f'{subprocess.list2cmdline([shell])} /d /s /c ""{script}" -no_logo -arch=amd64 && set"'
    environment: str = subprocess.check_output(command, text=True)
    for line in environment.splitlines():
        if "=" in line and not line.startswith("="):
            name, value = line.split("=", 1)
            os.environ[name] = value
    if shutil.which("cl") is None or shutil.which("dumpbin") is None:
        raise ValueError(f"{script} did not expose the x64 C++ toolchain")


def source_tree() -> Path:
    archive: Path = ROOT / ".cache/llvm" / f"llvm-project-{VERSION}.src.tar.xz"
    archive.parent.mkdir(parents=True, exist_ok=True)
    if not archive.is_file():
        partial: Path = archive.with_suffix(archive.suffix + ".download")
        print(f"Downloading pinned LLVM {VERSION}: {CONFIG['bytes']} bytes", flush=True)
        with urllib.request.urlopen(str(CONFIG["url"]), timeout=120) as response, partial.open("wb") as output:
            shutil.copyfileobj(response, output)
        if partial.stat().st_size != CONFIG["bytes"] or sha256(partial) != CONFIG["sha256"]:
            partial.unlink()
            raise ValueError("Pinned LLVM source download does not match llvm-runtime.json")
        partial.replace(archive)
    if archive.stat().st_size != CONFIG["bytes"] or sha256(archive) != CONFIG["sha256"]:
        raise ValueError(f"Cached LLVM source hash mismatch: {archive}")
    destination: Path = ROOT / ".cache/llvm" / f"llvm-project-{VERSION}.src"
    marker: Path = destination / ".msync-source-sha256"
    if marker.is_file() and marker.read_text(encoding="ascii").strip() == CONFIG["sha256"]:
        return destination
    prefix: str = f"llvm-project-{VERSION}.src/"
    with tarfile.open(archive, "r:xz") as bundle:
        members: list[tarfile.TarInfo] = [
            member for member in bundle
            if member.name.startswith(tuple(prefix + part for part in ("llvm/", "cmake/", "third-party/")))
            and not member.name.startswith(tuple(prefix + "llvm/" + part for part in ("test/", "unittests/", "docs/")))
        ]
        bundle.extractall(archive.parent, members=members, filter="data")
    marker.write_text(str(CONFIG["sha256"]) + "\n", encoding="ascii")
    return destination


def cmake_arguments(source: Path, build: Path, rid: str) -> list[str]:
    target: str = "AArch64" if rid == "linux-arm64" else "X86"
    options: dict[str, str] = {
        "CMAKE_BUILD_TYPE": "Release",
        "LLVM_TARGETS_TO_BUILD": target,
        "LLVM_DYLIB_COMPONENTS": ";".join(CONFIG["components"]),
        "LLVM_INCLUDE_TESTS": "OFF",
        "LLVM_INCLUDE_EXAMPLES": "OFF",
        "LLVM_INCLUDE_BENCHMARKS": "OFF",
        "LLVM_INCLUDE_DOCS": "OFF",
        "LLVM_BUILD_TOOLS": "OFF",
        "LLVM_ENABLE_ASSERTIONS": "OFF",
        "LLVM_ENABLE_ZLIB": "OFF",
        "LLVM_ENABLE_ZSTD": "OFF",
        "LLVM_ENABLE_LIBXML2": "OFF",
        "LLVM_ENABLE_LIBEDIT": "OFF",
        "LLVM_ENABLE_FFI": "OFF",
        "LLVM_ENABLE_Z3_SOLVER": "OFF",
        "LLVM_ENABLE_CURL": "OFF",
        "LLVM_ENABLE_HTTPLIB": "OFF",
        "LLVM_PARALLEL_LINK_JOBS": "1",
        "CMAKE_PROJECT_LLVM_INCLUDE": str(Path(__file__).parent / CONFIG["bridge"]["cmake"]),
        "MSYNC_LLVM_SHA256_SOURCE": str(Path(__file__).parent / CONFIG["bridge"]["source"]),
        "MSYNC_LLVM_ORC_SOURCE": str(Path(__file__).parent / CONFIG["orc_bridge"]["source"]),
    }
    if rid == "win-x64":
        options["LLVM_BUILD_LLVM_C_DYLIB"] = "ON"
        options["CMAKE_MSVC_RUNTIME_LIBRARY"] = "MultiThreaded"
    else:
        options["LLVM_BUILD_LLVM_DYLIB"] = "ON"
        options["LLVM_STATIC_LINK_CXX_STDLIB"] = "ON"
    return ["cmake", "-S", str(source / "llvm"), "-B", str(build), "-G", "Ninja", *[f"-D{name}={value}" for name, value in options.items()]]


def probe(path: Path) -> dict[str, Any]:
    """Exercise the exported ORC API, rather than accepting a matching filename."""
    library: ctypes.CDLL = ctypes.CDLL(str(path.resolve(strict=True)))
    exports: tuple[str, ...] = (
        "LLVMGetVersion", "LLVMOrcCreateLLJIT", "LLVMOrcDisposeLLJIT",
        "LLVMContextCreate", "LLVMOrcCreateNewThreadSafeContextFromLLVMContext",
        "LLVMOrcDisposeThreadSafeContext", "LLVMOrcCreateNewThreadSafeModule",
        "LLVMOrcLLJITAddLLVMIRModule", "LLVMOrcLLJITGetMainJITDylib",
        "LLVMOrcLLJITGetDataLayoutStr", "LLVMOrcLLJITGetTripleString",
        "LLVMOrcLLJITLookup", "LLVMParseIRInContext", "LLVMRunPasses",
        "LLVMCreatePassBuilderOptions", "LLVMDisposePassBuilderOptions",
        "LLVMGetErrorMessage", "LLVMDisposeErrorMessage",
        "LLVMGetDefaultTargetTriple", "LLVMGetTargetFromTriple",
        "LLVMCreateTargetMachine", "LLVMDisposeTargetMachine",
        "LLVMGetHostCPUName", "LLVMGetHostCPUFeatures",
        "LLVMOrcCreateLLJITBuilder", "LLVMOrcDisposeLLJITBuilder",
        "LLVMOrcJITTargetMachineBuilderCreateFromTargetMachine",
        "LLVMOrcLLJITBuilderSetJITTargetMachineBuilder",
        "LLVMOrcLLJITGetExecutionSession", "LLVMOrcLLJITGetObjTransformLayer",
        "LLVMOrcObjectTransformLayerSetTransform", "LLVMGetBufferSize",
        "LLVMCreateBinary", "LLVMDisposeBinary", "LLVMObjectFileCopySectionIterator",
        "LLVMObjectFileIsSectionIteratorAtEnd", "LLVMGetSectionName",
        "LLVMGetSectionSize", "LLVMDisposeSectionIterator", "LLVMMoveToNextSection",
        "LLVMOrcJITDylibCreateResourceTracker", "LLVMOrcResourceTrackerRemove",
        "LLVMOrcReleaseResourceTracker", "LLVMOrcLLJITAddLLVMIRModuleWithRT",
        "LLVMOrcExecutionSessionSetErrorReporter", "LLVMParseIRInContext2",
        "LLVMOrcDisposeThreadSafeModule", "LLVMDisposeModule", "LLVMContextDispose",
        "LLVMCreateMemoryBufferWithMemoryRangeCopy", "LLVMDisposeMemoryBuffer",
        "LLVMSetTarget", "LLVMSetDataLayout", "LLVMDisposeMessage",
        "LLVMPassBuilderOptionsSetVerifyEach", "LLVMOrcLLJITGetGlobalPrefix",
        "LLVMOrcCreateDynamicLibrarySearchGeneratorForProcess", "LLVMOrcJITDylibAddGenerator",
        "LLVMGetBufferStart", "LLVMOrcLLJITAddObjectFileWithRT",
    )
    exports += llvm_orc.EXPORTS
    for symbol in exports:
        getattr(library, symbol)
    major, minor, patch = ctypes.c_uint(), ctypes.c_uint(), ctypes.c_uint()
    version_function: Any = library.LLVMGetVersion
    version_function.argtypes = [ctypes.POINTER(ctypes.c_uint)] * 3
    version_function.restype = None
    version_function(ctypes.byref(major), ctypes.byref(minor), ctypes.byref(patch))
    actual: str = f"{major.value}.{minor.value}.{patch.value}"
    if actual != VERSION:
        raise ValueError(f"LLVM runtime {path} is {actual}; packaging requires pinned {VERSION}")
    native: str = "AArch64" if host_rid() == "linux-arm64" else "X86"
    for suffix in ("TargetInfo", "Target", "TargetMC", "AsmPrinter"):
        initialize: Any = getattr(library, f"LLVMInitialize{native}{suffix}")
        initialize.argtypes = []
        initialize.restype = None
        initialize()
    def api(name: str, arguments: list[Any], result: Any) -> Any:
        function: Any = getattr(library, name)
        function.argtypes = arguments
        function.restype = result
        return function

    def consume_error(error: int | None) -> None:
        if not error:
            return
        message: int = api("LLVMGetErrorMessage", [ctypes.c_void_p], ctypes.c_void_p)(error)
        try:
            detail: str = ctypes.string_at(message).decode("utf-8", errors="replace")
        finally:
            api("LLVMDisposeErrorMessage", [ctypes.c_void_p], None)(message)
        raise ValueError(f"LLVM ORC probe failed for {path}: {detail}")

    create: Any = library.LLVMOrcCreateLLJIT
    create.argtypes = [ctypes.POINTER(ctypes.c_void_p), ctypes.c_void_p]
    create.restype = ctypes.c_void_p
    def make_builder() -> int:
        messages: list[int] = [api(name, [], ctypes.c_void_p)() for name in ("LLVMGetDefaultTargetTriple", "LLVMGetHostCPUName", "LLVMGetHostCPUFeatures")]
        try:
            target: ctypes.c_void_p = ctypes.c_void_p()
            target_error: ctypes.c_void_p = ctypes.c_void_p()
            target_status: int = api("LLVMGetTargetFromTriple", [ctypes.c_void_p, ctypes.POINTER(ctypes.c_void_p), ctypes.POINTER(ctypes.c_void_p)], ctypes.c_int)(messages[0], ctypes.byref(target), ctypes.byref(target_error))
            if target_status:
                try:
                    raise ValueError(f"LLVM target selection failed: {ctypes.string_at(target_error).decode('utf-8', errors='replace')}")
                finally:
                    api("LLVMDisposeMessage", [ctypes.c_void_p], None)(target_error)
            machine: int = api("LLVMCreateTargetMachine", [ctypes.c_void_p] * 4 + [ctypes.c_int] * 3, ctypes.c_void_p)(target, *messages, 1, 2, 1)
            if not machine:
                raise ValueError(f"LLVM target-machine creation failed: {path}")
            target_builder: int = api("LLVMOrcJITTargetMachineBuilderCreateFromTargetMachine", [ctypes.c_void_p], ctypes.c_void_p)(machine)
            builder: int = api("LLVMOrcCreateLLJITBuilder", [], ctypes.c_void_p)()
            api("LLVMOrcLLJITBuilderSetJITTargetMachineBuilder", [ctypes.c_void_p] * 2, None)(builder, target_builder)
        finally:
            for allocated in messages:
                api("LLVMDisposeMessage", [ctypes.c_void_p], None)(allocated)
        return builder

    jit: ctypes.c_void_p = ctypes.c_void_p()
    error: int | None = create(ctypes.byref(jit), make_builder())
    consume_error(error)
    dispose: Any = library.LLVMOrcDisposeLLJIT
    dispose.argtypes = [ctypes.c_void_p]
    dispose.restype = ctypes.c_void_p
    try:
        context: int = api("LLVMContextCreate", [], ctypes.c_void_p)()
        shared_context: int = api("LLVMOrcCreateNewThreadSafeContextFromLLVMContext", [ctypes.c_void_p], ctypes.c_void_p)(context)
        try:
            source: bytes = b"define i64 @msync_llvm_probe(i64 %n) { %r = add i64 %n, 1 ret i64 %r }"
            buffer: int = api("LLVMCreateMemoryBufferWithMemoryRangeCopy", [ctypes.c_char_p, ctypes.c_size_t, ctypes.c_char_p], ctypes.c_void_p)(source, len(source), b"msync-llvm-probe")
            module: ctypes.c_void_p = ctypes.c_void_p()
            message: ctypes.c_void_p = ctypes.c_void_p()
            status: int = api("LLVMParseIRInContext", [ctypes.c_void_p, ctypes.c_void_p, ctypes.POINTER(ctypes.c_void_p), ctypes.POINTER(ctypes.c_void_p)], ctypes.c_int)(context, buffer, ctypes.byref(module), ctypes.byref(message))
            if status:
                try:
                    detail = ctypes.string_at(message).decode("utf-8", errors="replace")
                finally:
                    api("LLVMDisposeMessage", [ctypes.c_void_p], None)(message)
                raise ValueError(f"LLVM IR probe did not parse: {detail}")
            options: int = api("LLVMCreatePassBuilderOptions", [], ctypes.c_void_p)()
            try:
                api("LLVMPassBuilderOptionsSetVerifyEach", [ctypes.c_void_p, ctypes.c_int], None)(options, 0)
                consume_error(api("LLVMRunPasses", [ctypes.c_void_p, ctypes.c_char_p, ctypes.c_void_p, ctypes.c_void_p], ctypes.c_void_p)(module, llvm_orc.PIPELINE.encode(), None, options))
            finally:
                api("LLVMDisposePassBuilderOptions", [ctypes.c_void_p], None)(options)
            shared: int = api("LLVMOrcCreateNewThreadSafeModule", [ctypes.c_void_p, ctypes.c_void_p], ctypes.c_void_p)(module, shared_context)
            dylib: int = api("LLVMOrcLLJITGetMainJITDylib", [ctypes.c_void_p], ctypes.c_void_p)(jit)
            consume_error(api("LLVMOrcLLJITAddLLVMIRModule", [ctypes.c_void_p] * 3, ctypes.c_void_p)(jit, dylib, shared))
            address: ctypes.c_uint64 = ctypes.c_uint64()
            consume_error(api("LLVMOrcLLJITLookup", [ctypes.c_void_p, ctypes.POINTER(ctypes.c_uint64), ctypes.c_char_p], ctypes.c_void_p)(jit, ctypes.byref(address), b"msync_llvm_probe"))
            calculate: Any = ctypes.CFUNCTYPE(ctypes.c_uint64, ctypes.c_uint64)(address.value)
            if calculate(41) != 42:
                raise ValueError("LLVM ORC probe generated an incorrect result")
        finally:
            api("LLVMOrcDisposeThreadSafeContext", [ctypes.c_void_p], None)(shared_context)
    finally:
        consume_error(dispose(jit))
    return {"version": actual, "target": native, "required_exports": exports, "ir_pipeline": llvm_orc.PIPELINE, "codegen_optimization": 1, "orc_compile_execute": "passed", "sha256_bridge": llvm_sha256.probe(library), "orc_bridge": llvm_orc.probe(library, make_builder)}


def verify(directory: Path, rid: str, *, load: bool) -> dict[str, Any]:
    receipt: dict[str, Any] = json.loads((directory / RECEIPT).read_text(encoding="utf-8"))
    library: Path = directory / FILENAMES[rid]
    if receipt.get("rid") != rid or receipt.get("version") != VERSION or receipt.get("source_sha256") != CONFIG["sha256"]:
        raise ValueError(f"LLVM runtime receipt is not the pinned {rid} build: {directory}")
    if receipt.get("library_sha256") != sha256(library):
        raise ValueError(f"LLVM runtime bytes changed after the recorded build: {library}")
    if receipt.get("bridge") != bridge_identity() or not receipt.get("probe", {}).get("sha256_bridge", {}).get("available"):
        raise ValueError(f"LLVM runtime does not include the matching bundled SHA-256 bridge: {directory}")
    if receipt.get("orc_bridge") != orc_bridge_identity() or not receipt.get("probe", {}).get("orc_bridge", {}).get("available"):
        raise ValueError(f"LLVM runtime does not include the matching bundled ORC bridge: {directory}")
    if load:
        check: dict[str, Any] = probe_isolated(library)
        for bridge in ("sha256_bridge", "orc_bridge"):
            if not check[bridge]["available"]:
                raise ValueError(f"Bundled LLVM runtime is missing {bridge} exports: {library}")
    return receipt


def probe_isolated(path: Path) -> dict[str, Any]:
    result: subprocess.CompletedProcess[str] = subprocess.run(
        [sys.executable, str(Path(__file__).resolve()), "--probe", str(path.resolve())],
        text=True, capture_output=True, check=False,
    )
    if result.returncode:
        raise ValueError(f"LLVM runtime probe failed for {path} (exit {result.returncode}): {result.stderr.strip()}")
    return cast(dict[str, Any], json.loads(result.stdout))


def build_runtime(rid: str, jobs: int) -> Path:
    if rid != host_rid():
        raise ValueError("Build the LLVM runtime on its native target host; cross-package only an already built runtime")
    output: Path = ROOT / "artifacts/native/llvm" / VARIANT / rid
    if (output / RECEIPT).is_file():
        verify(output, rid, load=True)
        return output
    source: Path = source_tree()
    configure_msvc()
    build: Path = ROOT / ".temp/llvm-runtime" / VERSION / rid
    arguments: list[str] = cmake_arguments(source, build, rid)
    execute(arguments)
    target: str = "LLVM-C" if rid.startswith("win-") else "LLVM"
    execute(["cmake", "--build", str(build), "--target", target, "--config", "Release", "--parallel", str(jobs)])
    filename: str = FILENAMES[rid]
    candidates: list[Path] = [path for path in build.rglob(filename) if path.is_file()]
    if not candidates and not rid.startswith("win-"):
        candidates = [path for path in (build / "lib").glob("libLLVM*.so*") if path.is_file()]
    if len(candidates) != 1:
        raise ValueError(f"Expected one LLVM runtime from {build}, found: {candidates}")
    output.mkdir(parents=True, exist_ok=True)
    library: Path = output / filename
    shutil.copyfile(candidates[0].resolve(), library)
    if rid.startswith("linux-"):
        execute(["strip", "--strip-unneeded", str(library)])
    check: dict[str, Any] = probe_isolated(library)
    if not check["sha256_bridge"]["available"]:
        raise ValueError(f"Native LLVM build omitted the bundled SHA-256 bridge: {library}")
    if not check["orc_bridge"]["available"]:
        raise ValueError(f"Native LLVM build omitted the bundled ORC bridge: {library}")
    receipt: dict[str, Any] = {
        "schema": 1, "rid": rid, "version": VERSION,
        "source_url": CONFIG["url"], "source_sha256": CONFIG["sha256"],
        "library": filename, "library_sha256": sha256(library),
        "library_bytes": library.stat().st_size, "build_host": platform.platform(),
        "configure": arguments, "probe": check, "runtime_requirements": runtime_requirements(library, rid),
        "bridge": bridge_identity(), "orc_bridge": orc_bridge_identity(),
    }
    (output / RECEIPT).write_text(json.dumps(receipt, indent=2) + "\n", encoding="utf-8")
    shutil.copyfile(source / "llvm/LICENSE.TXT", output / "LLVM-LICENSE.txt")
    write_notices(source, output)
    return output


def stage(publish: Path, rid: str, *, build: bool, jobs: int | None = None) -> None:
    if (publish / RECEIPT).is_file():
        verify(publish, rid, load=rid == host_rid())
        return
    if not build:
        raise ValueError(f"Published {rid} payload is missing its pinned LLVM runtime; build it with packaging/llvm_runtime.py before --skip-build")
    native: Path = build_runtime(rid, jobs if jobs is not None else min(12, os.cpu_count() or 1))
    for name in (FILENAMES[rid], RECEIPT, "LLVM-LICENSE.txt", NOTICES):
        shutil.copyfile(native / name, publish / name)


def main() -> None:
    parser: argparse.ArgumentParser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--rid", choices=FILENAMES)
    parser.add_argument("--jobs", type=int, default=min(12, os.cpu_count() or 1))
    parser.add_argument("--stage", type=Path, help="Copy the verified runtime into a Native AOT publish directory")
    parser.add_argument("--probe", type=Path, help="Probe an existing LLVM runtime without building")
    arguments: argparse.Namespace = parser.parse_args()
    if arguments.probe is not None:
        print(json.dumps(probe(arguments.probe), indent=2))
        return
    rid: str = arguments.rid or host_rid()
    if arguments.jobs < 1:
        parser.error("--jobs must be positive")
    output: Path = build_runtime(rid, arguments.jobs)
    if arguments.stage is not None:
        arguments.stage.mkdir(parents=True, exist_ok=True)
        stage(arguments.stage, rid, build=True, jobs=arguments.jobs)
    print(output)


if __name__ == "__main__":
    main()
