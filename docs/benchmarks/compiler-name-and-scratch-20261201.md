# LLVM names and demand-owned optimizer scratch

This refinement compares the `44068d73` Native AOT image
`3abf3d05a88b9fb34d4461245f8a166b615d663f7549d58dd6f4108a9581fc8b`
with the integrated image
`b4d14737f9db870caa8a4550c15b1091c8e76e34f85a4d56e32a4b02e0e15c5a`.
The [bottleneck refresh](current-bottlenecks-44068d73.md) identified repeated
InstCombine work and SROA/SimplifyCFG allocation. Rather than disabling passes,
this change removes name-representation conversions shared by the transformations
and defers scratch until the existing algorithm has a possible candidate.
Raw immutable checkpoints, Callgrind receipts, timing pairs and acceptance logs
are in `artifacts/benchmarks/mature-jit/compiler-replay/`.

## Exact optimizer replay

Both executables consume the *same* lowered LLVM checkpoint. The `optimize`
command performs the middle end and emits a checkpoint; all corresponding
outputs are byte-identical. Timing disables recording, alternates nine fresh
process pairs and pins both to logical CPU 6. Callgrind is a separate run,
with collection enabled only inside `OptimizeLlvmCore`, excluding process
startup and checkpoint decoding/encoding.

| Workload | Middle-end instructions, before → after | Change | Paired child CPU / wall median |
| --- | ---: | ---: | ---: |
| Set deduplication | 164,564,081 → 159,552,907 | −3.05% | −2.81% / −3.47% |
| B+ inventory | 704,918,123 → 702,197,706 | −0.386% | −0.13% / −0.58% |

These are compiler-stage results, not full source-to-output application
speedups. The shared host had substantial noise: individual paired CPU
changes ranged from −13.6% to +31.3% for Set, and −18.6% to +10.1% for B+.
Consequently the deterministic instruction reduction and exact emitted
artifacts provide stronger evidence than the short elapsed-time cohort.
A first managed snapshot (before splitting the no-candidate helpers away from
captured-local methods) gave mixed latency: Set +23.21%, B+ −12.20% in five
alternating fresh-process pairs, despite lower allocated bytes. Those raw
receipts are preserved, not pooled into the Native AOT result. The final
production image includes the helper separation.

A recording-disabled managed probe decoded each immutable checkpoint outside
the measured interval and used `GC.GetAllocatedBytesForCurrentThread` around
optimization, after two warmups with tiering disabled. Final median allocation
was 13,947,720 → 13,274,944 bytes for Set (−4.82%) and
68,704,568 → 66,136,312 bytes for B+ (−3.74%). This is compiler-thread
allocation, not peak resident memory; GC generation counts and raw samples
are retained. It does not erase the mixed managed latency observation above.

A minimal causal replay, from the repository root:

```sh
for lane in base candidate; do
  case "$lane" in
    base) image=artifacts/benchmarks/deep-optimization/candidate/msync ;;
    candidate) image=artifacts/benchmarks/mature-jit/candidate/msync ;;
  esac
  taskset -c 6 valgrind --tool=callgrind --collect-atstart=no \
    '--toggle-collect=*OptimizeLlvmCore*' \
    --callgrind-out-file=.temp/set-$lane.out \
    "$image" --no-config --no-telemetry optimize \
    artifacts/benchmarks/mature-jit/compiler-replay/set-dedup/lower.mllvm \
    -o .temp/set-$lane.mllvm
done
cmp .temp/set-base.mllvm .temp/set-candidate.mllvm
```

## Representation: names remain byte identities

`LlvmValueSymbolTable` previously hex-encoded a byte name for every dictionary
lookup, insertion, collision attempt and removal. `LlvmValue.Name` separately
decoded UTF-8 on each read. Neither conversion belongs to symbol identity:
invalid UTF-8 names can have identical display strings but distinct byte keys.

The table now owns the existing `LlvmValueName.Key` bytes directly, with byte
sequence equality and hashing. .NET's
[alternate dictionary lookup](https://learn.microsoft.com/en-us/dotnet/api/system.collections.generic.dictionary-2.getalternatelookup?view=net-10.0)
accepts a `ReadOnlySpan<byte>` probe through `IAlternateEqualityComparer`, so
lookup does not allocate or copy a key. The
[runtime implementation](https://github.com/dotnet/runtime/blob/main/src/libraries/System.Private.CoreLib/src/System/Collections/Generic/Dictionary.cs)
retains the normal dictionary collision and capacity behavior. Only successful
new symbol entries own a byte copy. Collision suffixes use bounded stack
scratch for ordinary names and heap scratch for long names; unsigned decimal
formatting preserves counter progression, byte truncation and NVPTX's no-dot
spelling. A collision loser no longer allocates a doomed name entry.

Decoded display text is cached on the immutable name entry, not on the value:
rename replaces the entry; `TakeName` transfers it; cross-function reinsertion
resolves collisions through the same unique-name path. This avoids separate
invalidation state and preserves alias/name ownership. The trade-off is one
nullable reference per entry and retaining the first decoded string until
that entry dies. No cache outlives its entry or LLVM context.

In the exact Set replay, inclusive `CreateValueName` work fell from 1,959,518
to 1,044,561 instructions, `MakeUniqueName` from 1,559,037 to 822,390;
`Convert.ToHexString` contributed 2,507,819 instructions before and none after.
These inclusive costs overlap and must not be summed as an independent saving.
A separate detailed Set recording observed 768 table-created entries,
4,891 owned bytes, 583 initial collisions, 672 suffix attempts and 89
reinsertion collisions. It recorded 719 UTF-8 decodes and 27,445 cached display
reads; those reads include observer context formatting, not only off-trace
compiler work.

## Necessary-candidate admission, not transformation opt-outs

* **SROA presplitting:** without any splittable slice the existing candidate
  loop cannot produce a load/store candidate. A short read-only scan returns
  before allocating four scratch collections and the partition dictionaries.
  Once any splittable slice exists, the full original presplit algorithm runs.
* **SROA vector promotion:** initial candidates can only arise from a
  full-partition fixed-vector load/store. All derived candidates originate
  from that initial list. If none exists, the list and two ordered type sets
  are unnecessary; otherwise the original selection/conflict algorithm runs.
* **SimplifyCFG common sinking:** fewer than two unconditional predecessor
  edges cannot produce common code. Preserve predecessor order, multiplicity
  and the flag for other predecessors, but create the predecessor list,
  sinker and PHI scratch only at the second qualifying edge. A cursor already
  replaces its row when advancing, so accepted candidate rows can retain it
  without cloning; row advancement uses a direct array loop.

The SROA full paths are separate methods so C# captured-local display classes
are not created before the no-candidate return. The no-recorder path does not
construct metric dictionaries. In one final detailed Set replay, 182 presplit
queries skipped scratch after examining 637 unsplittable slices; all 186 vector
queries rejected the absent initial candidate without scratch. SimplifyCFG
made 683 common-sink queries: 618 deferred scratch and 65 created it.

## Work telemetry and acceptance

Scoped, context-local name observation is installed by source LLVM lowering,
optimization and HPIR selection, restoring the previous observer on disposal.
There is no ambient global sink. `CompilationTrace.AddMetric` accumulates
actual operations on the owning span; existing `Metric` replacement semantics
are unchanged. `llvm.names.*` distinguishes insertion-created entries/owned
bytes, collisions, suffix attempts/truncations, reinsertion, removal and
UTF-8 decode/cache hits. Direct detached name construction is not counted as
a table insertion. SROA adds concrete admission reasons and scratch creation;
SimplifyCFG adds scratch creation/defer and unconditional predecessor counts.
SROA metrics on nested split/partition rows are cumulative snapshots: aggregate
the final `optimizer.pass.llvm-sroa` rows, not every nested row.

Acceptance against the final frozen managed assemblies passed:

* 13 raw-byte name/observer ownership checks, covering invalid UTF-8 identity,
  caller buffer mutation, name transfer, rename, cross-function reinsertion,
  byte truncation, skipped counters, NVPTX and long-name heap scratch;
* 12 SimplifyCFG properties, including exact no/one-predecessor admission,
  plus four common-sink pointer-ABI source fixtures through portable and bound
  HPIR execution;
* SROA overlapping-copy partitions (3), driver (2), aggregate/speculation (6),
  layout (26) and rewrite (8) properties, including positive transformation
  paths rather than only no-candidate checks;
* complete Set and B+ checkpoint-to-optimized-HPIR output byte equality.

The product-native selectors are `name-storage-test` and `common-sink-test`
in `tests/HpirPipeline`. The focused probe used frozen assemblies to avoid
concurrent product `obj`/`bin` interference; acceptance logs accompany the
receipts. No language semantics, ABI, artifact formats, optimization flags or
failure/diagnostic contracts changed.
