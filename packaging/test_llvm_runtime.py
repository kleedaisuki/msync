"""Dependency ownership tests; real ORC execution is in llvm_runtime.probe."""

from __future__ import annotations

import json
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import llvm_runtime


class RuntimeBuildTests(unittest.TestCase):
    def test_build_uses_native_target_and_only_orc_components(self) -> None:
        for rid, target in (("linux-x64", "X86"), ("linux-arm64", "AArch64"), ("win-x64", "X86")):
            arguments: list[str] = llvm_runtime.cmake_arguments(Path("source"), Path("build"), rid)
            self.assertIn(f"-DLLVM_TARGETS_TO_BUILD={target}", arguments)
            self.assertIn("-DLLVM_ENABLE_ASSERTIONS=OFF", arguments)
            self.assertIn("-DLLVM_ENABLE_LIBXML2=OFF", arguments)
            self.assertIn("-DLLVM_ENABLE_Z3_SOLVER=OFF", arguments)
            self.assertIn("-DLLVM_DYLIB_COMPONENTS=core;irreader;orcjit;native;passes;target;support;object", arguments)
            self.assertTrue(any(argument.startswith("-DCMAKE_PROJECT_LLVM_INCLUDE=") for argument in arguments))
            self.assertTrue(any(argument.startswith("-DMSYNC_LLVM_SHA256_SOURCE=") for argument in arguments))
            self.assertTrue(any(argument.startswith("-DMSYNC_LLVM_ORC_SOURCE=") for argument in arguments))
            self.assertIn("-DLLVM_BUILD_LLVM_C_DYLIB=ON" if rid == "win-x64" else "-DLLVM_BUILD_LLVM_DYLIB=ON", arguments)

    def test_published_dependency_requires_matching_bytes_and_target(self) -> None:
        temporary: Path = llvm_runtime.ROOT / ".temp"
        temporary.mkdir(exist_ok=True)
        with tempfile.TemporaryDirectory(dir=temporary) as name:
            directory: Path = Path(name)
            library: Path = directory / llvm_runtime.FILENAMES["linux-x64"]
            library.write_bytes(b"frozen target dependency")
            receipt: Path = directory / llvm_runtime.RECEIPT
            data: dict[str, object] = {
                "rid": "linux-x64", "version": llvm_runtime.VERSION, "source_sha256": llvm_runtime.CONFIG["sha256"],
                "library_sha256": llvm_runtime.sha256(library),
                "bridge": llvm_runtime.bridge_identity(), "orc_bridge": llvm_runtime.orc_bridge_identity(),
                "probe": {"sha256_bridge": {"available": True}, "orc_bridge": {"available": True}},
            }
            receipt.write_text(json.dumps(data), encoding="utf-8")
            llvm_runtime.verify(directory, "linux-x64", load=False)
            library.write_bytes(b"different dependency")
            with self.assertRaisesRegex(ValueError, "bytes changed"):
                llvm_runtime.verify(directory, "linux-x64", load=False)
            data["rid"] = "linux-arm64"
            receipt.write_text(json.dumps(data), encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "pinned linux-x64"):
                llvm_runtime.verify(directory, "linux-x64", load=False)

    def test_receipt_requires_matching_orc_source_and_probe(self) -> None:
        temporary: Path = llvm_runtime.ROOT / ".temp"
        temporary.mkdir(exist_ok=True)
        with tempfile.TemporaryDirectory(dir=temporary) as name:
            directory: Path = Path(name)
            library: Path = directory / llvm_runtime.FILENAMES["linux-x64"]
            library.write_bytes(b"frozen target dependency")
            data: dict[str, object] = {
                "rid": "linux-x64", "version": llvm_runtime.VERSION, "source_sha256": llvm_runtime.CONFIG["sha256"],
                "library_sha256": llvm_runtime.sha256(library), "bridge": llvm_runtime.bridge_identity(),
                "orc_bridge": {"abi": "LLVMMsyncOrcV1", "source_sha256": "stale source"},
                "probe": {"sha256_bridge": {"available": True}, "orc_bridge": {"available": True}},
            }
            receipt: Path = directory / llvm_runtime.RECEIPT
            receipt.write_text(json.dumps(data), encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "matching bundled ORC bridge"):
                llvm_runtime.verify(directory, "linux-x64", load=False)
            data["orc_bridge"] = llvm_runtime.orc_bridge_identity()
            data["probe"] = {"sha256_bridge": {"available": True}, "orc_bridge": {"available": False}}
            receipt.write_text(json.dumps(data), encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "matching bundled ORC bridge"):
                llvm_runtime.verify(directory, "linux-x64", load=False)

    def test_skip_build_never_silently_captures_host_llvm(self) -> None:
        temporary: Path = llvm_runtime.ROOT / ".temp"
        temporary.mkdir(exist_ok=True)
        with tempfile.TemporaryDirectory(dir=temporary) as name, patch("llvm_runtime.build_runtime") as build:
            with self.assertRaisesRegex(ValueError, "missing its pinned LLVM runtime"):
                llvm_runtime.stage(Path(name), "linux-x64", build=False)
            build.assert_not_called()


if __name__ == "__main__":
    unittest.main()
