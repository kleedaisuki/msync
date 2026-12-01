"""Exercise the bundled ORC bridge through its owned C ABI and native entries."""

from __future__ import annotations

import ctypes
from collections.abc import Callable
from typing import Any

ABI: str = "LLVMMsyncOrcV1"
EXPORTS: tuple[str, ...] = tuple(ABI + suffix for suffix in ("ABI", "Recipe", "Create", "AddIRModule", "Lookup", "Telemetry"))
PIPELINE: str = "function(sroa,early-cse,simplifycfg,instcombine,gvn,sccp,adce,simplifycfg)"


class Orc:
    def __init__(self, library: ctypes.CDLL) -> None:
        self.library = library

    def api(self, name: str, arguments: list[Any], result: Any) -> Any:
        function: Any = getattr(self.library, name)
        function.argtypes, function.restype = arguments, result
        return function

    def check(self, error: int | None) -> None:
        if not error:
            return
        message: int = self.api("LLVMGetErrorMessage", [ctypes.c_void_p], ctypes.c_void_p)(error)
        try:
            detail: str = ctypes.string_at(message).decode("utf-8", errors="replace")
        finally:
            self.api("LLVMDisposeErrorMessage", [ctypes.c_void_p], None)(message)
        raise ValueError(f"Bundled LLVM ORC bridge probe failed: {detail}")

    def execute(self, jit: ctypes.c_void_p, source: bytes, names: tuple[str, ...]) -> None:
        context: int = self.api("LLVMContextCreate", [], ctypes.c_void_p)()
        shared_context: int = self.api("LLVMOrcCreateNewThreadSafeContextFromLLVMContext", [ctypes.c_void_p], ctypes.c_void_p)(context)
        buffer: int = self.api("LLVMCreateMemoryBufferWithMemoryRangeCopy", [ctypes.c_char_p, ctypes.c_size_t, ctypes.c_char_p], ctypes.c_void_p)(source, len(source), b"msync-orc-bridge-probe")
        module: ctypes.c_void_p = ctypes.c_void_p()
        message: ctypes.c_void_p = ctypes.c_void_p()
        tracker: int = 0
        try:
            status: int = self.api("LLVMParseIRInContext2", [ctypes.c_void_p] * 2 + [ctypes.POINTER(ctypes.c_void_p)] * 2, ctypes.c_int)(context, buffer, ctypes.byref(module), ctypes.byref(message))
            if status:
                detail: str = ctypes.string_at(message).decode("utf-8", errors="replace") if message else "no parser detail"
                raise ValueError(f"Bundled LLVM ORC probe IR did not parse: {detail}")
            for setter, getter in (("LLVMSetTarget", "LLVMOrcLLJITGetTripleString"), ("LLVMSetDataLayout", "LLVMOrcLLJITGetDataLayoutStr")):
                value: int = self.api(getter, [ctypes.c_void_p], ctypes.c_void_p)(jit)
                self.api(setter, [ctypes.c_void_p] * 2, None)(module, value)
            options: int = self.api("LLVMCreatePassBuilderOptions", [], ctypes.c_void_p)()
            try:
                self.api("LLVMPassBuilderOptionsSetVerifyEach", [ctypes.c_void_p, ctypes.c_int], None)(options, 0)
                self.check(self.api("LLVMRunPasses", [ctypes.c_void_p, ctypes.c_char_p] + [ctypes.c_void_p] * 2, ctypes.c_void_p)(module, PIPELINE.encode(), None, options))
            finally:
                self.api("LLVMDisposePassBuilderOptions", [ctypes.c_void_p], None)(options)
            shared: int = self.api("LLVMOrcCreateNewThreadSafeModule", [ctypes.c_void_p] * 2, ctypes.c_void_p)(module, shared_context)
            module = ctypes.c_void_p()
            dylib: int = self.api("LLVMOrcLLJITGetMainJITDylib", [ctypes.c_void_p], ctypes.c_void_p)(jit)
            tracker = self.api("LLVMOrcJITDylibCreateResourceTracker", [ctypes.c_void_p], ctypes.c_void_p)(dylib)
            self.check(self.api(ABI + "AddIRModule", [ctypes.c_void_p] * 3 + [ctypes.c_int], ctypes.c_void_p)(jit, tracker, shared, 0))
            for name in names:
                address: ctypes.c_uint64 = ctypes.c_uint64()
                self.check(self.api(ABI + "Lookup", [ctypes.c_void_p, ctypes.POINTER(ctypes.c_uint64), ctypes.c_char_p], ctypes.c_void_p)(jit, ctypes.byref(address), name.encode()))
                if not address.value:
                    raise ValueError(f"Bundled LLVM ORC bridge returned a null native entry for {name}")
                calculate: Any = ctypes.CFUNCTYPE(ctypes.c_uint64, ctypes.c_uint64)(address.value)
                if calculate(41) != 42:
                    raise ValueError(f"Bundled LLVM ORC bridge generated an incorrect result for {name}")
        finally:
            if tracker:
                self.api("LLVMOrcReleaseResourceTracker", [ctypes.c_void_p], None)(tracker)
            if module:
                self.api("LLVMDisposeModule", [ctypes.c_void_p], None)(module)
            if message:
                self.api("LLVMDisposeMessage", [ctypes.c_void_p], None)(message)
            self.api("LLVMDisposeMemoryBuffer", [ctypes.c_void_p], None)(buffer)
            self.api("LLVMOrcDisposeThreadSafeContext", [ctypes.c_void_p], None)(shared_context)


def probe(library: ctypes.CDLL, make_builder: Callable[[], int]) -> dict[str, Any]:
    try:
        for name in EXPORTS:
            getattr(library, name)
    except AttributeError:
        return {"abi": ABI, "available": False}
    api: Orc = Orc(library)
    actual_abi: int = api.api(ABI + "ABI", [], ctypes.c_uint32)()
    recipe: bytes | None = api.api(ABI + "Recipe", [], ctypes.c_char_p)()
    if actual_abi != 1 or not recipe:
        raise ValueError(f"Bundled LLVM ORC bridge identity is invalid: ABI {actual_abi}, recipe {recipe!r}")
    jit: ctypes.c_void_p = ctypes.c_void_p()
    api.check(api.api(ABI + "Create", [ctypes.POINTER(ctypes.c_void_p), ctypes.c_void_p], ctypes.c_void_p)(ctypes.byref(jit), make_builder()))
    try:
        api.execute(jit, b"define i64 @hpir_function_0(i64 %n) { %r = add i64 %n, 1 ret i64 %r }", ("hpir_function_0",))
        cell: ctypes.c_int64 = ctypes.c_int64()
        loads: str = "\n".join(f"%v{i} = load volatile i64, ptr %p" for i in range(700))
        names: tuple[str, ...] = tuple(f"hpir_function_{index}" for index in range(100, 106))
        source: bytes = "\n".join(
            f"define i64 @{name}(i64 %n) {{\n%p = inttoptr i64 {ctypes.addressof(cell)} to ptr\n{loads}\n%r = add i64 %n, 1\nret i64 %r\n}}"
            for name in names
        ).encode()
        api.execute(jit, source, names)
    finally:
        api.check(api.api("LLVMOrcDisposeLLJIT", [ctypes.c_void_p], ctypes.c_void_p)(jit))
    return {"abi": ABI, "abi_version": actual_abi, "recipe": recipe.decode(), "available": True,
            "ordinary_module_execute": "passed", "coarse_module_execute": "passed", "coarse_functions": len(names),
            "coarse_volatile_loads": 4200, "ir_pipeline": PIPELINE, "codegen_optimization": 1}
