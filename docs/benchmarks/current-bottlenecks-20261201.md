# Current bottlenecks: Linux x64 Native AOT

This is a workload-specific priority list, not a pooled performance score.
The [earlier attribution](current-bottlenecks-44068d73.md) retains the original
production comparison. Current whole-image measurements use Linux x64 Native
AOT `a7915486ee8e…`; the recorded serial attribution and affinity-controlled
LLVM comparison use the earlier exact Ubuntu 22.04 release `1d66d4bccddb…`
and its bundled LLVM 22.1.8.

## Current profile: a7915486ee8e

| Route | Current owner of the cost | Measurement |
|---|---|---|
| Full source compile, B+ inventory at O2 | Semantic specialization, type/return projection and flow solving; optimizer traversal/worklists are the other major owner. | Recording-off symbolized Callgrind: Analyze 881.72M (49.10%) and OptimizeLlvmCore 584.00M (32.52%) of 1,795.92M instructions. Nested flow analysis, call type projection and source return shape are 184.16M, 174.68M and 172.05M; do not sum them. In separate diagnostics, optimization is 64.9% of the Set and 72.0% of the B+ inner compile interval. |
| Explicit LLVM, cold bound Set/B+ | Machine-code generation, especially instruction selection; not object linking. | The earlier serial Set profile attributes 62.18% of the complete launch's instruction reads to SimpleCompiler, including 28.68% to SelectionDAGISel. On the exact installed release three partitions cut paired cold wall 36.5%/38.3%, with 5.9%/4.3% more total CPU. The current image's B+ journey confirms three overlapping codegen spans and a link-only cache hit. |
| Sparse numeric bound execution | Generated guest loops and heap tracing/indexing; the small-object allocation callback is no longer a leading cost. | Same detached artifact and independently checked stdout: Trace, Mark and IndexObjects total 8.74M exclusive reads (21.04% of 41.52M). The allocation callback and allocator total 0.294M self (0.71%); this excludes inline allocation in generated code. Long arithmetic-only controls are not representative of this collector-heavy path. |
| Short artifact check | Fixed startup materialization, host allocation and artifact I/O. | Same Set artifact: 14.63M instructions. The fused startup kernel accounts for 2.62M self (17.92%); the individual ValidateInstruction entry is 0.321M self (2.20%), not the total of every artifact validation step. Independent current-vs-previous paired wall improves 7.43% for small checks and 8.98% at LSP initialization. |
| Local tree deployment | Waiting for durable flush and ordered publication. | The earlier exact 377-file diagnostic has a 247.13 ms transfer and 181.35 ms union of file-sync spans; publication waits overlap those spans. The subsequent [residual publication tests](local-publication-depth-20261201.md) reject larger buffers and broader or kernel-driven flush queues on the measured workload mix. |

Instruction shares are not elapsed-time shares. The compile allocation,
diagnostic intervals and unrecorded Callgrind runs are separate observations.
New B+ portable emissions match the prior exact object and the sparse result
matches independent stdout. Raw profiles, matching-image symbol identity,
phase traces and input hashes:
`artifacts/benchmarks/latency-continuation/cfg-startup-editor/current-attribution/`.
The [latest whole-image screen](crosscut-performance-20261201.md#combined-cfg-scratch-startup-and-completion-image-a7915486ee8e)
has 60/80 default cells over 5% faster, 20 within 5%, none over 5% slower
on that screen. Neither that count nor the source profile measures saturation.

The broad CPU priority is the repeated semantic representation/query work
plus the optimizer's remaining pass work. For runtime, distinguish heap
owner/root traversal from sustained numerical instruction cost and from
input buffering; an allocator rewrite or blanket validation removal does not
act on the largest measured owners. Keep durability at the publication
boundary instead of presenting fewer synchronizations as the same workload.

The later [combined scratch and direct hover verification](crosscut-performance-20261201.md#combined-instcombine-scratch-and-direct-hover-image-cd284b8b30a1)
uses a different executable, `cd284b8b30a1…`: it resolves the typed-hover
regression below and removes substantial optimizer diagnostic scratch
without changing the original emitted proof/visit evidence. Its exact
default latency suite and bounded saturation diagnostic are reported
separately from these attribution profiles.

## Earlier profile: 664b81158bde and installed Jammy release

| Route | Current owner of the cost | Measurement |
|---|---|---|
| Compile real Set/B+ source at O2 | Both semantic analysis and the Msync LLVM-IR optimizer. Inspect template instantiation and flow-domain preparation on the former; InstCombine's worklist and temporary state, then CFG simplification, on the latter. | On the combined image, recording-on optimizer 308.35/1,685.27 ms out of inner compile 466.57/2,291.83 ms (66.1%/73.5%); InstCombine 74.54/550.08 ms, SimplifyCFG 45.63/375.75 ms. The optimizer allocates 57.6/321.5 MB (not resident memory). With recording off, top-level B+ Analyze contains 925.12M instruction reads (50.15% of the whole launch), and OptimizeLlvmCore 592.97M (32.14%). Neither count is a wall interval. All emitted artifacts match reference bytes. |
| Explicit LLVM, cold bound Set/B+ | Machine-code generation, especially instruction selection; not object linking. | In the serial Set attribution `SimpleCompiler` consumes 62.18% of whole-process instruction reads, `SelectionDAGISel` 28.68% (nested). Against the serial provider in the exact installed executable, three coarse partitions reduce cold wall by 36.54%/38.33%, while consuming 5.89%/4.34% more aggregate CPU. On the preserved cache, IR work and codegen disappear; warm paired wall changes by +3.90%/+2.91% (A/A +0.62%/+3.39%). The residual Set difference is small and not explained by compilation. |
| Sparse numeric bound execution | Guest heap tracing, small allocations and pointer indexing, alongside the machine loop. | Same detached artifact and exact output on both images: whole-process instruction reads fall from 78.14M to 52.73M, while the self counts are unchanged for Trace (5.69M), Mark (1.64M), IndexObjects (1.41M), and the allocation owner/allocator (2.57M/2.48M). These five non-overlapping rows account for 26.1% on the combined image. Precision applies to this workload, not all native types or containers. |
| Fresh short CLI | The old variable-length startup reconstruction is gone; fixed copy/rebase and remaining host allocation/IO are separate costs. | Same Set check, pathname and content: 40.31M to 15.67M simulated instruction reads. Old `RehydrateData` was 27.84M (69.1%); the new startup wrapper is 3.06M (19.5%). `ValidateInstruction` is approximately 0.32M on both. |
| Local source-tree deployment | Durable file flush and waiting for ordered publication. | Fresh exact 377-file fixture: 247.13 ms transfer, 181.35 ms union of file-sync spans and 125.42 ms union of publication waits. These overlap. Verified contents, paths, file permissions, nanosecond file mtimes and the empty directory. |
| Editor, already-typed hover on realistic project | A small reproducible latency regression; the dominant changed operation is not yet isolated. | In the 31-pair editor cohort the p50 is 0.361 → 0.384 ms (+8.51% paired wall). A separate diagnostic recording gives 207.7 µs median server request including transport, 14.1 µs serialization and 31.3 µs write; overlapping, instrumented medians do not establish residual producer time. |

The [80-cell fixed-workload screen](crosscut-performance-20261201.md#combined-production-image-664b81158bde)
has 64 over 5% faster, 12 within 5%, and four initially over 5% slower; of the
four initial negatives only typed hover persists on targeted repeats.
Concurrent saturation is not interchangeable with single-invocation latency:
the separate recent seven-CPU scope still shows workload-dependent changes.
The priority for broad CPU improvement is duplicate semantic-analysis work
and optimizer worklist/fact lifetimes, then allocation/trace/index volume for
bound object-heavy paths. For explicit ORC, improve CPU cost rather than growing
the parallel pool to claim another wall-only gain. First-call-only laziness
would barely help measured cold Set/B+: they call 39/39 and 103/105 functions.

Fresh phase traces, simulated instruction profiles, oracles and exact input
hashes are in `artifacts/benchmarks/latency-continuation/unified-cohort-parallel-verified/current-attribution/`.
Warm/cold samples and the broad suite are in the parent directory; the installed
archive audit is `artifacts/release-validation/jammy-parallel-affinity/audit.json`.
The 19.5%, 26.1% and 62.18% figures use simulated instruction reads, not elapsed
wall time. For mechanism details see [ORC materialization](llvm-orc-materialization-20261201.md)
and [collector tracing](heap-leaf-tracing-20261201.md).

## Prior profile: 7d635955e2ba

| Route | Current owner of the cost | Measurement |
|---|---|---|
| Compile real Set/B+ source at O2 | Msync's LLVM-IR middle end. InstCombine is the largest named pass on both; SCCP and SimplifyCFG follow on Set, SimplifyCFG and SCCP on B+. | The inner compile spans are 514.8/2,153.4 ms; the optimizer spans are 339.5/1,523.9 ms (66.0%/70.8%). InstCombine accounts for 34.3%/31.3% of the optimizer spans. The optimizer allocates 58.0/324.3 MB of managed data, not peak residency. Each new object replays with exact independent output. |
| Fresh ordinary CLI | Native AOT initialized-data reconstruction, before the command body. | Recording-off Callgrind on a real Set object check resolves 27.84M of 40.31M whole-process instruction reads (69.1%) to `RehydrateData`. The top individual artifact validator is 0.32M reads (0.8%). Bare `--version` now bypasses this work; that launch speedup does not generalize to other commands. |
| Explicit LLVM, cold bound Set/B+ | Machine-code generation, object materialization and linking, not the remaining pass list. | With the compact pipeline and no disk cache, diagnostics measure 645/3,225 ms in `hpir.llvm.materialize` (66.3%/73.5% of the respective LLVM compile spans), versus 215/771 ms in optimization. These are inclusive per-trace attributions with recording enabled. The packaged cache hit actually skips both IR compilation and optimization. |
| Sparse numeric bound execution | After startup, guest tracing, allocation and pointer indexing are material alongside the machine loop. | Of 78.14M whole-process instruction reads, `HpirHeap.Trace` is 5.69M, `Mark` 1.64M, and `IndexObjects` 1.41M. The allocation owner and `HpirHeap.Allocate` add 2.57M and 2.48M exclusive reads. This is not a measure of every object type or every collector workload. |
| Local source-tree deployment | Durable file flushes and waiting for ordered publication. | Exact 377-file fixture: 199.6 ms transfer interval, 148.7 ms union of file-sync spans, 100.9 ms union of publication waits. These overlap. The tree's paths, bytes, modes and nanosecond mtimes all match. |

Use the source compiler's pass-work and scratch ownership as the first target
for source-heavy workloads: remove repeated work over unchanged facts and
shorten proven temporary lifetimes before adding more rewrite rules. Measure
Native AOT startup independently for short commands; the prior static
initialization counterfactual did not solve it. For explicit cold LLVM, reuse
compiled objects or avoid materializing unused code rather than cutting more
verified hot-code optimizations. On sparse or container-heavy runtime paths,
target actual object traversals and owner lookups, not an allocator rewrite
without counterfactual evidence.

The exact-image broad sweep passes all 80 harness cells. Among the 36
application cells, 30 are over 5% faster, four within 5%, and two initially over
5% slower; both initial slow Signal cells fail to reproduce in independent
48-block A/A plus A/B checks. The four initially slow short CLI cells also fail
to reproduce in 48-block checks: the two check commands are 6.4% and 10.4%
faster on paired wall; both small copy routes are within 1.2%. Same-age paired
PTY sessions are 10.3–16.7% faster at fixed state and 10.2–18.1% faster with
growing state across the four 128-submission windows. The separate REPL startup
and some editor and I/O cells remain mixed; this is not uniform improvement.

Raw source and JIT traces, Callgrind profiles, the local tree receipt, and
short-route reruns are in
`artifacts/benchmarks/latency-continuation/unified-cohort-compact/current-attribution/`.
The sibling `six-groups.json` and `paired-pty.json` preserve distinct cohorts.

## Earlier discriminants on the unified image

The broad checked image in this section is `817585917d8c…`, not R7. Fresh O2
diagnostic traces on the same Set deduplication and B+ inventory sources
attribute **67.3%** and **75.3%** of their inner compile spans to
`compiler.optimize`. Both produced portable objects replay with exact
fixture output. The largest named pass is still InstCombine, now
**18.6%** and **28.0%** of the optimizer spans. ADCE and SROA follow
for Set; SimplifyCFG and SCCP follow for B+. This shifts the target from
isolated rewrite rules to shared pass traversal, facts and worklist
ownership. These are inclusive phase attributions with recording enabled,
not recording-off wall benchmarks; parent and child spans must not be added.
The source/object/output hashes, raw traces and denominators are in
`artifacts/benchmarks/latency-continuation/unified/current-compiler/`.

The other bottlenecks separate by workload:

- The pipe-only metadata fast path and repeated editor snapshot traversal are
  no longer the same dominant problems on the unified image
  ([paired results](crosscut-performance-20261201.md#unified-native-vs-original-measurements)).
  A recording-off Callgrind run of the real Set object check resolves
  27.74M of 40.20M whole-process instruction reads (69.0%) in Native AOT
  `RehydrateData`. The same startup reads remain in the sparse bound
  run (34.6% of 80.08M total). These are instruction reads, not wall
  shares; `unified/current-cpu/` preserves exact inputs and profiles.
- The [sparse trace path](heap-leaf-tracing-20261201.md) no longer dispatches
  66,870 edge-free leaf pops; its 66,875 borrowed-owner matches remain.
  On the same bound input running on the unified image, `MarkBorrow`,
  `Trace` and `Mark` account for 4.19M, 3.02M and 2.87M self instructions
  respectively, out of 80.08M whole-process instruction reads.
  Pointer-rich Set/B+ do not show the same heap speedup, so they are not
  evidence for a blanket allocator replacement.
- In the 32,768-operation Number, Bool and Function controls, 94.4–96.3%
  of calls to the tiny recurrence, flip or captured closure already execute
  as direct machine calls. Generic dispatch therefore cannot explain most
  retained loop work; frame setup and the actual callee body are the useful
  candidates to isolate. Exact functions and counts:
  `unified/current-cpu/type-hot-calls.json`.
- The unified image's fresh 377-file source-tree deployment verifies names,
  exact bytes, file modes, nanosecond mtimes and the empty directory. The
  diagnostics SQLite record reports 349.86 ms inside the transfer, 263.91 ms
  in the union of 377 per-file durability intervals, and 226.84 ms in the union
  of publication waits. These intervals overlap and must not be added.
  Raw database and receipt: `unified/current-local-tree/`. The
  [new flat Range<Path> scheduling](path-text-pipeline-20261201.md) is a
  different route and its 43–51% wall gain does not extrapolate to tree copies.
- Small explicit LLVM runs still pay process-local sidecar/session setup; the
  cached 8M-sample signal initially gave +7.28% CPU on the unified image
  versus its bridge-only LLVM control. An independent randomized 24-block
  repeat on CPU 4 gives −2.41% to −0.51%, comparable to the A/A difference.
  In a separate [instruction control](llvm-cache-hash-and-native-imports-20261201.md#preserved-numerical-timing-delta)
  both images execute the same 7.124B native-object reads (93.75% of the
  process). That remaining compute, rather than extra work introduced by
  Process/Connection specialization, is the useful hot-loop target.

## Earlier R7 attribution

| Journey | Dominant measured cost | Evidence |
|---|---|---|
| Fresh short CLI | Native AOT initialization before managed entry | R7 bare `--version` performs 37.19M instruction reads; `RehydrateData` alone accounts for 27.71M (74.49% self). R7 `check` of the same frozen Set/B+ objects adds only 3.52M/12.79M total instruction reads relative to that baseline. |
| Compile real Set/B+ source at O2 | LLVM middle end; InstCombine remains the largest named pass | Fresh R7 diagnostics attribute 69.75%/73.65% of the compile span to optimization, and 23.72%/36.41% of the optimization span to outer InstCombine calls. Set's next named passes are SCCP and ADCE; B+'s are SimplifyCFG and SROA. Both produced HPIR objects replay with exact independent output. |
| Open a 400-declaration editor document and request typed hover | Repeated enumeration of persistent visibility snapshots while freezing semantic observations | On AOT `54ae72e6a3d4…`, after LSP initialization, the analysis worker accounts for 173.21M instruction reads. Freeze accounts for 144.92M inclusive; collecting required bindings by enumerating whole visibility snapshots accounts for 138.39M (79.9% of the worker). This denominator is not request wall time. |
| Copy the local source tree (377 files, 5.53 MiB) | Durable per-file flushes and ordered publication | R7 transfer span 346.25 ms; file sync interval union 277.53 ms; publication-wait union 233.46 ms. These intervals overlap and must not be added. Separate strace confirms 377 successful file syncs. |
| Short explicit LLVM JIT, pre-existing native object | Native sidecar load and per-process session setup | Standalone Native AOT setup control with release-owned LLVM 22.1.8: `dlopen` 6.05 ms of 7.87 ms setup. The product's standard cached LLVM controls are still slower than x64 auto. Large repeated arithmetic can amortize setup: the 2,097,152-sample signal control is 11.9% less paired CPU than x64. |

The editor-focused AOT candidate `a503ae352905…` removes the repeated
visibility work. Relative to R7, the 21 randomized pairs give a 44.65 →
15.37 ms wall p50 for flat400 open + typed hover (−58.6% median paired,
21/21 faster). In the matched attribution the worker drops from 173.21M
to 34.84M instruction reads and Freeze from 144.92M to 6.52M. Remaining
work shifts to semantic body/type/value work and to reprojecting accepted
declaration and value views as revisions are appended. Realistic ordinary
completion is −20.4% paired; first cold standard completion is mixed
across two pinned cohorts and already-warm tiny typed hover remains slower
in both (first cohort marginal p50s 0.295 → 0.326 ms). These are different
journeys, not a uniform editor improvement. Full samples:
`artifacts/benchmarks/editor-shared-lexemes/final-native-21.json`.

Bound-runtime priorities are workload-dependent. For R7 B+ workloads the
allocation bridge has already removed 18,257 generic machine entries while
keeping the same collection and ownership work; another broad allocator
rewrite is not supported by that observation. The [native value controls](native-effect-values-20261201.md)
instead isolate repeated host-boundary work: at one million operations on AOT
`6ba068bec4ec…`, Type containment is 69.1% less paired CPU, remote
Connection qualification 70.8% less, and Process projection 14.0% less.
The 8,192-operation controls are mixed. This is not evidence that every
native type or small invocation improves.

The [same-age PTY sessions](repl-hir-snapshot-20261201.md) on that integrated
image reduce the median paired Enter-to-prompt latency by 5–11% across four
128-submission age windows in each of fixed and growing workloads. In the
last growing window p95 remains 42.8 → 42.9 ms and the upper tail is not
uniformly better.

Two short-path interventions are already characterized in isolation. The
Linux pipe-only version prototype (`de42cc047c1f…`) changes bare
`--version` wall p50 from 14.53 to 1.94 ms (31 alternating pairs, median
paired change −86.66%); the managed multi-option version control is +0.78%
paired wall. This bypass does not optimize managed startup. Decoder-only AOT
`2ccb666798a0…` lowers B+ object-check instruction reads from 49.99M to
48.84M, but 31 real paired invocations improve wall by only 1.41%; Set is
within 0.14%. These results argue against prioritizing isolated decoder
micro-optimizations for short invocations.

The later integrated AOT image `6ba068bec4ec…` passes the local Linux x64
packaged smoke with actual LLVM 22.1.8 native object reuse and independently reproduces
the pipe-only version improvement (14.82 → 2.03 ms wall p50, −87.61%
median paired). Its managed version control is +3.45% paired wall, and
the two artifact checks remain near parity (+1.04% Set, +0.42% B+).
Use `final-cli-pairs.json` for the integrated cohort; the prototype
cohort is retained separately and not pooled. The file-snapshot probe sped
up repeated decoding in an isolated component but did not justify its copy,
rental and retry branch in actual CLI checks; the follow-up source keeps
streaming.

The integrated seven-pair suite still has mixed results, including several
short application wall regressions. Independent 31-pair repeats (same
artifacts by SHA-256, exact output, CPU 11) do not reproduce the large
signal and sensor object or sparse numeric bound regressions. The sparse
numeric relocatable route remains +5.72% paired CPU and +6.20% wall;
its matching bound route is −2.36% CPU. Separate reports:
`integrated-cells.json` and `short-route-repeat.json`.
Recording-off Callgrind of that same relocatable on both images reports
83.99M → 83.86M instruction reads and 0.451M → 0.320M inside artifact
reading. Thus its observed timing regression is not explained by more
decoder instructions. In the candidate, the 27.71M startup self cost
remains largest. Guest heap `Trace` and `MarkBorrow` together account for
8.41M self instruction reads, around 10% of the process; collection and
interior-root handling are a more useful runtime target than treating it
as an arithmetic-only workload.

On the next image `93b6aca0a705…`, which removes the snapshot overlay,
48 randomized four-arm blocks replay exactly the same sparse .mso and
.mexe files by pathname. Auto still gives +4.96% paired CPU / +4.19%
wall for .mso, versus −1.24% / −0.90% bound. Forcing the physical
executor with `MSYNC_JIT=off` in 24 separate randomized four-arm blocks
gives −3.85% and −3.42% paired CPU respectively; the relocatable
regression is not reproduced there. This is a discriminant for the
automatic execution path, not proof of a particular JIT instruction or
allocation being at fault. Both receipts retain user/system CPU,
page faults and involuntary switches; they are not pooled with the
earlier 31-pair repeat.

Treat compiler/analysis representation work and avoidable repeated queries as
the first CPU targets for source and editor journeys. Treat short CLI startup
and filesystem waiting as separate problems. Keep x64 automatic JIT selection
for short workloads; evaluate the LLVM tier on workloads large enough to
amortize setup, not from its isolated code quality. Physical artifact checks,
publication ordering, and existing durability remain separate contracts.

Raw current measurements and image identities are under
`artifacts/benchmarks/latency-continuation/` (including `attribution/` and
`decoder/`). The source traces use `--telemetry-level diagnostics` and
their percentages are within a trace, not uninstrumented timing. Other
references: [Callgrind instruction reads](https://valgrind.org/docs/manual/cl-manual.html),
[LLVM setup and object reuse](llvm-code-cache-and-runtime-20261201.md),
[startup layout trade-offs](native-aot-startup-layout-20261201.md),
and [filesystem flush ownership](io-flush-ownership-20261130.md).

## 0.9.9: eager record retention versus immediate consumption (2026-12-07)

On HEAD 381aab66, the release package binary used was Linux x64 Native AOT
0.9.9, SHA-256 88bf4cca55ae3442536c4b813847e5dfc859dd1641701ab522a3e6298724b534.
The [numeric-record fixture](../../tests/Performance/Corpus/compute.py) uses seed
17 and 32,768 rows, selecting multiples of seven. A produces the eager
snapshot before the reduction. B removes that snapshot and calls the same
stateful row factory once per tick, then immediately consumes the row.
The reduction only touches private accumulators in this fixture. Both print
4682, 70015 and 134607 on separate lines. This is a source-level counterfactual
for these inputs, not an implemented fusion optimization or permission to
reorder arbitrary effects.

Both sources were compiled with the release CLI's default O2 using
`compile --prepare SOURCE -o BOUND`. With input `17\n32768\n`, each invocation
started the same binary on CPU 15 with `--no-config --no-telemetry run BOUND`;
48 shuffled A/A2/B blocks (seed 67) followed one warm-up block.
Median wall times A/A2/B were 23.73/22.87/17.79 ms.
Median within-block B/A changes were -21.45% wall / -22.81% child CPU;
identical-input A2/A was -3.05% / -2.72%. A separate earlier 23-pair
screen gave -7.20% paired wall: treat the direction and the work counts
as more portable than the exact latency delta.

| Sum of per-collection counters, separate diagnostics run | A | B |
|---|---:|---:|
| Collections | 5 | 6 |
| Borrow candidates | 66,875 | 12 |
| Owner binary searches | 117 | 6 |
| Indexed objects, summed across collections | 66,910 | 32,783 |
| Queued marks | 20 | 6 |

The frozen sparse artifact independently reproduces all A counts above on
the same release. A's 66,758 adjacent-owner hits explain why counting every
borrow as an expensive search gives the wrong answer. At the producer,
`SnapshotTransform` passes only `IsGuestPointer(callback.ReturnType)`;
`HpirTransformImports.ElementLayout` maps true to a borrowed slot. The GC
already supports exact roots. Preserving proven object-base results at this
boundary is a separate hypothesis: B changes retention and scheduling as
well and does not isolate a root-layout speedup. Window data and addresses
of storage can genuinely be interior. [Allocator-site analysis](../../artifacts/benchmarks/runtime-residual-20261201/numeric-index-findings.md).

The paired samples, both source files and separate SQLite work records
are in [the evidence directory](../../artifacts/benchmarks/causal-attribution-20261207/).
For counts, join metrics.record_id to records.id, restrict name to
`hpir.heap.collect`, and sum the named `gc.*` metrics across collections.
