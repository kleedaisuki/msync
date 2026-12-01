# LLVM ORC native materialization cost (2026-12-01)

## Final packaged result

The final same-executable Jammy gate uses Native AOT CLI `1d66d4bc…`, old provider
`4a7c4cd4…` and the affinity-correct bridge provider `5713befe…`. The final native
source is `b34e9b32…`; managed source is frozen in `production/managed-final.sha256`.

| Exact packaged workload | Cold wall change (6 AB/BA blocks) | Cold CPU change | Warm wall change (48 blocks) | Warm A/A |
|---|---:|---:|---:|---:|
| Set | **−36.54%** | +5.89% | +3.90% | +0.62% |
| B+ | **−38.33%** | +4.34% | +2.91% | +3.39% |

Every cold pair improves wall time. This is a cold-latency optimization using up
to three actual CPUs, not a claim that every warm benchmark improves. The small
Set warm increase is retained as a trade-off; B+ warm movement is comparable to
its A/A control. Three-core cold peak-RSS measurements on the final Debian CLI
increase Set from 91.4 to 104.4 MiB and B+ from 120.1 to 152.7 MiB. The machine
code of the long Signal control is byte-identical across old/new providers.

Exact final receipts:
`artifacts/benchmarks/latency-continuation/unified-cohort-parallel-verified/release-{cold,warm}.{json,log}`;
archive audit: `artifacts/release-validation/jammy-parallel-affinity/audit.json`.
The investigation below preserves the earlier discriminating experiments rather
than mixing them into this final cohort.

## Finding

After the compact function pass pipeline, explicit cache-off ORC compilation is
primarily **machine-code generation**, not symbol lookup or object linking. The
first lookup compiles the complete module. Merely adding compile threads cannot
split that work. Function-first-call laziness would omit little in the measured
workloads: Set executes all 39 emitted functions; B+ executes 103 of 105, with
only 238 of 13,926 HPIR instructions in its two unused functions.

The initial global machine-code shortcuts are unsuitable: FastISel saves cold
compilation but slows long Signal execution; CodeGen0 expands text substantially
and slows that workload by over 60%. Keep the compact middle end and CodeGen1.
A supported structural alternative—eager coarse partitions in independent LLVM
contexts—does show a large materialization-wall improvement in an isolated
upstream experiment. Its real Native AOT CLI acceptance is recorded separately
below; the compile-only experiment is not an end-to-end product result.

## Exact inputs and scope

- Source freeze: `.temp/latency-continuation/unified-cohort-compact/source`,
  underlying Native AOT CLI SHA-256
  `7d635955e2bae857c66c011b203882d61cfb8b71f4d1d8472180cd6b5dae2ad1`.
- LLVM 22.1.8 release sidecar: SHA-256
  `a07a645195d00d9766686a9cdd4a04bf9b95e736e05c5339d741efa3fcee3210`.
- Same-executable codegen screen: private Native AOT CLI SHA-256
  `a3e724999a28017db048d531b1c99df86fea0543f92762f6121430c21aef5654`,
  with an experiment-only environment selector and cache-key separation.
- All native fixtures are frozen source-free bound artifacts and independent
  stdout oracles in `artifacts/benchmarks/jit-materialize-20261201/fixtures`.
  Every process checks exit, exact stdout and empty stderr. Warm runs prime
  private object caches once and verify retained object SHA/mtime stability.
- Native codegen screen uses CPU 8. Structural bridge uses CPUs 8–10 because
  the intervention specifically consumes 2–3 compilation workers. Host-wide
  unrelated builds were active; randomized order, CPU time, wall time and true
  same-image/same-cache A/A controls are retained rather than hiding that noise.
- Full driver sources, samples, object files and probe sources live in
  `artifacts/benchmarks/jit-materialize-20261201/`.

## Causal attribution: not an expensive linker

A complete cache-off Native AOT Set journey under Callgrind records 1,787,818,782
instructions. Inclusive entries overlap; do not add them.

| Actual call | Instructions | Whole journey |
|---|---:|---:|
| `HpirLlvmJit.Compile` | 1,558,101,288 | 87.15% |
| `HpirLlvmJit.Lookup` | 1,125,986,853 | 62.98% |
| `orc::SimpleCompiler::operator()` | 1,111,700,100 | 62.18% |
| `SelectionDAGISelLegacy::runOnMachineFunction` | 512,702,757 | 28.68% |
| Compact IR `HpirLlvmJit.Optimize` | 299,310,753 | 16.74% |
| `HpirLlvmJit.Parse` | 131,967,990 | 7.38% |

`SimpleCompiler` accounts for 98.7% of the lookup instruction budget. This
locates the residual inside codegen, rather than suggesting an unmeasured
large linker/setup overhead. Receipts: `instructions/set-base.{cg.gz,yes,no}`.

## Global codegen controls

The IR pipeline and its optimization target remain identical in every mode.
Only the execution target varies:

| Mode | Codegen level | Code model | Selector request |
|---|---:|---|---|
| base | 1 | JITDefault → x64 Large | default |
| small | 1 | Small | default |
| fast | 1 | Large | FastISel enabled |
| none | 0 | Large | default O0 policy |

The pinned X86 target chooses Large for JITDefault, whereas default JITLink
LLJIT construction normally chooses Small when unspecified. Therefore Small is
a real representation alternative, not a way to turn off optimization.
`LLVMSetTargetMachineFastISel` is copied into ORC's target builder in 22.1.8.
FastISel delegates unsupported operations to SelectionDAG internally.

A CLR-host phase probe retains five samples per configuration after a discarded
warmup; all compiled images execute their independent oracle. Median total
compilation CPU and resulting text size:

| Workload | base CPU / text | small CPU / text | fast CPU / text | none CPU / text |
|---|---:|---:|---:|---:|
| Set | 737.2 ms / 52,827 B | 732.4 / 51,219 | 602.2 / 53,620 | 315.1 / 94,087 |
| B+ | 3,234.8 ms / 224,635 B | 3,224.7 / 219,355 | 2,433.5 / 226,926 | 1,387.4 / 455,577 |

These are attribution measurements, not Native AOT release timing. Independent
phase medians are not additive. The release screen (`native-screen.json`,
three blocks) confirms FastISel cold CPU changes around −20.4% Set / −19.8% B+,
but long Signal cold CPU increases 9.0%.

The stronger 24-block Native AOT warm comparison (`native-warm24.json`) checks
whether a compilation shortcut merely moves cost into guest execution:

| Workload | A/A CPU | Small CPU | FastISel CPU |
|---|---:|---:|---:|
| Signal 8M | +1.21% | −2.30% | **+9.39%** |
| Process 1M | −0.78% | +0.46% | −0.44% |
| Set | +5.07% | +2.62% | +0.19% |
| B+ | +0.80% | −1.67% | +5.44% |

CodeGen0's Signal 8M warm CPU increase is 63.3% in the initial screen. It is not
a viable global setting. FastISel is also rejected globally. Small shrinks text
2–3% but does not reduce cold compilation CPU enough to justify a universal
cross-platform policy change here. Its Linux x64 far-symbol probe succeeds
across a 140 TB address gap; this is not Windows/ARM native acceptance.

### No supported per-function FastISel attribute

Pinned `SelectionDAGISel.cpp` changes the selector per function only when
`optnone` lowers the codegen optimization level, or when a `swiftasync` argument
requires disabling it. `TargetMachine::resetTargetOptions` reads floating-point
attributes, not a `fast-isel` attribute. `optnone` changes other machine passes;
`swiftasync` changes ABI semantics. Neither is a legitimate selector-only knob.
A mixed selector policy would need separate target machines/modules or a native
pass integration. There is no measured structural hot/cold rule supporting that
additional machinery in this investigation. Per-function native text sizes are
retained in `machine-code-sizes.json`; Signal's main function expands from
6,142 to 6,488 bytes under FastISel, and functions 6/7 from 696 to 759 bytes.

## Eager coarse partition counterfactual

A C++ probe uses the pinned upstream `IRPartitionLayer`, above the existing
initializer-helper layer, with deterministic instruction-budgeted lexical
chunks. Each extracted partition obtains an independent context through
upstream `cloneToNewContext`. One batch query requests every guest function and
waits until all symbols are ready. There are no guest-visible lazy stubs.

This compile-only probe uses the existing local 22.1.8 build (library SHA-256
`cc07db7c7193b354a5923a6ed8a8690503a364614622a93d009551afb22c3ab8`),
not the stripped release-sidecar receipt above. It optimizes actual emitted IR
with the same compact pipeline and CodeGen1/PIC/Large target, then measures
add-module through all-symbol readiness. It does not execute guest code; raw
host callback addresses embedded in captured IR belong to the emitting process.
Eight randomized blocks follow one discarded round.

| Workload / variant | Wall p50 | Paired wall change | CPU change | Object bytes change |
|---|---:|---:|---:|---:|
| Set, one module | 440.2 ms | — | — | — |
| Set, pool only | 499.9 | +15.04% | +15.03% | 0% |
| Set, 2 partitions | 298.6 | **−34.81%** | +14.66% | +1.53% |
| Set, 3 partitions | 207.5 | **−52.71%** | +13.72% | +2.68% |
| B+, one module | 2,060.2 | — | — | — |
| B+, pool only | 2,326.0 | +12.39% | +10.94% | 0% |
| B+, 2 partitions | 1,369.7 | **−33.69%** | +14.38% | +0.63% |
| B+, 3 partitions | 1,321.1 | **−37.11%** | +11.21% | +0.98% |

Receipts: `partition8.json`, `measure_partition.py`, `probes/partition-probe.cpp`.
Extra workers alone cannot parallelize one materialization. The pool-only
control also enables LLJIT's normal whole-module context clone and concurrent
compiler setup; the partition route calls the initializer layer's `emit`
directly after independent-context extraction. Its configured clone-on-add flag
does not cause another redundant clone in this route.

### Real CLI bridge acceptance

The isolated shared-library shim overrides only the three pinned C API entry
points for creation, add-IR-with-tracker and lookup. Other exports resolve from
its exact release-sidecar dependency. It preserves the passed ResourceTracker,
initializer layer and the existing all-ready publication boundary. A bounded
upstream `StdThreadPool` dispatcher supports waiting for all tasks on both
successful and failed batch lookup, before managed capture/callback owners can
be cleared. The derived layer is destroyed only after work is drained.

The first exact Native AOT Set guest execution succeeds. Detailed comparable
cold/warm results are retained in `bridge8.json`; this experiment has not changed
production sources or installed a new default bridge. Its broad provisional
partition rule is at least two functions per worker and at least 4,096 emitted
LLVM instructions; it contains no benchmark names.

## Upstream mechanisms and references

Pinned source findings are expanded in `upstream-mechanisms.md`. Source links:
[CompileUtils.cpp](https://github.com/llvm/llvm-project/blob/llvmorg-22.1.8/llvm/lib/ExecutionEngine/Orc/CompileUtils.cpp),
[IRPartitionLayer.cpp](https://github.com/llvm/llvm-project/blob/llvmorg-22.1.8/llvm/lib/ExecutionEngine/Orc/IRPartitionLayer.cpp),
[Core.cpp](https://github.com/llvm/llvm-project/blob/llvmorg-22.1.8/llvm/lib/ExecutionEngine/Orc/Core.cpp),
[LLJIT.cpp](https://github.com/llvm/llvm-project/blob/llvmorg-22.1.8/llvm/lib/ExecutionEngine/Orc/LLJIT.cpp),
[SelectionDAGISel.cpp](https://github.com/llvm/llvm-project/blob/llvmorg-22.1.8/llvm/lib/CodeGen/SelectionDAG/SelectionDAGISel.cpp),
[TargetMachine.cpp](https://github.com/llvm/llvm-project/blob/llvmorg-22.1.8/llvm/lib/Target/TargetMachine.cpp).
The [LLVM 2025 compile-latency talk](https://www.llvm.org/devmtg/2025-04/slides/technical_talk/engelke_faster.pdf)
provides broader compile-time research context; product decisions above come
from the exact workload experiments rather than its headline results.

## Retained product integration

The production bridge is `packaging/native/llvm_orc.cpp`, built **into the same
pinned LLVM shared library**, not installed as an interposer or extra runtime
DSO. Six versioned `LLVMMsyncOrcV1*` C exports cover capability/recipe, creation,
add-with-tracker, lookup and buffered telemetry. The original LLVM C exports
remain intact. An externally selected standard LLVM 22 library keeps its
ordinary module path; the bundled new manifest requires the complete bridge.
The native recipe string is the single authority for cache compatibility:

```
eager-coarse-v1;module-order;ir>=4096;functions>=2*workers;workers<=3
```

`HpirLlvmObjectCache` includes the actual recipe in identity, along with its
existing runtime/Core identities, target/features, middle-end pipeline and
CodeGen1. A standard LLVM library records `whole-module-v1`. Private experiments
used distinct cache namespaces; they did not add a product environment selector.

The retained execution structure is:

```
parse + compact function optimization (one original context)
                         |
              optimized IR-work admission
                 /                    \
       ordinary module             coarse module
       existing addIRModule        original-module-order regions
       inline dispatch             independent-context extraction
       first SimpleCompiler        bounded compiler/TM leases (<= 3)
                 \                    /
                   all entries ready
                         |
                 immutable publication

cache hit -> existing object insertion + inline linking -> publication
```

The first target machine is constructed as in ordinary LLJIT. Additional target
machines are created only when simultaneous compiler leases need them. No
machine is shared concurrently. Merely requesting a pool does not enable
LLJIT's normal whole-module context clone. Admission first checks work; ordinary
modules do not allocate an unused batch symbol set. Region selection walks the
existing module order directly, without rebuilding an ordinal map or sorting
names. This also avoids the exploratory lexical ordering that placed function
10 before function 2.

An important pinned-API detail was found in actual affinity-controlled
observation: `ThreadPoolStrategy::Limit` defaults to **false** even when a
requested thread count is supplied. The retained bridge explicitly sets it to
true; effective workers honor affinity and a one-worker process uses the
ordinary module path. The earlier CPU 8–10 performance cohorts had three
available workers, so this correction does not change their admission.

### Ownership, failure and observation

Pending IR symbols retain their originating ResourceTracker. A tracker removed
after add but before first lookup is recognized as defunct and discarded before
later compilation or cached-object lookup. A persistent upstream task group
waits for recursive materialization tasks on success and failure; native tasks
are quiescent before managed capture/callback owners are cleared. The derived
partition layer is destroyed only after tasks drain. Ordinary and cached-object
paths do not start compiler workers.

Native observation buffers actual decision, extraction, codegen, executor/queue
and all-ready intervals and their work counts, source symbols, object bytes and
outcomes. It replays on the managed caller after completion. Successful
recording-disabled paths do not collect native clocks or event records. Failure
and cancellation retain the minimal concrete owning operation/context. Native
errors retain their original LLVM causes; guest diagnostics keep existing stable
codes and ranges. Function-range telemetry is explicitly labelled as context,
not falsely presented as the exact failing instruction.

Managed capture/inspection callbacks attach to their owning materialization
span. `RuntimeTimeline` serializes observer and externally supplied span-ID
allocator callbacks, so a client may continue to use an ordinary `List.Add` and
counter allocator without adopting native compiler worker concurrency. This
lock exists only in an explicitly constructed timeline; the recording-disabled
execution path gains no observer lock.

The stable managed manifest is
`production/managed-final.sha256` in the artifact directory. Native source and
bundled-library hashes and exact packaging probes are in the variant's receipt
and `production/llvm-runtime-affinity-final.json`. Old 29c/74fd sidecars and source
snapshots are retained separately; new receipts are not made to describe old
bytes.

### Product Native AOT measurement

The narrow executable `266975378dca9392236e727652b84c453859b4006f4f3bb880fc6ee18555279a`
contains the LLVM integration over the exact 7d635 source freeze. Its ILC response
matches the original after normalizing build-directory paths. This frozen image
predates the observation-only serialized observer/allocator change; recording is
disabled in timings. Compare original 7d635, true A/A, the new executable with the
original sidecar (ordinary control), and the same new executable with the built-in
bridge. Eight randomized blocks, identical frozen bound bytes and independent
outputs, cache disabled:

| Workload | Original wall p50 | Parallel wall p50 | Paired wall change | CPU change | A/A wall |
|---|---:|---:|---:|---:|---:|
| Set | 723.8 ms | 458.3 ms | **−37.38%** | +2.06% | −0.47% |
| B+ | 2,889.5 ms | 1,845.1 ms | **−34.79%** | +10.46% | +3.37% |

The short Process 8K cold test is slower in both new-executable controls:
ordinary +11.09% wall and bridge +11.21%, versus +0.12% A/A. This observation does
not isolate a partitioning cost: the same new executable with the old sidecar
already contains it. It is retained rather than averaged away. The narrow-image
24-block warm data are also retained, including a Set increase. The root's
independent final same-executable provider comparison is more discriminating for
the shipped LLVM change: see
`unified-cohort-parallel-core/warm-provider.json` under latency-continuation.
Across 48 affinity-controlled blocks with authenticated object bytes unchanged,
Set is −0.78% CPU / −0.12% wall (A/A +1.03% / +1.31%), and B+ is +1.02% / +1.75%
(A/A +3.68% / +2.68%). These do not establish a warm-provider regression. Do not
merge different executables, affinity/GC conditions or receipt generations into
one headline warm statistic.

A separate 120-permutation cross-load experiment tests the exact same
partitioned object bytes with ordinary LLJIT and the bridge. On the original
provider, Set's three-object CPU delta is +1.88% versus +1.71% A/A; B+ is −0.32%
versus −1.70% A/A. Thus there is no evidence requiring a cache-merging framework.
The early interposer's extra DSO/session configuration cost was a separate
variable and is not the shipped architecture.

### Acceptance receipts

The actual bundled bridge passes ordinary/coarse native execution, all five
phase kinds, original symbol/work/byte accounting, real timestamps, replay
clearing, recording-disabled behavior, cancellation between add and lookup,
parallel missing-symbol failure with concrete cause, and later reuse. Native
source/receipts and fully typed reproducer are in `production/native-bridge/`.
The C# integration additionally passes cancellation -> cached-object recovery,
cancellation -> fresh compilation, failed parallel materialization -> fresh
compilation, full collection after callback quiescence, width/alias/roots/host
failure checks, and 219 FutureLift operation/carrier combinations. A real missing
child preserves byte-identical E0300 at `failure.msync:1:21` and then a valid child
recovers. The source/object/bound/staged/detached 13-type exact oracle is retained
for the bridge; final image-specific receipts are stored separately from the
exploratory interposer receipts.

### Final scope and resource controls

Final affinity receipts (`production/native-bridge/affinity-{1,2,3}.json`) execute
actual native code and observe effective worker counts 1/2/3. The same six-function,
4,200-volatile-load module selects ordinary `single-worker` on one CPU and coarse
partitions on two/three, then passes cancel/remove/reuse and failure/recovery.
The final `664b8115…` Native AOT CLI plus `ec225e8e…` Debian sidecar repeats all
13 typed source/object/bound/staged/detached exact-oracle and logical-flow gates
at 128 operations. Its real missing-child failure and subsequent valid-child
recovery preserve E0300 and the original source/range exactly.

`production/memory-final.json` measures cold peak RSS using per-child `wait4`,
not a cumulative parent high-water mark. Three alternating pairs, one executable,
cache off, CPUs 8–10, all independent outputs checked:

| Workload | Ordinary median peak RSS | Parallel median peak RSS | Paired increase |
|---|---:|---:|---:|
| Set | 93,636 KiB | 106,856 KiB | +14.19% |
| B+ | 122,988 KiB | 156,336 KiB | +27.12% |

The extra contexts/target machines exchange memory and CPU for lower cold wall
latency. These are whole-process peak measurements, not steady-state allocation
claims.

Long Native AOT controls are in `production/long-final-{warm,single}12.json`.
The three-core cohort records Process 1M +0.52% wall (A/A −1.07%) and Signal 8M
+3.27% (A/A −3.92%). Priming on three cores and timing on one records Process
+3.03% (A/A +4.60%) and Signal +6.76% (A/A +3.64%). These samples are not described
as universal warm parity or a speedup. Crucially, Signal generates **one ordinary
object**, not partitions, in all three provider/executable controls. The complete
25,040-byte objects are identical with SHA-256
`7ba9d55ac2123f1583dbf9b9488589b1a4151bf748d2c72a36521db12912aef1`;
text SHA-256 is `9c5a88b993200aa09772ec303e8bb38e2634f904c35ddedd98b871ae19186a2e`.
Thus this timing movement does not reveal a degraded instruction selector or
partitioned Signal body. The outside-generated-code latency/layout contribution
is not causally resolved here, and no named-workload exclusion was added.

A diagnostic Callgrind attempt first cold-missed because Valgrind exposes a
different CPU-feature identity. Its cold profiles are retained under
`production/instructions/`; they are not labelled as warm cache-hit evidence.
The original timed hardware-cache entries remain intact. Always prime a
profiler-specific cache namespace before treating a profile as warmed execution.

The subsequent **actual ARM64 Native AOT product** gate is separate and stronger
than the standalone ABI probe: ELF `de11b33eab80…` executes the independent B+
oracle with real overlapping coarse materialization, then a fresh process uses
link-only cache replay. A real failure preserves E0300 at the original 392..407
range and a valid retry recovers. Target OpenSSL 3.5.9 permits genuine HMAC cache
authentication; SHA/cache checks were not bypassed. The receipt is
`artifacts/benchmarks/latency-continuation/combined-scratch-editor/arm64/parallel-jit.json`.
The root's [platform gate note](hpir-platform-gate.md) owns the full product
context. This emulated functional gate is not physical ARM performance or a
bundled release-archive audit.

## Remaining work: existing-profile decomposition

An offline re-reading of the preserved production Callgrind exports gives a
more useful distinction than treating every cost below `Lookup` as a selector
or every execution cost as an ORC helper. No new benchmark was run for this
decomposition. The production profiles below are the documented **cold misses
under Valgrind's distinct CPU identity**, not warm-cache profiles.

### Cold CPU work after introducing coarse materialization

| Inclusive owner | Ordinary Ir | Coarse Ir | Interpretation |
|---|---:|---:|---|
| Whole launch | 1,807,810,922 | 1,982,265,313 | +9.65% simulated work; not elapsed time or the release CPU delta. |
| `SimpleCompiler::operator()` | 1,112,197,123 | 1,125,677,115 | +1.21%; parallelism retains almost all native codegen work. |
| `SelectionDAGISelLegacy::runOnMachineFunction` | 513,035,008 | 513,862,851 | +0.16%; includes DAG construction/combine/legalization/emission, not just opcode matching. |
| `SelectionDAG::Combine` | 210,456,889 | 212,115,739 | Nested inside selector work: 41.02% of the ordinary selector's inclusive Ir, 18.92% of ordinary codegen. |
| `MachineSchedulerImpl::run` | 100,730,639 | 101,804,117 | Ordinary whole-launch share 5.57%, or 9.06% of codegen. |
| `SelectionDAGISel::DoInstructionSelection` | 84,944,525 | 86,504,739 | Ordinary whole-launch share 4.70%; substantially smaller than the full selector wrapper. |
| `cloneToNewContext` | absent from ordinary path | 153,391,081 | Coarse whole-launch share **7.74%**, a concrete new overhead owner. |

Rows are inclusive and overlap; do not sum them. In particular, Combine and
DoInstructionSelection are inside the selector, and the selector/scheduler are
inside SimpleCompiler. The main-thread managed `HpirLlvmJit.Compile` inclusive
count falls from 1,558.60M to 433.25M because coarse native work moves to worker
threads; this is **not** elimination of 1,125M instructions. Whole-program and
native worker owners must be used for that comparison.

The 153.39M clone count is numerically 87.93% of the 174.45M whole-launch
instruction increase; this is an accounting observation, not a proof that
removing cloning recovers that fraction of wall time. The raw coarse profile
contains exactly **three** calls each to `cloneToNewContext` and `CloneModule`.
Its descendants include `CloneModule` 43.73M, `parseBitcodeFile` 49.47M and
`BitcodeWriter::writeModule` 31.00M inclusive Ir. These are parts of the clone
cost, not extra additive owners.

The mechanism is explicit in pinned LLVM
[`ThreadSafeModule.cpp`](https://github.com/llvm/llvm-project/blob/llvmorg-22.1.8/llvm/lib/ExecutionEngine/Orc/ThreadSafeModule.cpp):
clone selected definitions in the source context, serialize the temporary
module as bitcode, then parse it into the new context. Independent-context
extraction is therefore real reconstruction work, rather than a cheap module
ownership move. Source-context extraction is serialized even though already
extracted codegen can overlap it.

The narrowest structural counterfactual is **transferring the final residual
module instead of cloning it again**. If the selected final region covers
every remaining definition, `IRPartitionLayer`'s supported nullopt/whole-module
path can emit the existing residual TSM. Earlier regions already own separate
contexts, so that last source context need not be cloned for concurrency. The
coverage condition must include remaining globals/aliases and unrequested
definitions, not merely the requested function count; otherwise it can change
which code is emitted. Retain the same tracker, all-ready publication,
module-order recipe and observable extraction/transfer distinction. This is a
candidate, not a measured improvement. Its missing discriminant is the last
region's clone cost and critical-path overlap on the actual module: aggregate
153.39M cannot establish a one-third saving or its wall-time benefit.

Directly emitting independent modules could remove more reconstruction, but
changes the parse/optimization/partition boundary and is substantially broader.
Neither alternative justifies returning to globally rejected FastISel,
CodeGen0, per-workload selector exceptions or first-call laziness. Existing
profiles do not identify a safe removable CodeGen1 pass or a particular emitted
IR pattern responsible for DAG combine work; a function/IR-shape-level
discriminant is still missing before claiming a selector-quality-preserving
CPU optimization.

### Warm execution remains a separate question

The same cold profiles do contain a distinct executed-guest interval:
`HpirExecutor.Execute` is 153.25M ordinary versus 153.05M coarse Ir. Within it,
`InvokeImport` is 78.56M versus 78.42M and `InvokeTextInput` 60.23M versus 60.10M.
The latter is 39.30% of the ordinary executed interval; it is nested inside the
import path. This identifies substantial actual host-input service work for
this exact artifact, not new ORC materialization or a generic container helper.
It also does not establish a warm whole-process percentage. Anonymous generated
code addresses in these exports are not sufficient to assign individual HPIR
functions or operations.

There is still no correctly primed warm-cache Callgrind profile in this retained
materialization set. Thus the small measured warm Set increase cannot honestly
be assigned to frame dispatch, helper callbacks, code layout, object linking or
the collector from these profiles. Signal's byte-identical ordinary object
likewise excludes a changed guest body as an explanation, without identifying
the outside-body owner. The missing discriminant is a profiler-specific
cache-hit execution profile with verified absence of emit/optimize/codegen and
an independently checked output, separating guest addresses, runtime helpers,
startup and link-only work. The separate current sparse-heap profile uses its
own route/image; its Trace/Mark/IndexObjects fractions are not warm-ORC
percentages and must not be transplanted here.

Exact profile receipts:
`artifacts/benchmarks/jit-materialize-20261201/production/instructions/set-{ordinary,coarse}.{inclusive.txt,cg.gz}`.
