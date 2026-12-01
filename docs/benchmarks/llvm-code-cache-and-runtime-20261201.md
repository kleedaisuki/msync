# Cross-process LLVM reuse and remaining native hot paths

The Linux x64 Native AOT image `1aa164c68073…` was built with the pinned
.NET 10.0.403 SDK. The object-cache comparison executes identical frozen
source-free bound HPIR and inputs in independently launched processes, with
recording off. All output matches the existing independent corpus oracles.
The same source-built LLVM 22.1.8 sidecar is selected in every LLVM row.
The uncached control uses `MSYNC_JIT_CACHE=off`; the hit row has a previously
populated uncounted object slot in a repository-local cache. Each standard
cell uses nine alternating triples; the 2,097,152-sample signal control uses
seven. Default x64 auto is a separate engine control, not a measure of cache
overhead.

| Workload | x64 auto CPU p50 | LLVM uncached CPU p50 | LLVM hit CPU p50 | Hit vs uncached, paired CPU |
| --- | ---: | ---: | ---: | ---: |
| Signal, standard | 29.1 ms | 197.9 ms | 50.9 ms | −77.5% |
| Numeric records, standard | 29.4 ms | 121.2 ms | 54.7 ms | −54.5% |
| Unicode path manifest, standard | 180.1 ms | 514.4 ms | 202.7 ms | −60.5% |
| Live policy, standard | 36.7 ms | 370.6 ms | 63.7 ms | −83.3% |
| Signal, 2,097,152 samples | 404.3 ms | 518.3 ms | 367.3 ms | −31.3% |

The last row is also **−11.9% paired CPU** versus x64 auto; cached LLVM
does not beat x64 on the four standard controls. Thus sharing native
objects removes most compilation cost without implying that process-load
cost has vanished. Production x64 automatic selection remains unchanged.

A separate extracted-package smoke uses the privately built adjacent
22.1.8 sidecar. The first independent process observed cache miss, LLVM IR
emission, parse, O2, code generation, and an authenticated 2,104-byte entry.
The next process observed cache hit, native object load, 2,024 object bytes
and 449 executable bytes, with no emission, parsing, optimization or code
generation. Both executed the source-free artifact and produced the exact
oracle. The package manifest audit covered 500 entries. This is local Linux
x64 evidence, not native Windows or ARM64 acceptance.

The same candidate adds compiler allocation work elimination. Against the
previous native image `00b742da5eb1…`, 11 alternating checked source compile
pairs reduced Set CPU by **6.77%** and B+ by **4.49%**, with byte-identical
complete HPIR in both sets of runs. The exact-checkpoint B+ optimizer reduced
CPU by **7.72%**. Set's shorter isolated optimizer timing was mixed. The
managed exact-checkpoint allocation reduction was **10.99%** for Set and
**10.33%** for B+. Stage-gated native Callgrind shows **23.7% fewer
simulated InstCombine instructions** in both programs; total optimizer
instructions drop **5.74%** and **5.45%** respectively. The poison visitor
retains its original walk and budget;
it avoids allocating a set for the usual single known poison/entry and does
not make a weaker proof.

## Allocation and redirected input

The later Linux x64 Native AOT image `0eabea27a195…` includes the
allocation bridge and a host-owned strict-UTF-8 line reader. Compare it
to `1aa164c68073…` under auto, using the same bound artifact per workload,
13 alternating process pairs and an independent output check. B+ uses
**7.0% less CPU** and the bounded sensor **7.4% less CPU**; reference Set
and Unicode are mixed near zero. Live-policy wall/CPU in this short
cohort was slower; exact recording-off Callgrind for that same whole CLI
input gives 136,455,181 → 135,014,380 instructions (−1.06%). The original
wall/CPU pairs are retained, not replaced by the instruction count.

On bound B+, machine entries drop from 33,480 to 15,223, with 18,257
allocation operations serviced without returning to the general dispatcher.
The existing heap owner still allocates; when it needs collection, it
returns control to the canonical collector with the original root-map
instruction. Guest calls/instructions, allocation count/bytes, collection
count and exact/borrowed ownership results match. Whole-process Callgrind
work drops 3.31%. A cache-hit B+ run also exercises the current process's
allocation callback, not an earlier process address.

[Input-specific traces](redirected-input-20261201.md) separate the I/O
change from that combined image: the same Native AOT probe and pipe-fed
artifacts allocate 47.3% less managed memory for live-policy and 45.6%
less for the bounded sensor. Buffered lines no longer allocate a Task for
the decoder's completed result; pending stream reads still keep their turn,
with BOM, strict UTF-8, mixed newlines and shared REPL/program consumption
tested. Malformed input preserves the original failing source range.

Across the 36 core application cells compared to `44068d73`, 19 improve
by more than 5%, 15 are within ±5% and two are slower by more than 5%.
The two slow cells are reference numeric-record source and object routes;
the same bound workload is not a representative substitute for those
routes. An independent 31-pair repeat on a pinned CPU replays those
actual routes and does not reproduce the regression: source CPU −9.71%,
each image's own object CPU −4.47%, and a shared baseline object CPU
−10.26%. All results are retained separately; the short sweep is not
replaced or pooled. All 44 other product-suite cells completed their checks but wall
effects remain mixed. These are comparison thresholds, not statistical
significance claims. Reporting and raw data are under `runtime-core`,
`runtime-other` and `runtime-incremental-pairs.json`.

The final image `f008b9f7e47c…` also avoids a repeated managed heap
reference write at machine re-entry and consumes a completed input
`ValueTask` before releasing its reader turn, without starting an async
state machine. Its focused same-artifact 17-pair native cohort against
`1aa164c68073…` reports B+ −2.9% CPU, Set −6.8%, bounded sensor −5.1%,
live-policy −14.4%, and Unicode +1.0%. The cohorts are independent
and not pooled. A fresh malformed pipe journey preserves E0300 and
its original byte cause; a redirected REPL also recovers in the same
session after reporting the originating submission. See
`final-runtime-pairs.json` and `input/final-cli-spot.json`.
The same final binary passed the real `packaging/smoke.py` entry point
with its adjacent LLVM and the 500-entry extracted-archive audit. See
`packaged-final-smoke/evidence.json`. This locally built glibc-2.38
sidecar is not evidence for the Ubuntu 22.04 ABI floor; the baseline
release and native Windows/ARM64 jobs remain separate.

Raw paired samples, exact-image receipts, replay scripts and archive smoke
are in `artifacts/benchmarks/cache-continuation/`. For design see
[LLVM native object reuse](../design/llvm-orc-object-cache.md) and
[LLVM InstCombine](../design/llvm-instcombine-port.md).
