"""Probe the optional bundled SHA-256 bridge against independent providers."""

from __future__ import annotations

import ctypes
import hashlib
import hmac
from collections.abc import Iterable
from typing import Any

ABI: str = "LLVMMsyncSHA256V1"


class Digest:
    def __init__(self, library: ctypes.CDLL) -> None:
        self.create: Any = getattr(library, ABI + "Create")
        self.create.argtypes, self.create.restype = [], ctypes.c_void_p
        self.update: Any = getattr(library, ABI + "Update")
        self.update.argtypes, self.update.restype = [ctypes.c_void_p, ctypes.c_void_p, ctypes.c_size_t], ctypes.c_int
        self.finish: Any = getattr(library, ABI + "Finish")
        self.finish.argtypes, self.finish.restype = [ctypes.c_void_p, ctypes.c_void_p], None
        self.dispose: Any = getattr(library, ABI + "Dispose")
        self.dispose.argtypes, self.dispose.restype = [ctypes.c_void_p], None

    def hash(self, chunks: Iterable[bytes]) -> bytes:
        context: int = self.create()
        if not context:
            raise ValueError("Bundled LLVM SHA-256 probe could not allocate its native context")
        try:
            for chunk in chunks:
                assert self.update(context, chunk, len(chunk)) == 0
            result: Any = (ctypes.c_uint8 * 32)()
            self.finish(context, result)
            return bytes(result)
        finally:
            self.dispose(context)

    def hmac(self, key: bytes, chunks: Iterable[bytes]) -> bytes:
        normalized: bytes = self.hash([key]) if len(key) > 64 else key
        normalized = normalized.ljust(64, b"\x00")
        inner: bytes = bytes(value ^ 0x36 for value in normalized)
        outer: bytes = bytes(value ^ 0x5C for value in normalized)
        return self.hash([outer, self.hash([inner, *chunks])])


def probe(library: ctypes.CDLL) -> dict[str, Any]:
    try:
        native: Digest = Digest(library)
    except AttributeError:
        return {"abi": ABI, "available": False}
    cases: int = 0
    for size in (0, 1, 3, 55, 56, 63, 64, 65, 127, 128, 129, 32767, 32768, 32769, 8 * 1024 * 1024):
        data: bytes = bytes(index % 251 for index in range(size))
        for width in ((64, 32768) if size > 32769 else (1, 7, 64, 32768)):
            assert native.hash(data[offset:offset + width] for offset in range(0, size, width)) == hashlib.sha256(data).digest()
            cases += 1
    for key, data in ((b"\x0b" * 20, b"Hi There"), (b"Jefe", b"what do ya want for nothing?"), (b"\xaa" * 131, b"long key")):
        assert native.hmac(key, [data[:3], data[3:]]) == hmac.digest(key, data, "sha256")
        cases += 1
    assert native.hmac(b"\x0b" * 20, [b"Hi There"]).hex() == "b0344c61d8db38535ca8afceaf0bf12b881dc200c9833da726e9376c2e32cff7"
    context: int = native.create()
    assert context
    try:
        assert native.update(context, b"abc", 3) == 0
        assert native.update(context, b"", 536870912) == 1
        assert native.update(context, None, 0) == 0
        result: Any = (ctypes.c_uint8 * 32)()
        native.finish(context, result)
        assert bytes(result) == hashlib.sha256(b"abc").digest()
    finally:
        native.dispose(context)
    native.dispose(None)
    return {"abi": ABI, "available": True, "cases": cases, "maximum_input_bytes": 536870911, "oversize_rejection_preserves_state": True}
