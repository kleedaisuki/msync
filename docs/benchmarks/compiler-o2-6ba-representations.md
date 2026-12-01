# O2 read-only query representations after 6ba

The exact Linux x64 Native AOT control is
`6ba068bec4ecc0b0ba24d2496d0c3dba2c26dd1eaa3fe5152ae7c23640a060bd`.
The measured crosscuts image is
`4a7c38e0418e27cf096afe8948038def6045628ac6f660a33cbd287a3c55fc9b`.
This comparison continues the [earlier five-path reduction](compiler-instcombine-work-20261201.md),
not the preceding REPL project. Raw checkpoints, typed runners, complete timing
samples, exact output and profiles are in `artifacts/benchmarks/compiler-o2-6ba/`.

## Correct comparison boundary

The new immutable checkpoints are freshly lowered with 6ba's embedded standard
library from standard-scale, seed-17 Set and B+ source. The earlier Set
checkpoint predates the direct Set snapshot implementation; its 150.6M optimizer
instruction result is not this workload's current baseline. Each optimizer
replay reads the same frozen lowered checkpoint on both images. Complete source
compilation is measured separately.

Timing disables recording. Callgrind runs separately, enabling collection only
inside `OptimizeLlvmCore`, excluding initialization and checkpoint decoding and
encoding. Both final middle-end checkpoints are byte-identical. Every source
compilation in each timing cell emits the same `.mso` bytes on both images.
Each executable then runs its own freshly produced object on frozen stdin;
all four Set/B+ executions exactly match the independent corpus stdout oracle.

| Workload | Whole optimizer instructions, control → crosscuts | Change | Managed optimizer allocation |
| --- | ---: | ---: | ---: |
| Set | 125,100,807 → 117,752,982 | −5.87% | 11,219,728 → 10,016,104 B (−10.73%) |
| B+ | 664,634,309 → 608,939,180 | −8.38% | 59,299,784 → 50,664,784 B (−14.56%) |

The allocation probe decodes outside the interval, warms twice, disables tiering
and records three inner optimizer samples. Its first unpaired Set elapsed-time
run was slower despite lower allocation; that observation is not hidden or
used as a Native speedup claim. Native timing below and exact stage instruction
counts are the relevant independent controls.

## Actual command latency

Both Native images run on CPU 6 in alternating fresh-process pairs. The initial
cohort has eleven pairs after one warmup. Its short Set optimizer command is
near parity, so a separate Set-only repeat uses 31 pairs after three warmups.
The cohorts remain separate and no slow sample is discarded.

| Journey | Paired child CPU median | Paired wall median | Cohort |
| --- | ---: | ---: | --- |
| Set, checkpoint optimize | −0.34% | +0.62% | Initial 11 pairs |
| Set, complete source compile | −3.84% | −0.23% | Initial 11 pairs |
| Set, checkpoint optimize | −3.70% | −3.63% | Separate 31-pair repeat |
| Set, complete source compile | −2.92% | −4.11% | Separate 31-pair repeat |
| B+, checkpoint optimize | −6.70% | −6.69% | Initial 11 pairs |
| B+, complete source compile | −5.78% | −3.23% | Initial 11 pairs |

These are compiler journeys, not bound application execution or a pooled score
for the full benchmark suite. Other team work was present on separate CPUs;
raw CPU and wall observations, image/input hashes and emitted bytes remain
available.

## The removed work

### Shared instruction simplification

The normal instruction entry used an operand array even when its existing
simplifier only read one operand or returned null. GEP then allocated a second
array for the operand tail. It now supplies a readonly indexed instruction view
to the same shared dispatch and a readonly tail view to GEP. Constrained generic
helpers avoid boxing those views. Explicit replacement-operand queries still
read their supplied snapshot; a normal query after an actual mutation reads the
new instruction slots. No result or proof is retained between queries.

The constant fallback first establishes that every operand is constant before
creating its required array. Its original folding, poison-refinement and
`dropFlags` behavior remains. All admitted intrinsic/vector/aggregate folds
still execute; nonconstant rejected candidates avoid scratch.

Native `SimplifyInstruction` inclusive work drops 6.79 → 3.31M instructions on
Set and 25.44 → 9.04M on B+. These totals include child work and are not additive
to the whole-optimizer saving.

### Parameter-attribute reads

`LlvmParameterAttributes` is a 184-byte readonly value. Boolean and returned-arg
queries previously manufactured/copied that value for every absent parameter
entry. They now read the authoritative private dictionary through an immediate
readonly reference, and an absent dictionary rejects the whole returned-argument
scan. Public `GetParamAttributes` still returns the same value snapshot.

The reference never crosses a mutation or escapes the lookup, following the
[platform reference-lifetime contract](https://learn.microsoft.com/en-us/dotnet/api/system.runtime.interopservices.collectionsmarshal.getvaluerefornullref?view=net-10.0). There is no
returned-index cache and no new invalidation state: mutation, removal, cloning,
callee replacement and variadic call-count bounds remain live reads. Own-call
attributes retain priority over declarations; the lowest matching index retains
priority within each map. Payload-presence semantics (including present zero
values), Assume's implicit NoUndef, and operand-bundle masking of inherited
memory attributes are unchanged.

Native `GetReturnedArgOperand` falls 282,964 → 27,895 instructions on Set and
1,663,443 → 203,546 on B+. New scoped `llvm.attributes.parameter.*` and
`llvm.attributes.returned.*` metrics distinguish queries, absent maps, misses,
present entries and actual scanned slots.

### Use and predecessor traversal

The [CFG traversal refinement](compiler-o2-6ba-cfg-traversal.md) provides one
internal value-enumerator representation of the intrusive use list. Public
`Uses`, `Users` and `Predecessors` keep their `IEnumerable` contracts. Hot
read-only owners consume value ranges rather than generator/interface layers.
The bounded nonzero proof likewise retains the original use order and 20-use
cutoff without allocating an enumerator.

This is not a predecessor cache. It preserves delayed first-head lookup, edge
multiplicity, yield-time parent identity and reading the current use's `Next`
only when iteration resumes—even if the caller has rebound that use into a
different list. Public `Uses` deliberately retains its original simplest
iterator: an attempted unified wrapper was measured at +16 B/enumeration and
reverted. The final implementation keeps public Uses at 48 B/enumeration,
reduces Users from 96 to 64 B, and public Predecessors from 104 to 72 B;
internal traversal measures zero allocation. Final wrapper corrections after
the early crosscuts source snapshot preserve all results and further reduce
state; their precise public-allocation controls remain separate from this
Native timing image.

## Attribution and acceptance

The global optimizer reduction is the appropriate work denominator. In the Set
pair the outer InstCombine inclusive count rises even though the entire
optimizer falls: a CLR collection is triggered at a different allocation site.
Do not turn this into a claim that every pass span got faster. B+'s outer
InstCombine changes 96.03 → 83.04M instructions. Earlier diagnostics attributed
24%/36% of optimizer *recorded time* to InstCombine; those are not interchangeable
with telemetry-off instruction shares.

Actual work counters cover normal operand views, constant-operand checks and
scratch admission; attribute lookups and real returned-slot scans; and owner
predecessor traversal, yielded edges, exhaustion and short circuit. A separate
B+ recording attributes 10,818 normal operand views and 3,424 nonconstant
scratch rejections to EarlyCSE. Those are shared-simplifier gains, not fictitious
InstCombine visitor events. Returned-argument queries instead belong to the
actual InstCombine visit spans (4,284 own/declaration queries). The owner-count
JSON preserves nested analysis snapshots separately so they are not summed as
independent work. No
recording-disabled path creates a metric dictionary or a per-query stopwatch.

Focused acceptance includes replacement-vs-normal GEP/call/aggregate/vector
results, post-query mutations and both admitted constant folding and rejected
nonconstant candidates. The existing GEP, InstCombine driver, floating intrinsic
and call-memory-effect controls pass. Attribute properties check the complete
payload predicates, precedence, live mutation, callee changes, clone isolation
and public value snapshots. Traversal properties compare the old/public and
new/value routes across duplicate switch edges, deletion/rebinding during
enumeration and exhaustion/disposal; existing static and dynamic dominator
mutation comparisons also pass. The decisive user-facing checks are the exact
checkpoint/source emissions and independently expected real Set/B+ executions,
not the property-test count.

## Final integrated native acceptance

The final coherent image
`55ca8f9fad8e29f18175ec31169749fd6763224fd1e30a612b805cb923b66c7b`
contains the corrected public wrappers. No additional performance cohort is
attributed to this image. Both authoritative Set/B+ checkpoint optimizations,
checkpoint-to-HPIR code generation, and complete source compilations emit
byte-identical results against the 6ba control. Both newly emitted objects execute
with exact independently expected stdout, empty stderr and exit zero. Receipts
and final objects are in `final-next/` beside the original timing evidence.

The first manual full-source equality command used a relative source pathname
where the timed control had used an absolute pathname. Disassembly correctly
retained those different originating source identities; the physical code,
roots and borrows were otherwise unchanged. Repeating with identical absolute
spelling gives full byte equality. This was a probe mismatch, not a producer
failure, and no source metadata was stripped or normalized to conceal it.
