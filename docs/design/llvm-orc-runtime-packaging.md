# LLVM ORC runtime ownership and packaging

The HPIR optimizing backend uses LLVM's maintained ORCv2 LLJIT C API.
The .NET 10 Native AOT product owns the HPIR-to-LLVM translation, guest stack,
roots, host service boundaries and diagnostics; LLVM owns instruction selection,
register allocation, object linking and executable-memory publication. This is
not a WebAssembly wrapper or a subprocess compiler. The physical HPIR format
does not acquire an LLVM dependency: a bound image still describes the same
guest instructions, layouts, roots, source sites and runtime imports.

On x64, the existing small machine emitter remains the automatic hot-function
backend. `MSYNC_JIT=llvm` eagerly emits the current image with ORC; absence
of a supported runtime or a compilation/link failure reports `E0402`
at the originating entry rather than silently selecting another backend.
On ARM64, automatic promotion materializes one hot function at a time
through ORC. `MSYNC_JIT=off` keeps the physical interpreter on either
architecture.

[The native-object cache](llvm-orc-object-cache.md) lets a different process
link trusted reusable output without re-emitting LLVM IR. Its invalidation
and ownership are independent of the installed-sidecar selection below.

The ORC entry takes the live physical frame, execution state and a resume
instruction. Guest calls and returns use LLVM `musttail` while the guest
stack remains within its active segment. The emitter does not repeat wire
validation for compile-proven frame and import layouts. Stack/return
boundaries, cancellation and pending or effectful imports yield to the
owning executor with the original HPIR instruction and frame intact.
Recording with `--telemetry-level diagnostics` includes the backend,
promotion reason, source/function lowering, IR blocks and byte counts,
LLVM parsing/optimization/materialization, actual object and text sizes,
then logical guest/host census. Recording-off code has no census updates.

## Runtime payload

`packaging/llvm-runtime.json` pins the official LLVM 22.1.8 source archive,
including its published SHA-256 and length. `packaging/llvm_runtime.py` builds
only the native target plus ORC, core, IR reader, pass, target, support and object components:

| Product target | Native backend | Adjacent library |
| --- | --- | --- |
| Linux x64 | X86 | `libLLVM.so.22.1` |
| Linux ARM64 | AArch64 | `libLLVM.so.22.1` |
| Windows x64 | X86 | `LLVM-C.dll` |

`target`, `support` and `object` are explicitly selected even though they are transitive
link dependencies: the upstream Windows `LLVM-C.dll` export generator scans only
direct component archives. Without this selection, a successfully linked DLL
would omit the target-machine, error-message and object-observation C API exports. The native probe
requires these exports as well as the LLJIT builder/target-machine-builder API.

### Bundled SHA-256 bridge

The current bundled native build variant is `22.1.8-msync-sha256-orc-v1`.
Its output directory is distinct from the earlier immutable SHA-only variant.
`packaging/native/llvm_sha256.cmake` uses CMake's project include and deferred
`target_sources` hooks to add `llvm_sha256.cpp` and `llvm_orc.cpp` to Linux
`LLVM` or Windows `LLVM-C` without patching the pinned upstream tree. Both
extensions live in the same sidecar; no additional native shared library is loaded. The four optional
`LLVMMsyncSHA256V1{Create,Update,Finish,Dispose}` exports own an opaque LLVM
streaming SHA-256 context. Windows uses explicit `dllexport`; this does not rely
on the upstream archive-only export scanner. The bridge's exact source and
CMake hashes are recorded in the receipt, shipped as corresponding source in
`share/doc/msync/native-dependencies/llvm-22.1.8/msync-bridge/`, and checked by
the archive audit. LF checkout attributes keep these hashes identical across
release hosts.

Bundled builds must pass the bridge capability probe: independent SHA/HMAC
vectors cover padding/chunk boundaries, 32 KiB streaming, an 8 MiB input and
the published RFC 4231 HMAC example. The wrapper declines aggregate native
updates above 536,870,911 bytes before consuming input because of LLVM 22's
32-bit final bit-count shift; refusal leaves prior state intact. This is an
additive optional ABI, not a requirement on an independently installed LLVM.
The product keeps its existing platform provider when those exports are absent.
Current Linux cache policy uses the bridge only within a measured 256 KiB
budget; large streams/objects use the platform provider, and Windows keeps
BCrypt. See [object cache ownership](llvm-orc-object-cache.md).

The original unextended `artifacts/native/llvm/22.1.8/<rid>/` artifacts and the
SHA-only `22.1.8-msync-sha256-v1` artifacts remain available for controlled
comparison. New native variants use separate output directories rather than
overwriting these immutable baselines. The measured SHA-only Linux sidecar
is 77,599,432 bytes, with hash
`a07a645195d00d9766686a9cdd4a04bf9b95e736e05c5339d741efa3fcee3210`.

### Bundled ORC bridge

The additive `LLVMMsyncOrcV1` ABI supplies factory, tracked IR insertion,
lookup, telemetry replay and native-owned recipe identity exports. Packaging
requires ABI version 1 and a nonempty recipe returned by the native source; it
does not duplicate the partition policy string in Python. `orc_bridge` in the
receipt records the extension ABI and exact C++ source hash independently of
the SHA-256 bridge. Both source files and the common CMake injection are carried
in `share/doc/msync/native-dependencies/llvm-22.1.8/msync-bridge/` and verified
against their receipt hashes during archive auditing.

On Windows x64, the bridge uses LLVM's reserving section memory manager
with the existing COFF symbol policy. RuntimeDyld's AMD64 `ADDR32NB`
relocations require an ordered code/read-only/read-write allocation.
Without that reservation an authenticated, valid object batch can work
on its cold compile and terminate a later process at a different memory
layout. This changes neither the object representation nor cache trust
boundaries. The release runs the real partitioned Set fixture in separate
cold and cached processes, then checks the original input error and retry.

The native bridge probe uses the same CodeGen1 target builder and compact
function pass pipeline as the application. It compiles and executes an ordinary
one-function module and then a coarse-sized module with six HPIR entries and
4,200 volatile loads that remain live after optimization. Every entry computes
41 → 42 through its actual native address. The latter is a coarse-sized input,
not an assertion that a host restricted to one worker must parallelize. The
receipt retains the actual ABI, recipe, pipeline and successful execution
results. Building or staging a bundled sidecar without matching source identity
or a successful bridge probe fails explicitly rather than capturing host LLVM.

The library is built on its deployment-baseline host. In particular, the local
Debian system's 144 MB `libLLVM.so.22.1` needs glibc 2.38 and optional libxml2,
libz3, libedit and other libraries; copying it into the Ubuntu 22.04 release
would silently break the package's glibc 2.35 contract. Release packaging never
discovers and captures arbitrary host LLVM binaries. The pinned source build
disables those optional dependencies, links the GNU C++ standard library
statically on Linux and the static Visual C++ runtime on Windows, and builds
without assertions. Linux sidecars strip unneeded symbols after linking while
retaining the exported C API. The package carries LLVM's license, its support
algorithms' source-carried third-party notices and the GCC runtime exception.

The package-owned `bin/llvm-runtime.json` records source identity, target,
configure command, exact library hash, bytes, host, dynamic runtime requirements
and actual C API probe result. ELF receipts include the maximum imported glibc
version and the symbols requiring that floor; PE receipts list imported DLLs.
The probe checks the version and all production binding exports, creates LLJIT
with the native codegen-1 target-machine builder, parses and optimizes a typed
function with the compact function pass pipeline, compiles it, looks it up,
executes it and disposes its resources. The separate bundled-bridge probe also
executes both ordinary and coarse-sized HPIR modules with that configuration. The published
product smoke separately compiles source to `.mso`, binds `.mexe`, removes source
and portable input, and forces `MSYNC_JIT=llvm` on the detached numerical loop.
It removes inherited developer library overrides and checks output, recorded
backend identity, exact LLVM version and the selected adjacent library path;
a version print is not accepted as JIT execution. Each smoke uses its own
absolute `MSYNC_JIT_CACHE` directory. The first fresh process must expose actual
IR emission/parsing/optimization/materialization and store a positive native
object. A second fresh process must independently produce the same stdout,
record a cache hit, link/publish positive object and text bytes, and emit none
of those IR compilation phases. The same Python journey runs on native Linux,
Windows and ARM64 CI hosts without shell-specific cache setup.
Failing package smokes retain their workspace and traces under `.temp/`; the
native CI/release artifact uploads collect those diagnostics automatically.

Each packaging probe runs in its own short-lived Python process. Loading the
cache copy and a staged copy of LLVM in one process registers two sets of LLVM
global state and can crash before the product is even launched. The product
loads one selected native library; probe isolation prevents package-copy
validation from introducing this unrelated multi-library condition.

The locally validated Debian/glibc-2.41 build is 77,599,432 bytes after stripping
and imports glibc 2.38 through `__isoc23_strtoll`, `__isoc23_strtol` and
`__isoc23_strtoull`. Its only ELF `NEEDED` entries are `libgcc_s.so.1`, `libm.so.6`,
`libc.so.6` and the ELF loader. This local artifact demonstrates source-build and
adjacent-sidecar execution, not compatibility with Ubuntu 22.04. The release
lane rebuilds on Ubuntu 22.04 and records that artifact's own imported-version
floor. Release CI reads the staged executable and each bundled ELF library,
and rejects any file requiring glibc newer than 2.35. This is intentionally a
release-only gate; local builds may target a newer host. Both the Debian CLI
and its LLVM sidecar require 2.38. The separate Ubuntu 22.04 verification
builds the executable and pinned LLVM source against the native Jammy headers
and libraries, with the frozen application source underlying 817585917d8c.
The three actual ELF files in its extracted archive (CLI, LLVM, SQLite)
all require at most **2.34**. On the glibc 2.35 container the archive passes
the current typed cold/cache-hit smoke both directly and via an executable
runner. The 526-entry package audit identifies 21 standard modules, 63
vendored terminal source files, exact pinned bridge/source/license bytes
and the three ELF floors. Build and extraction receipts:
`artifacts/release-validation/jammy-20261201/root-alignment-evidence.json`.
Native ARM64 acceptance builds on Ubuntu 24.04 ARM64. These baseline
artifacts are deliberately separate cache entries.

The R4 Native AOT image (`00b742da5eb1653eb2d93175a41d27b7e3a6e4f16f1a50a7808f9feed6c504f0`)
passed the complete Linux package smoke with that locally built adjacent sidecar.
The final archive audit checked 500 manifest entries, 21 standard modules and
63 vendored PrettyPrompt source files. Reproducible evidence, the source-free
bound numerical image and backend-attributed JSONL remain under
`artifacts/benchmarks/mature-jit/packaged-r4-smoke/`; `evidence.json` identifies
the exact archive and sidecar hashes. This verifies Linux x64 package execution;
native Windows/ARM64 execution remains owned by their CI host lanes.

R5 (`1aa164c680739d56a575ed6d6ca32e131d332ba325a84bb84109a3d6b7ce25ab`)
also passed the complete source/stdlib/SQLite package journeys and the two-process
native-object cache smoke using that same built sidecar. The first process
stored one 2,024-byte native object in a 2,104-byte cache entry; the second
loaded/published that object and its 449 text bytes without IR compilation.
`artifacts/benchmarks/cache-continuation/packaged-r5-smoke/evidence.json`
identifies the independently copied product, verified archive, runtime receipt
and retained `llvm/jit.jsonl` / `llvm/jit-cached.jsonl`. The timed R5 candidate
directory was not changed during packaging validation.

The integrated image `4a7c38e0418e27cf096afe8948038def6045628ac6f660a33cbd287a3c55fc9b`
passed the true package smoke with the new bridge, including positive native
digest-provider telemetry for both identity and authentication. Independent
cross-provider verification created a cache with the unextended baseline/BCL,
read it with the bridge, then read it again with BCL: the entry hashes and
modification times were unchanged, with cache hits and no IR recompile.
An independently installed system LLVM 22.1.8 also passed BCL compile/cache-hit
execution without any bridge exports. The new archive audits 502 manifest
entries, including the bridge source/provenance.
`artifacts/benchmarks/jit-tier/packaged-crosscuts-smoke/evidence.json`
retains the exact package, provider transcripts and library receipts. These are
Linux x64 execution results, not native Windows/ARM64 verification.

`MSYNC_LLVM_LIBRARY` is a developer-selected explicit library override. Normal
resolution first prefers the library adjacent to the product, and development
hosts may use known LLVM 22 system-library names. The selected C API must report
major version 22. Package creation additionally requires the exact pinned patch
and recorded library bytes. This keeps developer discovery separate from a
reproducible release dependency.

## Build and verification

```sh
python3 packaging/llvm_runtime.py --rid linux-x64 --jobs 12
python3 packaging/build.py --rid linux-x64 --smoke
```

The runtime cache is `artifacts/native/llvm/22.1.8-msync-sha256-v1/<rid>/`. Disposable build files
are `.temp/llvm-runtime/`; downloaded, hash-verified source is `.cache/llvm/`.
The normal package build creates the runtime when absent. A prebuilt product
can be staged explicitly before `--skip-build`:

```sh
python3 packaging/llvm_runtime.py --rid linux-x64 \
  --stage artifacts/publish/linux-x64
python3 packaging/build.py --rid linux-x64 --skip-build --smoke
```

Cross-packaging ARM64 consumes an already native-built ARM64 dependency and its
receipt. It does not substitute an x64 shared library or execute a host probe
against guest code. The existing runner exercises the packaged product; CI also
has a real ARM64 host lane. The public release asset list remains unchanged.

The Linux and Windows CI/release lanes cache the pinned target runtime using
the source manifest, build recipe hash and deployment-baseline runner label.
The [Windows runner image inventory](https://github.com/actions/runner-images/blob/main/images/windows/Windows2025-Readme.md)
provides CMake, Ninja, VSWhere and the native Visual C++ toolchain; its installed
LLVM is not the selected product dependency. The build imports the x64 MSVC
environment explicitly before configuring Ninja. ARM64 acceptance builds and executes
its package on a native ARM64 runner. Every packaged payload's existing manifest
and release checksum machinery cover both the sidecar and its build receipt.
The release archive audit also checks the receipt against the pinned source
identity, exact packaged library hash/size, platform and included LLVM license.
The detached executable smoke checks both cold and cache-hit machine execution
for an arithmetic loop, exit status and success of the packaged CLI spawned as
a child, and typed SSH/WSL Path qualification. Qualification does not contact a
remote host. It checks actual native emitter sites and execution counters, not
merely the selected backend name. The updated driver passes the extracted Linux
x64 package with both direct and runner-mediated execution; Windows and ARM64
remain separate native-runner gates.

## Primary upstream references

- [ORCv2 ownership and execution model](https://llvm.org/docs/ORCv2.html).
- [LLJIT C API](https://llvm.org/doxygen/group__LLVMCExecutionEngineLLJIT.html):
  LLJIT owns transferred modules and compiled code until disposal.
- [LLVM library distribution](https://llvm.org/docs/BuildingADistribution.html):
  `LLVM_BUILD_LLVM_DYLIB` and `LLVM_DYLIB_COMPONENTS` on Unix; the pinned
  `llvm/tools/llvm-shlib/CMakeLists.txt` provides `LLVM_BUILD_LLVM_C_DYLIB` on MSVC.
- [Native AOT interop](https://learn.microsoft.com/dotnet/core/deploying/native-aot/interop):
  native library loading and C ABI calls require no managed JIT.

Cranelift is a mature alternative with native x64/ARM64 support. It would require
a separate Rust/C bridge and introduce another IR/model/packaging surface here;
LLVM's C API and existing inspected LLVM vocabulary are the more direct fit.
ORC also has mature ELF x64/AArch64 and COFF x64 backends. The package does not
claim unsupported Windows ARM64 or macOS target support.

## Relocatable object ownership

`HpirLlvmJit.Compile(..., out byte[][] objects)` can explicitly retain the
pre-link native objects produced by ORC. Capture copies the LLVM-owned buffer
inside the object-transform callback; it never retains an LLVM buffer address or
linked executable pages. The returned arrays are independent managed owners and
are delivered only after all requested entry symbols have resolved successfully.
The ordinary overload does not request capture, and recording-disabled operation
does not inspect ELF/COFF sections. The ORC C wrapper cannot clear an installed
transform with a null callback: after the first explicit capture the callback
remains installed but performs no copying or inspection unless requested.

`LoadObjects(objects, symbols, timeline, token)` copies caller arrays into owned
LLVM memory buffers, transfers those buffers to one resource tracker, and resolves
all requested symbols before returning any entry. Caller arrays can be cleared
or released after the call. A failed add, lookup or cancellation removes the
tracker and preserves the primary E0402 cause; a subsequent load in the same
session can succeed. Entries and linked pages remain owned by the JIT until its
disposal. The load path never parses IR, runs the IR optimizer, or generates
machine code, and does not create the optimizer-only TargetMachine.

Telemetry distinguishes `hpir.llvm.capture_object`, `hpir.llvm.load_objects`,
`hpir.llvm.add_object` and `hpir.llvm.link_objects` from parsing, optimization and
IR materialization. Load spans include actual submitted byte/object counts,
symbol counts, publication outcome and precise failure; section-size inspection
remains conditional on observation. Binding identity exposes exact LLVM version,
triple, data layout, host CPU/features, IR pipeline and native codegen level.
Persistent-key selection, artifact provenance, checksums, storage and cache
miss/recovery policy belong to the caller, not to the native memory owner.

An object is reusable across processes only when its generated references are
process independent: internal relocations refer to object symbols and live
per-image state supplies guest entries, helper pointers and literal/root banks.
Embedding managed/native process addresses with LLVM `inttoptr` would violate
that condition. State-layout and helper-bank ABI must therefore be part of the
caller's code-generation identity, alongside the bound program, selected function
set and observation mode. Library filesystem paths are deployment locations,
not code-generation identities.

The independent-launch Native AOT binding probe in
`artifacts/benchmarks/mature-jit/object-reuse/` captures one object, terminates,
loads the saved bytes in another process with different ASLR addresses, and
executes an internally relocated guest call plus a helper loaded from live
state. It verifies exact native output, clears caller bytes before invocation,
and checks malformed object, missing entry, rollback/recovery and cancellation.
This establishes native-buffer ownership and process-independent linking;
full HPIR cache integration additionally depends on its state/helper ABI.

Capture is an optional cache opportunity, not part of successful guest compilation.
`MaximumCaptureBytes` bounds the cumulative retained object bytes at 8 MiB. An
oversize object stops further copies and clears any earlier captured arrays; a
managed capture/final-array allocation failure similarly declines retention.
The already compiled native entries still publish normally, with an empty
object array and `objects.capture_outcome=declined` plus a concrete reason. This
bound limits retained cache copies, not valid program size or object submission.
An actual 8,389,624-byte emitted object exercises this boundary and still executes
its native entry correctly; the cache copy is declined rather than recompiling
or rejecting that program.

## Bounded cache digest backend

Linux can reuse the SHA256 implementation already present in the loaded LLVM
runtime through the optional `LLVMMsyncSHA256V1Create/Update/Finish/Dispose` C ABI.
An unmodified system LLVM22 remains supported and selects the existing platform
provider; Windows also retains its platform provider. The caller never binds a
C++ mangled name or object layout. The extension adds no dependency on LLVM to
portable HPIR and changes neither canonical identity bytes, SHA256 results, HMAC
construction, authenticated cache record bytes nor fixed-time tag comparison.

This is a cold-provider optimization, not a blanket claim that LLVM software
SHA256 beats OpenSSL compression. A Linux Native AOT process pays roughly5–8ms
on first platform SHA initialization. A complete small identity plus object HMAC
counterfactual takes about0.234ms using already-loaded LLVM versus4.9–6.1ms via
the platform provider. For an8MiB warm HMAC the software LLVM implementation is
slower (about64ms versus35.5ms), so it is not selected for large records.

The native budget is256KiB of actual input. Identity serialization initially
buffers at most that many bytes in a pooled prefix; if it grows beyond the budget,
the prefix is appended once to a platform incremental hash and the remaining
serialization streams directly there. There is no second serialization and no
whole-program buffer. Small identities are hashed by LLVM at completion. Large
HMAC records use the platform provider directly. Cache-key SHA and small HMAC
use LLVM only when identity selected that provider. An unexpected native-provider
decline preserves the platform path rather than rejecting a valid program.

`hpir.llvm.cache.identity`, `.key`, and `.authenticate` record the actual digest
backend, input/budget counts and selection reason; authentication also names
`hmac-sha256`. Same-binary independent CLI launches read the very same cache
entry in platform→native→platform order without changing its bytes or mtime.
Actual `openat` recordings show that the small native path does not load
libssl/libcrypto; the platform control does. This distinguishes removed provider
startup from merely moving it into authentication. LLVM22's upstream SHA length
counter has a smaller bound than SHA256's mathematical message limit; the bounded
selection avoids it, and larger valid identities continue through the platform
stream without a program-size rejection.
