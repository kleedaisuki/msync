"""Executable standard sources retain their data bytes on every platform."""

from __future__ import annotations

import hashlib
import json
import tempfile
import unittest
import zipfile
from pathlib import Path

from audit_payloads import ROOT, audit_native
from llvm_runtime import CONFIG, VERSION, bridge_identity, orc_bridge_identity


class PayloadSourceTests(unittest.TestCase):
    def archive(self, directory: Path, payload: dict[str, bytes]) -> Path:
        library: bytes = b"frozen LLVM native dependency"
        payload = {
            "bin/LLVM-C.dll": library,
            "bin/llvm-runtime.json": json.dumps({
                "rid": "win-x64", "version": VERSION,
                "source_sha256": CONFIG["sha256"],
                "library_sha256": hashlib.sha256(library).hexdigest(),
                "library_bytes": len(library),
                "bridge": bridge_identity(), "orc_bridge": orc_bridge_identity(),
                "probe": {"sha256_bridge": {"available": True}, "orc_bridge": {"available": True}},
            }).encode(),
            f"share/doc/msync/native-dependencies/llvm-{VERSION}/LICENSE.txt": b"Apache-2.0 WITH LLVM-exception",
            f"share/doc/msync/native-dependencies/llvm-{VERSION}/THIRD_PARTY_NOTICES.txt": b"Pinned LLVM support notices",
            **payload,
        }
        for kind in ("source", "cmake"):
            path: Path = ROOT / "packaging" / CONFIG["bridge"][kind]
            payload[f"share/doc/msync/native-dependencies/llvm-{VERSION}/msync-bridge/{path.name}"] = path.read_bytes()
        orc_source: Path = ROOT / "packaging" / CONFIG["orc_bridge"]["source"]
        payload[f"share/doc/msync/native-dependencies/llvm-{VERSION}/msync-bridge/{orc_source.name}"] = orc_source.read_bytes()
        manifest: bytes = "".join(
            f"{hashlib.sha256(data).hexdigest()}  {name}\n"
            for name, data in sorted(payload.items())
        ).encode()
        archive: Path = directory / "payload.zip"
        with zipfile.ZipFile(archive, "w") as output:
            for name, data in {**payload, "manifest.sha256": manifest}.items():
                output.writestr("msync-0.8.0-windows-x86_64/" + name, data)
        return archive

    def test_windows_standard_literal_is_byte_exact(self) -> None:
        temporary: Path = ROOT / ".temp"
        temporary.mkdir(exist_ok=True)
        with tempfile.TemporaryDirectory(dir=temporary) as name:
            directory: Path = Path(name)
            authored: bytes = b'let newline = "\n";\n'
            source: dict[str, bytes] = {"stdlib/text.msync": authored}
            payload: dict[str, bytes] = {
                "bin/msync.exe": b"native image",
                "share/msync/std/text.msync": authored,
            }
            self.assertEqual(
                audit_native(self.archive(directory, payload), source, True)[
                    "stdlib_sources"
                ],
                1,
            )
            payload["share/msync/std/text.msync"] = authored.replace(b"\n", b"\r\n")
            with self.assertRaisesRegex(AssertionError, "authored bytes"):
                audit_native(self.archive(directory, payload), source, True)

    def test_native_dependency_receipt_matches_packaged_bytes(self) -> None:
        temporary: Path = ROOT / ".temp"
        temporary.mkdir(exist_ok=True)
        with tempfile.TemporaryDirectory(dir=temporary) as name:
            payload: dict[str, bytes] = {
                "bin/msync.exe": b"native image",
                "bin/LLVM-C.dll": b"incorrectly replaced library",
            }
            with self.assertRaises(AssertionError):
                audit_native(self.archive(Path(name), payload), {}, True)

    def test_windows_vendored_prose_retains_normal_checkout_semantics(self) -> None:
        temporary: Path = ROOT / ".temp"
        temporary.mkdir(exist_ok=True)
        with tempfile.TemporaryDirectory(dir=temporary) as name:
            source: dict[str, bytes] = {"vendor/PrettyPrompt/README.md": b"upstream\n"}
            payload: dict[str, bytes] = {
                "bin/msync.exe": b"native image",
                "share/doc/msync/native-dependencies/prettyprompt-6.0.5/source/README.md": b"upstream\r\n",
            }
            self.assertEqual(
                audit_native(self.archive(Path(name), payload), source, True)[
                    "crlf_variants"
                ],
                1,
            )


if __name__ == "__main__":
    unittest.main()
