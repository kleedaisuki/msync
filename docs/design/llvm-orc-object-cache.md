# Reuse of LLVM guest code across processes

The cache stores **unlinked LLVM object files** (ELF or COFF), not mapped
executable pages or serialized process addresses. HPIR artifacts retain their
current wire version and are decoded and validated as before. On a hit, ORC
links the cached object in the new process and publishes the same entry table
only after all expected symbols have resolved. A cache link failure rolls the
entire object batch back before a fresh LLVM compile; it is not an implicit
switch from LLVM to the interpreter.

## Code and identity

The existing machine state still owns frame, roots, literal and global banks.
The LLVM image also supplies an immutable helper table: slot zero is system
binary64 remainder; subsequent slots correspond to stable HPIR import IDs.
Emitters load helper entries from the live state, never from a previous
process's address. The physical allocator and host effect dispatcher still
own pending and effectful calls. Native direct calls within a module use
ordinary object relocation; other guest targets use the live entry table.

The key hashes the existing executable HPIR encoding, the Runtime and Core
build IDs (module version IDs), LLVM version, target triple, layout, CPU and
features, IR pipeline, machine codegen level, census mode and emitted function
range. The writer streams through a bounded buffer and does not repeat wire
validation. Counted and uncounted objects are separate because their code
and counter offsets differ. Missing build identity disables reuse rather
than guessing compatibility. The cache is private derived data; there is no
new public executable-artifact format.

## Local ownership

`MSYNC_JIT=llvm` uses the cache by default. Windows uses the application's
per-user local application-data directory; Linux uses
`${XDG_CACHE_HOME:-$HOME/.cache}/msync/llvm-cache`.
`MSYNC_JIT_CACHE=/path` selects an explicit trusted directory, and
`MSYNC_JIT_CACHE=off` skips storage entirely. This does not change x64
automatic backend selection. Unavailable cache storage does not prevent
normal LLVM execution.

Each user cache has an atomically created 32-byte authentication key. Linux
creates private files and checks the actual key descriptor is a private,
regular file owned by the effective user, without following a final symlink.
Windows relies on its per-user directory ACLs; users selecting a custom path
must preserve that ownership. An HMAC covers the cache identity, object
boundaries and bytes before they can enter ORC. This is separate from HPIR's
unchanged producer/consumer validation: a checksum alone would not prove
the machine object was produced by this cache.

There are 128 direct-mapped slots, each limited to 8 MiB. A slot collision
is a miss, never an identity match. Writers publish by same-directory atomic
replacement and readers hold the opened file while consuming bytes. There
is no global cache lock, directory scan, linked-address persistence, or
compilation retry solely to obtain a cache copy. A capture exceeding the
bound is dropped while the successful execution is retained.

## Observation and verification

`--telemetry-level diagnostics` records key cost and size, cache slot and
hit/miss reason, store or load outcome, actual object bytes, helper binding,
and ORC stages. A hit includes `hpir.llvm.load_objects` and must not include
LLVM IR parsing, IR optimization or native code generation. Recovery from a
wrong or damaged entry recompiles using the same HPIR, source context and
engine, then replaces the entry if storage is available.

The [LLVM ORC design](https://llvm.org/docs/ORCv2.html) separates IR
compilation from linking relocatable objects. The implementation uses
[`LLVMOrcLLJITAddObjectFileWithRT`](https://llvm.org/doxygen/group__LLVMCCoreOrcLLJIT.html)
to transfer object buffers and track publication/rollback. As in
[Wasmtime's native serialization contract](https://docs.wasmtime.dev/api/wasmtime/struct.Module.html#method.deserialize),
arbitrary external native bytes are not an acceptable object-cache input.
