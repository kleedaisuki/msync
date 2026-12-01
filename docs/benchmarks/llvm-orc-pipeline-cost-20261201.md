# LLVM ORC middle-end pipeline cost

## Question and exact comparison

The default HPIR ORC backend uses LLVM 22.1.8 `default<O2>` and native
code-generation level 1. Earlier work varied the code-generation level, not the
IR pass pipeline. This experiment isolates the latter against the immutable
source freeze underlying Native AOT image `5288ccc9821f…`.

The private Native AOT executable is `e0e272a7c351e967945176232495f0aabc8453bfc0d057d8c6c5d3d01aaa1780`.
It changes just `HpirLlvmJit` in a detached source tree. An experiment-only
selector chooses one of three pipelines in the same executable:

| Label | Actual LLVM pipeline |
|---|---|
| O2 | `default<O2>` |
| O1 | `default<O1>` |
| compact | `function(sroa,early-cse,simplifycfg,instcombine,gvn,sccp,adce,simplifycfg)` |

The pipeline string participates in the existing object-cache identity.
No code-generation setting, host-helper memory contract, guest frame/layout,
collection boundary, numerical rule, library, or executable changes between
arms. All variants retain source-free bound inputs and independently checked
output. Only the compact preset is retained in production after the acceptance
below; the selector and alternative presets remain private experiments.

LLVM's [new-pass-manager documentation](https://llvm.org/docs/NewPassManager.html)
describes the module/function nesting and C pass-builder interface. The pinned
[`PassBuilderPipelines.cpp`](https://github.com/llvm/llvm-project/blob/llvmorg-22.1.8/llvm/lib/Passes/PassBuilderPipelines.cpp)
constructs a separate O1 simplification pipeline and adds substantially more
repeated scalar, loop, interprocedural and vector work at O2. HPIR already
supplies physical frames, function entry/return protocol, and explicit runtime
boundaries; whether that extra LLVM work pays for itself is still an empirical
code-quality question, not a reason to drop it by assumption.

## Phase attribution, distinct from whole-process latency

A managed driver invokes the exact Runtime's real ORC emission and execution.
Only compilation has a sink-neutral RuntimeTimeline; execution is independently
checked without a profile. Five alternating samples per arm after a cold
discard supply the following marginal medians. These are CLR-host attribution
observations, not Native AOT release timing:

| Bound workload | O2 optimize / materialize ms | O1 optimize / materialize ms | compact optimize / materialize ms |
|---|---:|---:|---:|
| Process, 8,192 operations | 11.24 / 15.90 | 6.47 / 16.61 | 4.12 / 17.56 |
| Set reference | 477.63 / 518.39 | 325.26 / 572.15 | 148.32 / 524.26 |
| Signal, 2M samples | 93.36 / 108.15 | 61.64 / 116.18 | 25.26 / 117.92 |

Raw emitter IR is additionally replayed with the pinned `opt-22` on CPU 2.
This is a compiler-work probe, not the product's target machine or invocation.
For Set O2, named pass time is dominated by InstCombine (26.1%), GVN (15.2%),
SimplifyCFG (8.5%) and SLP vectorization (7.9%). The compact pipeline retains the
first three mechanisms but omits much of the surrounding repeated pipeline.
Actual in-process ORC phase measurements, rather than external opt duration,
own the phase table above.

## Native process screen

The screen runs on Linux x64, .NET SDK 10.0.403/runtime 10.0.14, CPU 7.
Each observation is a fresh Native AOT process with recording disabled.
Cold means `MSYNC_JIT_CACHE=off`; warm means independently prefilled
private per-pipeline object directories. Their hashes and mtimes are checked
after timing. The O2 repeat arm has byte-identical object payloads.

Three randomized blocks are an inexpensive discriminating screen, not a final
small-effect result. Compact cold CPU changes are −19.85% for Process 8K,
−15.20% for Signal 2M, −27.56% for Set, and −30.22% for B+. O1's corresponding
changes are −5.08%, +4.04%, −15.56%, and −19.75%. Those results include
startup, cache policy, compilation and execution, rather than treating a
smaller optimization phase as an end-to-end speedup. Warm small screens have
large A/A variability, so the complete raw screen remains separate from the
larger warm repetition.

## Confirming cold cost and warmed code quality

The final cold comparison uses all six permutations of O2, an identical O2
repeat, and compact. The repeat shares the same cache directory during setup;
timed cold invocations explicitly disable the cache. Six whole-process blocks
give:

| Workload | O2 / compact CPU p50 ms | Compact CPU / wall change | O2 A/A CPU / wall |
|---|---:|---:|---:|
| Process 8K | 72.78 / 68.81 | −6.11% / −5.58% | +0.46% / +0.68% |
| Signal 2M | 495.51 / 471.62 | −7.76% / −10.85% | −4.07% / −7.37% |
| Set reference | 962.90 / 689.64 | −27.80% / −27.76% | −3.31% / −3.38% |
| B+ inventory | 4170.40 / 2818.61 | −32.46% / −32.46% | −1.14% / −1.10% |

Signal's small cold effect is not established independently of its A/A movement
at this sample size. Set and B+ give the strong whole-invocation compile-cost
evidence. The earlier three-block results are preserved, not pooled.

A separate warm comparison uses all 24 permutations of four arms, including an
O2 repeat with byte-identical object payloads in its own cache directory. Each
fresh process reads its primed object; all cache bytes/mtimes stay unchanged.
Those fresh processes do not repeat IR emission, optimization or machine-code
compilation; native-object loading and linking remain inside timing:

| Warm workload | Compact CPU / wall change | O2 A/A CPU / wall |
|---|---:|---:|
| Process 8K | −6.20% / −6.10% | −8.27% / −7.98% |
| Process 1M | −0.22% / −0.27% | −1.59% / −1.74% |
| Signal 8M | +0.80% / +0.34% | +1.07% / +1.10% |
| Set reference | −3.04% / −6.08% | −1.73% / −1.72% |
| B+ inventory | −10.46% / −10.09% | −1.86% / −1.24% |

The B+ paired ratio is much larger than its marginal p50 change
(67.00 → 65.56 ms CPU), and the tiny Process arm's A/A shift is large; neither
is a headline warm speedup. The conclusion is substantial cold compile
reduction without a demonstrated warmed workload regression in these controls.
O1, in contrast, is **6.52% slower CPU** on warmed 8M Signal against an A/A
movement of +1.07%, and is rejected as the default replacement.

A recording-disabled Callgrind control uses the identical 2M Signal artifact.
The ORC object's self instruction reads are 1,685,567,349 (O2),
1,679,159,541 (O1), and 1,685,680,809 (compact). Compact changes the actual hot
code work by only +0.0067%; its whole-process reads fall 4.59%, including the
cold compiler. Valgrind reports its own target features, so it compiles a
separate object in each arm; these profiles are instruction controls, not
native wall measurements. O1's wall regression despite slightly fewer reads
is another reason not to substitute instruction count for execution time.

## Retained implementation

`HpirLlvmJit.Pipeline` is the single string authority. A private shared
NUL-terminated UTF-8 byte array is derived once from it and passed to
`LLVMRunPasses`; cache identity and actual optimization telemetry use the same
constant. Native codegen remains level 1. The existing native optimization span
additionally records function scope and the eight configured function passes.
There is no selection heuristic, proof cache or per-execution pipeline option.

All thirteen typed native fixtures pass off-versus-LLVM exact output and
logical flow on source, portable object, bound object, staged compilation and
detached source-free execution, at 128 runtime-fed operations. A real missing
child with two inlined lifts preserves byte-identical `E0300` output and its
original `release` range at `failure.msync:1:21`; a real valid child then
recovers. The no-selector production Runtime builds with zero warnings/errors
and positively records the selected pipeline and eight configured passes.
Its first source-free managed process compiles/stores; a second fresh process
hits the object cache and skips optimization. The root integration separately
repeated this with exact Native AOT image `7d635955e2ba…`, against the same
integrated production source with the old pipeline (`ee683febf097…`). Nine
randomized cold blocks for each bound workload improve Set CPU/wall by
29.43%/28.38% and B+ by 31.31%/30.42%; all nine compact samples in each case
win on both metrics. Identical-binary A/A CPU deltas are −2.75% and +1.12%.
The cold 8K Process shows −12.11% CPU against −4.26% A/A, with six of nine
pairs faster in either comparison; it is weaker evidence than Set or B+.
See `artifacts/benchmarks/latency-continuation/unified-cohort-compact/native/`.

The same frozen production source is published on actual Jammy glibc 2.35
as CLI `4c529cff441b…`, with the pinned LLVM sidecar
`4a7c4cd4a0c6…`. The archive `a47a3d8d0032…` passes all 526 manifest
entries and has a 2.34 floor on the CLI, LLVM, and SQLite ELFs. A native
Process fixture is compiled and bound inside the container before timing
the cold/warm routes: an earlier host-bound fixture recorded the host
working directory and correctly produced an explicit process failure when
that directory was absent on Jammy. The in-container artifact returns
`28672\n` on both fresh runs; trace verifies miss/compile/store then
hit/link without IR compilation or optimization. Packaged typed source,
standard library, cached numeric/Process/Connection and four real REPL
scope cases also pass. Evidence:
`artifacts/release-validation/jammy-unified-compact/`.

## Semantic and evidence boundaries

Both O1 and compact pass the existing LLVM raw-width/alias/result ABI,
binary64 bits, dynamic dividend/divisor and ordinal boundary, logical-flow,
deep guest call, root/collection, primary host-failure and actual cancellation
journeys. Each also passes all 219 FutureLift operation/carrier combinations,
including independent producer identity, guarded indirect raw input and exact
node/dependency accounting. These are managed hosts executing actual ORC
machine code; Native AOT application invocations separately validate each
frozen application oracle.

The first managed warmed Set timing overlapped another agent's Callgrind on
CPU 7 until 08:49 CET. That timing is retained as a contaminated observation,
not used for a recommendation. Subsequent Native timing begins after the
other profiler moves to CPU 6.

All sources, exact Native AOT image/hash, compiler phase samples, frozen input
hashes, whole-process raw samples, native-object payloads, and raw-IR pass
reports are under `artifacts/benchmarks/jit-pipeline-20261201/`.
The development selectors are private probes, not a new product option.
