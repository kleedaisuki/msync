# Bottlenecks after 44068d73

2026-12-01 · Linux x64 Native AOT. The executable is the measured
`3abf3d05a88b…` image corresponding to `44068d73`; its SHA-256 matches
`artifacts/benchmarks/deep-optimization/images.sha256`. Fresh source-stage
diagnostics and recording-off Callgrind replays use the same frozen
standard-scale, seed-17 reference fixtures as the
[compiler/runtime comparison](compiler-runtime-deep-optimization.md).
Bound replays verify exact output against the corpus oracle. Wall p50s
below are from the prior telemetry-off cohort on this same binary, not
from instrumented runs.

| Journey | Remaining cost | Evidence |
| --- | --- | --- |
| Source-route Set and B+ | LLVM function optimization, especially InstCombine. Look next at repeated work and short-lived compiler allocations. | Direct child spans show `compiler.optimize` at 66% of the Set compile span and 73% of B+ in separate diagnostic recordings. InstCombine is the largest named pass in both; SROA is next on Set, SimplifyCFG on B+. The pass spans are diagnostic attribution, not production timings. Native Set optimizer Callgrind also shows substantial managed GC, write-barrier and memory-clear work; this is not guest GC. |
| Bound Unicode path manifest | Path/UTF-16 operations that still cross the machine/host boundary and materialize managed and guest strings. | 282.55 ms p50 and 576,207 machine entries in a separate census. Extension, filename and stem each run 65,000 times. Callgrind exclusive `Execute` 12.2%, `CallPath` 8.3%, `InvokeImport` 6.9%, `Cursor.Enter` 4.4% of whole-process instructions; these functions do not isolate pure crossing overhead. |
| Bound B+ / Set | Guest call and import handling; nonlocal interior-root resolution remains on Set. | B+ `Execute` is the largest named exclusive symbol (29.6%). The HPIR census still records 94.5% of guest instructions in machine code, 33,480 machine entries and 370,480 machine guest calls. Set has 97.6% machine instructions, but 38,263 of 45,242 interior-root candidates still reach the general owner lookup. Its `Nearest` costs 3.0% of whole-process instructions; the corresponding numeric-record benchmark gets 99.82% cache hits. |
| Bound line-oriented policy | Per-line input, including host async/locking paths; some numerical sites still use system remainder. | 28,001 non-inlined `text_range.next` calls, 51,376 system remainder hits. Callgrind names text-range calls, the input state machine and monitor operations; the largest fixed component is still startup. |
| Fresh short command | Native AOT static data reconstruction before managed entry. | `--version`: `RehydrateData` accounts for 27.65M / 37.12M simulated instructions, 74.5%. On bound signal and sensor it still accounts for about 29%. Signal's promoted arithmetic already handles 317,689 integer remainder hits with zero system remainders in the measured run. |

[Callgrind](https://valgrind.org/docs/manual/cl-manual.html) percentages
are simulated instruction counts, not wall-clock fractions; HPIR census
counts are a different denominator. Source/bound wall medians (B+ 912.91 /
76.69 ms and Set 277.20 / 76.45 ms) are independent user-facing routes,
not additive stage measurements. Filesystem/SSH was not reprofiled in
this pass; its last causal probes are in
[I/O ownership](io-flush-ownership-20261130.md) and
[end-to-end transport results](head-optimization.md).

## Engineering priority

1. For source execution, use identical frozen LLVM checkpoints to locate
   high-work/low-rewrite InstCombine sites and their temporary allocations,
   with SROA and CFG simplification measured separately. Do not blanket-skip
   passes or judge by noisy whole-process timings alone.
2. For bound execution, isolate a span-based path component projection on
   the existing guest UTF-16 storage before changing tiering thresholds.
   Keep raw/native spelling and endpoint semantics intact; measure removed
   host crossings and materializations on the existing Unicode fixture.
3. If containers dominate a real workload, attribute B+ interpreter work
   by function and boundary reason, and Set roots by access pattern. The
   machine-count fraction alone does not identify a promotion shortage.
   For many tiny invocations, first consider amortizing startup at the
   invocation boundary; the prior image-layout experiment
   [increased actual launch cost](head-optimization.md#attribution-and-resulting-changes).

Fresh raw receipts, checked output and the startup profile reside under
`artifacts/benchmarks/deep-optimization/current-bottlenecks/`. Run
`msync --no-config --no-telemetry run-ir candidate.mexe` under Callgrind,
with the frozen stdin redirected from the corpus. Collect the separate
runtime census with `--telemetry-level instructions --trace FILE`, or
compilation diagnostics with `--telemetry-level diagnostics --trace FILE
compile -O2 workload.msync -o OUTPUT`. Earlier exact-candidate Unicode,
sensor and numeric profiles are in the same evidence directory's parent.
