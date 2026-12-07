# Native AOT startup layout: linker-only counterfactuals

2026-12-01 · Linux x64, glibc 2.41, Native AOT runtime 10.0.14.
This is a bounded follow-up to the
[measured startup/data-layout result](head-optimization.md#attribution-and-resulting-changes),
not an implementation change or a new headline benchmark of the current JIT.
No product source, ABI, release floor, or hardening setting was changed.

## Question and setup

The previous `IlcDehydrate=false` control removed the managed startup data
reconstruction, but introduced 414,945 ELF relative relocations and made
whole-process startup worse. The retained object file permits cheap relinking
without another ILCompiler invocation. The frozen source is `5494aa8b`; all
three variants execute exactly that source. This control does not measure the
in-progress ORC implementation or attribute a current JIT speedup to link flags.

The two new links use the same 155 MB precompiled `msync.o`, .NET native archive
set, symbol export policy and `clang`/bfd linker as the no-dehydration control:

1. PIE with ordinary RELA, reproducing the existing no-dehydration control.
2. PIE with `-Wl,-z,pack-relative-relocs` (DT_RELR).
3. Fixed-base ET_EXEC with `-Wl,-no-pie` (the SDK's
   `PositionIndependentExecutable=false` behavior).

The PIE/RELR link remains position independent, shrinking relative relocation
metadata from about 9.96 MB to 111,920 bytes, but retains all relocation writes.
The fixed-base link resolves the local absolute addresses ahead of time; it
has no image-relative fixup table. These are different operating-system
contracts, not removal of redundant language checks or proofs.

## Independent controls and measurements

All executables return exactly `msync 0.9.6\n` for `--version`, and the tiny
source route executes the unchanged `$std::io::println("hello 𐐀");` program
with exact Unicode stdout, zero exit and no stderr. Setup/link/verification
are outside timing. Two separate three-arm cohorts each use 36 randomly
ordered, balanced triples after three warmups per image, pinned to CPU 12.
Wall includes process launch through reap; CPU is child user+system. The
filesystem is warm and the host shared; do not infer cold-cache behavior.
Change is the median per-triple ratio against the dehydrated image.

| Cohort / image | Version wall p50 | Version child CPU p50 | Paired version wall / CPU |
| --- | ---: | ---: | ---: |
| RELR cohort: dehydrated PIE | 32.57 ms | 19.36 ms | control |
| RELR cohort: no-dehydration RELA PIE | 34.95 ms | 21.29 ms | +17.85% / +7.31% |
| RELR cohort: no-dehydration RELR PIE | 29.25 ms | 19.75 ms | +7.42% / −1.72% |
| Fixed-base cohort: dehydrated PIE | 37.44 ms | 14.58 ms | control |
| Fixed-base cohort: no-dehydration RELA PIE | 36.72 ms | 16.61 ms | +6.14% / +11.28% |
| Fixed-base cohort: no-dehydration ET_EXEC | 14.84 ms | 5.91 ms | −61.59% / −60.33% |

RELR did not establish a reliable user-visible improvement: its tiny-source
paired wall/CPU changes were +6.80%/+10.18%. Fixed-base ET_EXEC did improve
that real source invocation: wall p50 62.40 → 38.12 ms (paired −43.69%),
child CPU 23.01 → 13.03 ms (paired −43.99%).

| Same code / data representation | Executable bytes | gzip6 bytes |
| --- | ---: | ---: |
| Dehydrated PIE | 23,670,368 | 10,517,391 |
| No-dehydration RELA PIE | 36,849,080 | 12,310,869 |
| No-dehydration RELR PIE | 27,002,368 | 10,735,163 |
| No-dehydration fixed ET_EXEC | 26,887,608 | 10,690,187 |

The fixed-base cohort's ordinary no-dehydration control is the previously
published experimental file (36,849,176 bytes); the RELA relink differs only
in link/debug metadata. The retained image paths and full hashes disambiguate
these files. In `result-fixed.json`, historical measurement labels
`nohydrate_rela` and `nohydrate_relr` mean **fixed ET_EXEC** and **original
RELA PIE** respectively; use their explicit image paths, not those labels,
when interpreting the second cohort.

## Decision and remaining boundary

- **Do not change the release flags based on the fixed-base win.** ET_EXEC
  removes main-executable image address randomization. Shared libraries,
  stack and heap retain their independent OS randomization, but this is
  still a material process behavior change. It is not the same performance
  contract as the shipped PIE image.
- **DT_RELR cannot be added silently to the existing compatibility floor.**
  [glibc 2.36](https://sourceware.org/pipermail/glibc-cvs/2022q3/079946.html)
  introduced this loader format, and GNU ld adds the explicit
  [GLIBC_ABI_DT_RELR version dependency](https://sourceware.org/binutils/docs-2.42/ld.html)
  when packing it. The resulting probe's `readelf -V` confirms this new
  requirement. Ubuntu 22.04/glibc 2.35 does not satisfy it.
- Under the existing **PIE + glibc 2.35** contract, the retained Native AOT
  object contains hundreds of thousands of absolute data pointers. Their
  process load bias must be applied at startup somewhere. Ordinary linker
  flags cannot turn those already-compiled field loads into relative-pointer
  accesses: `-Bsymbolic`, changing eager symbol resolution, or dropping RELRO
  does not remove local relative relocations. Omitting both rehydration and
  relocation would leave wrong pointers. A true improvement preserving the
  contract requires changing emitted static-data representation, reducing
  reachable/preinitialized data, or amortizing process initialization, rather
  than relabeling the same fixups as eliminated work.

Raw commands, image identities, all triples, ELF headers, version requirements
and logs are in `artifacts/benchmarks/mature-jit/startup-layout/`. The retained
Python scripts are fully typed development probes; no product depends on them.

## Current mature-JIT image: apparent startup regression recheck

The all-group wall-only window initially reported +30% startup and +150.6%
`check-small`. A separate exact-image repeat used the preceding optimized
Native AOT `3abf3d05a88b…` and the new mature-JIT candidate
`b4d14737f9db…`, not any of the linker counterfactuals above. It alternated
21 pairs after three warmups on CPU 12 and checked exact version/check
stdout, zero exit and empty stderr. Both arms read the identical frozen
`small.msync` fixture, with explicit disabled configuration/telemetry and
Auto guest policy. The unrelated LLVM source build remained active on the
shared host, so per-child CPU is retained separately from elapsed time.

| Exact user command | Baseline / candidate wall p50 | Median paired wall change | Baseline / candidate CPU p50 | Median paired CPU change |
| --- | ---: | ---: | ---: | ---: |
| `--version` | 14.783 / 15.577 ms | +2.95% | 13.869 / 14.708 ms | +3.77% |
| `check small.msync` | 17.858 / 18.259 ms | +3.36% | 17.022 / 17.448 ms | +1.93% |

The large first-window increases do not reproduce. Neither do these
noisy pairs establish a low-single-digit product regression: individual
paired CPU ratios span −43% to +178%. A recording-off instruction control
makes the work difference explicit: startup 37,115,452 → 37,151,056
simulated instructions (+0.096%), check 37,686,556 → 37,714,291 (+0.074%).
`RehydrateData` itself changes 27,647,374 → 27,673,187 instructions (+0.093%).
A separate `openat` trace of candidate `check` has no LLVM library access,
so the opt-in guest backend is not eagerly loading LLVM for these commands.
No product code was changed to hide this timing discrepancy.

Receipts, all wall/user/system/CPU samples, exact fixture/binary SHA256,
Callgrind profiles and the library-open trace are retained under
`artifacts/benchmarks/mature-jit/startup-repeat/`.

## Static-initializer counterfactual on the unified image

The latest Set object check still performs 27.74M self instruction reads
in `RehydrateData`. This is not an argument for moving all static
initialization back to runtime. The [pinned ILCompiler implementation](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/tools/aot/ILCompiler/Program.cs)
allows static constructor preinitialization to be disabled independently of
ELF dehydration. Recompiling the exact unified managed references with
`--nopreinitstatics` preserves PIE, the native metadata wrapper, dehydration,
runtime libraries and stack-trace support. The resulting probe is
`af81f3fd1efe…`; the original is `817585917d8c…`.

The hydrated section shrinks only 1.4% (7,162,736 → 7,061,000 bytes).
In a recording-off real Set object check, `RehydrateData` self reads fall
0.78% (27,738,038 → 27,521,234) while the whole process rises 2.25%
(40,197,736 → 41,101,672). In 31 alternating checked fresh-process pairs
on CPU 8, Set CPU/wall shifts +5.15%/+4.31%; B+ shifts +0.32%/−2.58%.
Every check sees the same object path and exact successful stdout.
The option does not address the bulk of startup reconstruction and is not
retained in product configuration. Both image hashes, the single ILC
counterfactual, retained samples and the native profile are in
`artifacts/benchmarks/latency-continuation/no-preinit/`.

## Predecode the .NET startup stream at build time

The compact-ORC Native AOT reference is `7d635955e2ba…`, not the original
2026-11 build. It still spends 27,844,335 of 40,307,548 instruction reads in
`RehydrateData` during a real Set-object check. A census of the actual .NET
[reader](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/Common/src/Internal/Runtime/CompilerHelpers/StartupCodeHelpers.cs)
and
[producer encoding](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/tools/Common/Internal/Runtime/DehydratedData.cs)
finds 889,410 commands, of which 221,282 have variable-length operands.
The 7,193,440-byte private image contains 414,644 aligned absolute pointer
sites. Only those sites need the process's load address; copies, zero ranges
and relative-pointer calculations do not.

The private experiments separate three representations. They all keep PIE;
the reported short CLI timings use 48 balanced randomized blocks, an
identical-executable A/A lane, and byte-exact results including a real E0203
on invalid source. Instruction reads are a mechanism control, not timing.

| Counterfactual | Observation |
| --- | --- |
| The same stream with a smaller native reader | The corrected reader reproduces all 7,193,440 produced bytes after normalizing ASLR and lowers Set-check instruction reads to 37.50M, but four real commands show mixed CPU ratios (−2.6% to +3.3%). An earlier reader used an invalid short-tail copy and is kept as a failed control, not evidence. |
| Predecode to a private read-only snapshot and copy to the existing anonymous destination | The independent byte census and GDB dump reproduce the same normalized full image at distinct ASLR placements. Set check uses 15.52M instruction reads. Real Set/B+ object checks, small Unicode source, and failed source use 11.9–16.1% less paired CPU, with an identical-executable A/A shift of −0.8% to −3.2%. |
| Let ELF map the predecoded bytes into the destination itself | A forced file-backed `.hydrated` is compatible in the private Debian relink, but is near original timing despite doing less guest-process work. The same relink before predecoding becomes 25–33% slower than the original. It turns zeroed anonymous startup pages into file-backed pages that need private copies when relocated; the older Jammy linker also rejects the tested GNU output-section type syntax. Not used. |
| Embed the snapshot read-only and copy to the unchanged anonymous region | No extra runtime file, loader tags, linker script, relocations or fixed base. Against the identical-layout unpacked link the four commands use 13.0–17.1% less paired CPU. In a separate same-source lane the prior stock ELF also appears in each block. This snapshot adds 7.31 MB to the prototype ELF (2.32 MB at gzip6) and about 3.5 MiB of measured file-backed RSS after a real source waits for input; anonymous memory is unchanged. The actual Jammy glibc2.35 relink passes Unicode source and cold/warm LLVM Process output. |

### Build and runtime ownership

The Linux publication reserves one versioned read-only ELF section. A typed
MSBuild producer derives the reservation from ILC's real `.hydrated` extent,
then uses the final stripped image's `__modules`, ReadyToRun row and ELF
RELA addends to resolve the actual linked source. BFD and LLD emit different
file bytes for a relative relocation; the producer follows the actual
relocation rather than depending on BFD's optional in-place addend. It
canonicalizes image bytes and bitmap before atomically replacing the
executable. Unrecognized or inconsistent producer data fails publication
with the concrete owning file and cause (MSYNCSTARTUP001 or 002). A fresh
stamp follows successful packing, so an ordinary incremental publish does
not decode the stream again.

The normal Native AOT loader, command parser, debug sections, PIE, LLVM and
guest artifact format remain unchanged. The existing `RhpGetModuleSection`
call is wrapped only at native link time; for the real hydration row it copies
the predecoded image to the same anonymous region and adds each marked
slot's address to its link-relative value. Missing packed data reports
MSYNCSTARTUP003 before command execution rather than interpreting a second
representation. No operation script, temporary file, external codec, private
syscall, or injected machine-code patch is used by the product. The GNU
[link build ID](https://sourceware.org/binutils/docs/ld/Options.html) identifies
the original link and still locates its matching debug symbols; SHA-256 of
the published bytes is recorded independently. CLI opt-in telemetry emits
separate actual copy and rebase durations and their byte, pointer and
predecoded-command counts. Wall time is from a recording-disabled run.

The former tests injected local codec code solely to isolate mechanism.
The normal publication does not patch executable text. The producer's
checked BFD/LLD receipts and independent full image byte oracle are under
`artifacts/benchmarks/latency-continuation/aot-hydration/task/`; the runtime,
package, and six-group current runs are under
`artifacts/benchmarks/latency-continuation/unified-cohort-predecoded-startup/`.

### Integrated Linux x64 and cross-architecture receipts

The standard Native AOT publish, not the hand-relinked probe, emits CLI
`d6a308e7ba9b…`. It lowers **889,433** startup commands into
**7,193,920 bytes** and **414,652** absolute-pointer sites. The same Set-object
check has 15,834,137 instruction reads, versus 40,307,548 before (−60.7%).
This is not a wall-time ratio.

Separate randomized fresh-process controls use the exact compact baseline
`7d635955e2ba…`, two identical-baseline repeats, and the packed CLI. Across
48 complete blocks per case, child CPU is **−11.81% Set object,
−6.79% B+ object, −8.26% Unicode source, −8.96% failed source**. Matched
wall is −9.93%, −6.60%, −8.07%, and −7.93%. Each invocation verifies
exit, complete stdout, and complete stderr. All real E0203 diagnostics
retain their original source, excerpt and hint. The maintained producer
journey also rejects a damaged packed file without mutation, emits the
specific pre-managed failure for a missing pack stamp, and confirms that
both actual startup phases reach the trace for success and failure.

The 80-cell checked suite against the older `3abf3d05a88b…` reference finds
62 over 5% faster, 14 within 5%, and four initially over 5% slower; this
is a per-cell count, not a pooled speedup. Application is 33/36 over 5%
faster, CLI 7/7. Independent 61-pair LSP full-token requests give +0.55%
versus +0.01% A/A, not the initial +12.27%. Colored first-prompt latency
is −5.11% paired against +0.85% A/A (48 blocks); 512 same-age
submissions per shape are 5.6–13.8% faster in fixed state and 8.0–17.0%
faster in growing state across equal 128-submission windows. These
discriminate the three unpaired slow session cells. Some ordinary
application, I/O and editor cells still have no established gain.

The actual Ubuntu 22.04 artifact is CLI `b24e6263da93…`, package
`752579c08d07…`. It verifies 526 installed files and glibc2.34 floors on
the CLI, LLVM, and SQLite. Installed typed source, source-free artifacts,
SQLite, standard-library bytes and cold/warm LLVM Process journeys pass;
positive startup copy/rebase events exactly match the build stamp. The
archive grows 2,315,017 bytes (43,908,639 to 46,223,656) from the previous
validated package. Linux AArch64 `e17f316b2235…` also builds and runs
under QEMU with its independently derived layout (7,188,120 bytes,
414,348 pointer sites), with exact Unicode bound output and a
source-specific E0203. This is cross-architecture function evidence, not
native ARM performance or a Jammy ARM package claim.

Exact paths:
`artifacts/benchmarks/latency-continuation/unified-cohort-predecoded-startup/`;
`artifacts/release-validation/jammy-predecoded-startup/audit.json`;
`dist/jammy-predecoded-startup-validated/`.

The production incremental-publish check also found an old metadata-entry
target issue: MSBuild performs property output inference on a skipped
target, but the assembly-identity task does not run. Guarding version
parsing on the actual task output avoids parsing an empty string on
incremental builds; an executed target still requires the Core identity.
The repaired clean link produces the *same* `d6a308e7ba9b…` executable
and the subsequent no-change publish keeps both the bytes and the pack
stamp without running the pack task. The negative and positive logs are
saved beside `post-fix-identities.sha256`.

A private operating-system control drops the embedded source image's full
pages after copying (`MADV_DONTNEED`). For a real process parked awaiting
input it changes RSS 30,772 → 23,548 KiB and proportional resident memory
28,757 → 21,517 KiB, with virtually unchanged anonymous memory. However,
unconditional advice raises Set-check paired CPU/wall by 4.40%/5.03%
(A/A CPU −0.59%) in 48 randomized blocks. It is not enabled on the
shipped short path. These receipts are `discard-memory.json` and
`discard-timings.json` in the private hydration-probe evidence directory.

### Retire the startup image at long-session ownership

The unconditional Linux advice experiment above remains rejected. The actual
resident-session change calls `MADV_DONTNEED` once when a REPL or language
server enters its service loop; a one-shot command performs no advisory
syscall for this region. It advises only whole host pages strictly inside the
read-only source image, never the active rebased image, bitmap or neighboring
ELF bytes. Linux
[madvise semantics](https://www.kernel.org/pub/linux/docs/man-pages/book/man-pages-6.17.pdf#page=436)
allow those clean file pages to be faulted in again; this is a reduction in
process-local residency, not a claim about machine-wide file cache.

On Linux x64 CLI `ceea8c86d2cc…` versus `d6a308e7ba9b…`, 24 randomized
A/A plus A/B blocks inspect only the exact mapped image's present pages
after a real colored PTY prompt or initialized stdio JSON-RPC server. The
range is **7,192,576 bytes** resident in both baseline lanes and **zero** in
the candidate. REPL RSS is 43,838 → 36,836 KiB; LSP 22,420 → 15,430 KiB.
Anonymous RSS is unchanged in both. The paired readiness shifts are
REPL −1.47% (A/A −2.38%) and LSP −6.67% (A/A −2.11%); this supports
memory retirement without observed startup regression, not an LSP speedup
claim. Exact evaluation and hover are verified before closing either
process. Recorded LSP emits the operation, outcome, two byte counts and
duration. A forced EIO leaves the actual REPL diagnostic and same-session
recovery unchanged and appears with POSIX error 5 in the owning advisory
event. An uninstrumented ordinary source run has no advice for the region;
48 equally frequent AB/BA repeats do not establish the +5% Unicode wall
movement from the first shared-host screen. See
`artifacts/benchmarks/latency-continuation/unified-cohort-resident-startup/`.

The build producer also avoids copying and comparing a second whole ELF.
It updates only the fixed startup section of the atomic temporary
executable, retaining the existing copy used to preserve executable mode.
On 12 balanced same-input pairs reconstructing the exact stripped
`d6a308e7ba9b…` executable, MSBuild's `StartupPackTask` p50 is
899.5 → 687.5 ms (paired −23.21%); complete MSBuild child CPU is −6.28%.
Every output byte and manually set executable mode 0751 match. Idempotent
validation compares only the fields that the producer owns; a no-change
publish still skips the task through the existing stamp. Raw samples are
in `pack-delta.json` in the same directory.
### Fuse the x64 copy and address rebase

The existing pack bitmap already says which 64-bit slots need their own
address added. With AVX2, the startup consumer loads four source slots,
expands their four bitmap bits to lane masks, adds the destination addresses
to the selected lanes, and writes the destination once. There is no second
read/write pass over the already copied image. Full groups are bounded by
the image size; the final partial bitmap word keeps the ordinary exact
copy/rebase. The packer and ELF bitmap format do not change.

The optimized function alone has an AVX2 target attribute. Dispatch uses the
[compiler's x86 feature probe](https://gcc.gnu.org/onlinedocs/gcc/x86-Built-in-Functions.html)
before entering that function; scalar x64 and the other Linux architecture
keep their existing copy/rebase. The same final x64 ELF passes an actual
QEMU Nehalem (no AVX2) validation with the two scalar observations. The
[intrinsic lane operations](https://www.intel.com/content/www/us/en/docs/intrinsics-guide/index.html)
are unsigned modulo-width address addition, exactly matching the scalar
relocation bits.

A manually matched relink of the same c308 Native AOT object compared scalar,
same scalar (A/A), in-place SIMD, and fused SIMD. In-place SIMD still walks
the destination after memcpy and is not retained. The fused arm measures
−5.56% wall/−8.40% CPU on actual tiny artifact check and −10.23% LSP
initialize wall in that exploratory cohort. The production overlay uses
`6e372e251438…`; the same CFG-only control is `718bcf09f170…`:

| 48 balanced three-arm blocks | Same image A/A | Production fused |
|---|---:|---:|
| Materialization interval (sum of scalar intervals vs actual fused interval) | −2.39% | **−11.84%** |
| Tiny artifact check, CPU | +0.07% | **−3.58%** |
| Tiny artifact check, wall | −1.38% | −3.62% |
| Framed LSP initialize, wall | −7.25% | −8.43% |

The LSP end-to-end repeat has a large same-image shift; do not claim its
entire −8.43% as a reproducible LSP latency gain. Phase timing is an actual
pre-managed interval, not a reconstruction from inclusive C# startup spans.
The maintained startup journey verifies idempotent native packing, a
corrupted reservation without mutating it, the missing-pack diagnostic,
exact Unicode output, and exact original E0203 excerpt and range. The
REPL/LSP residency journey still retires all full read-only source pages,
retains the live rebased image, and observes advisory EIO without replacing
or losing the guest diagnostic/recovery.

The fused path emits one `startup.native.materialize` event (image bytes,
offline commands, bitmap words, pointer sites, lane width, elapsed time).
The scalar variant still emits separate `startup.native.copy` and
`startup.native.rebase` events. Both have the stable ELF layout identity and
record actual work; fused does not fabricate phase timestamps.
Receipts and reproducible typed drivers:
`artifacts/benchmarks/startup-vector-20261201/`.

The same managed native object was separately linked using Ubuntu 22.04's
actual toolchain, with both C objects rebuilt there and the production pack
task completing the ELF. Result `4def0cafba71…` runs on glibc 2.35 and
requires at most GLIBC_2.34. With the established release LLVM sidecar it
passes actual overlapping B+ code generation (two allotted CPUs), link-only
warm cache, exact E0300 and valid retry. This is a local Jammy relink gate,
not a new release archive.

### .NET 11 producer upgrade (2026-12-04)

The pinned .NET 11 ILCompiler's [ReadyToRun writer](https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/ReadyToRunHeaderNode.cs)
emits a 16-byte ELF64 row containing the section ID, symbol size and start
pointer. Its [dehydration writer](https://github.com/dotnet/runtime/blob/v11.0.0/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/DehydratedDataNode.cs)
puts the command-stream length immediately after the destination displacement.
The relocation lookup table starts at that length, within the sized symbol.
The build task checks both bounds before packing. It records stream bytes and
lookup entries in the build receipt, and keeps the existing MSSTART1 ELF
reservation, pre-managed materialization code and startup telemetry.

The staged 0.9.8 x64 executable `8766f444645b…` contains 6,814,240 hydrated
bytes, 392,030 absolute pointer sites, 818,925 commands, 3,531,171 bytes through
the end of the command stream, and 18,821 lookup entries. The
[startup journey](../../tests/Msync.EndToEnd/startup_pack_journey.py) checks
idempotent repacking, the executable paths and exact causes of
`MSYNCSTARTUP002` for malformed stream length and relocation index, a missing
marker's `MSYNCSTARTUP003`, and byte-exact Unicode success and E0203 failure
with matching telemetry counts and outcomes.

The latency control is the exact 0.9.7 source `38c93d59`, rebuilt with SDK
10.0.403/runtime 10.0.14 (`a988be86627c…`), versus 0.9.8 built with SDK
11.0.100/runtime 11.0.0 (`d82f568a68bc…`). Each is a locked Release Native
AOT publish with Clang 22.1.8 and BFD 2.44 on the same Debian 13 host. Each
sample starts a fresh process pinned to CPU 15. The driver balances all six
orders of the control, identical control (A/A), and candidate within each
cohort. It verifies the complete exit code, stdout and stderr. The source
prints `runtime upgrade 𐐀`; the two artifact fixtures are the 0.9.7
relocatable and bound images of that same source.

| Route | Blocks | A/A CPU / wall | 0.9.8 CPU / wall |
| --- | ---: | ---: | ---: |
| Short source check | 54 | +0.95% / +0.99% | +4.42% / +4.66% |
| Relocatable check | 54 | +0.20% / +0.39% | −0.92% / −1.97% |
| Bound check | 54 | +1.45% / +2.20% | −1.72% / −2.79% |

These are median paired differences with telemetry off. In a separate
30-block source-check cohort, the actual fused materialization event is
−6.91% versus A/A −8.65%, so phase timing is within this control's spread.
Deterministic materialization work drops 5.50% in image bytes, 5.56% in
absolute pointer sites and 8.07% in producer commands. The measured
short-source slowdown belongs to the whole command across the SDK upgrade;
the packed startup phase has a separate observation and unchanged runtime
code. Receipts, raw samples and the typed driver are in
`artifacts/benchmarks/dotnet11-startup-20261204/`.

### .NET 11 fresh-process floor and startup counterfactuals (2026-12-07)

On Linux x64 (kernel 6.12.113, AVX2, transparent huge pages enabled),
the exact 0.9.9 release `88bf4cca…` was evaluated on CPU 4. Parent elapsed
time covers fork/exec, verified complete stdout/stderr and reap. The host was
shared and concurrent builds were active; actual results and A/A controls
are reported separately. Use these numbers to locate costs, not as service
level objectives.

Forty shuffled blocks (seed 67, warm page cache, one warm-up block) gave
median wall times of 1.84 ms for `/usr/bin/true`, 2.68 ms for msync's
native pipe-version route, 25.00 ms for a bound Unicode greeting and
35.35 ms for the same source. The controls differ deliberately in work
performed: the OS launch comparator is not a theoretical minimum. A 20×
version goal in this harness is 0.134 ms, well below the trivial new
process comparator. This is separate from application throughput.

As a literal bound, another journey prints `ready`, then consumes an
external line and prints its exact contents. The producer waits at least
250 ms *after reading* `ready` before supplying that line. Twelve release
invocations (one warm-up) had median total wall 304.17 ms; the externally
imposed interval was 250.12 ms. Even eliminating all application work,
the same protocol cannot exceed 304.17/250 = **1.22×** relative to
that median. This is a demonstration of an actual external boundary, not a
workload weight or a reason to compare paced input to CPU-only benchmarks.

Two otherwise plausible pre-managed optimizations were investigated:

* **Batch page population.** A read-only test shim located full pages
  inside the writable 6,814,248-byte `.hydrated` image and applied Linux
  [MADV_POPULATE_WRITE or THP hints](https://man7.org/linux/man-pages/man2/madvise.2.html)
  before Native AOT startup. Paired bound greeting CPU/wall changes were
  −5.43%/−0.22% for population, +67.44%/+81.91% for `MADV_HUGEPAGE`,
  −2.47%/+5.02% for `MADV_NOHUGEPAGE`, versus +4.16%/−0.17% identical
  shim A/A. Page population moved work rather than reducing end-user
  latency. Exactly 6 of 1,664 source-image pages are pointer-free, and no
  full page is entirely zero; skipping such pages cannot erase most
  materialization on this release.
* **Encode the fixup in the payload.** On this exact .NET producer image
  every proven relocation target is below 4 GiB and no nonpointer
  occupies the signed-64-bit interval
  `[INT64_MIN, INT64_MIN + 2^32)`. Encode image-relative target offsets
  in that range and use a four-lane signed comparison and masked
  image-base add. This removes bitmap extraction and the per-slot pointer
  arithmetic from the AVX2 hot path. Two independent links used the
  same managed Native AOT object `e47f0058…`, 0.9.9 sources, and the
  .NET 11 runtime archives. Checking of the full target range and absence
  of scalar collisions preceded launch. The experiment is confined to
  the AVX2 target and this verified payload. Both uninstrumented arms
  produced exactly `hello 𐐀\n`.

| Randomized within-block change vs matched stock relink | A/A wall / CPU | In-band tags wall / CPU |
|---|---:|---:|
| Bound greeting, 48 blocks | +1.58% / +2.48% | +4.75% / +5.18% |
| Fresh source greeting, 48 blocks | +1.13% / +0.15% | +6.98% / +8.02% |

A separate 32-block phase capture of the actual materialization interval
had −0.42% B/A versus −4.80% A/A; simulated operation count alone does
not explain wall time. Neither page hints nor a new packed format was
selected. The [archived inputs, hashes, counterfactual source and all
per-block samples](../../artifacts/benchmarks/startup-fixed-20261207/)
are separate from the recurrence and full product matrix.
