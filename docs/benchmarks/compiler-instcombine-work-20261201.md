# InstCombine: remove representation work, retain every transformation

## Follow-up on the combined Native AOT image

The new comparison changes only InstCombine and the dominating-condition
nonzero lookup. Control `664b81158bde…`; exact candidate
`4c02367d979d52ced0eec1c52f247abf06cfbe2712706ec26b8da62185338c28`.
Same build knobs, standard Set/B+ sources, and independently frozen lowered
checkpoints. Each image emitted identical optimized checkpoint and MSO bytes;
the candidate's source and detached MSO use the independent real-stdin stdout
oracles. The old diagnostic and its trace retain E0203, source offset 4 and
length 4, the original excerpt, and the same error completion. Fixing the
input recompiles and the emitted object prints 42.

- InstCombine's diagnostic visit no longer clones its cumulatively growing
  counter dictionary and rehashes every key on each instruction. It copies
  entries into a work-owned reusable array, compares key identity and value in
  order, and builds only the actual deltas. A key/order mismatch uses a keyed
  comparison, so the public dictionary contract does not need to promise a
  specific iteration order. Neither the array nor an emitted metrics map is
  shared across functions. Recording-off does not create the array or capture
  any entries.
- Worklist preparation checks predecessor use edges through the existing
  allocation-free range. In the all-reachable case it tracks only actually
  rejected blocks and need not hash every admitted block. On incomplete
  RPO it starts with the function membership and subtracts admitted blocks.
  Cleanup retains original function block order. The remaining predecessor,
  dead-edge and dominance decisions and rewrite sequence are the same.
- One work-owned operand scratch list replaces per-erasure arrays. It keeps
  notifications after unlinking and in original operand order (including
  duplicate occurrences) and releases its references before the next erase.
  Real Set/B+ passes report 29/104 buffer growth operations.
- The nonzero query dispatches each bounded use by its opcode, tests the
  pointer address-space once, and normalizes a comparison once for both
  polarities; no proof result is cached or dropped. Direct memory,
  division, reversed comparison and truncation checks run in the current
  HPIR pipeline test runner.

The exact diagnostic replay compares every existing filter-relevant metric,
source and function attribute, status, and pass/visit sequence. **All 17,461
instruction visits** match (2,809 Set; 14,652 B+). The complete InstCombine
phase instrumentation allocates **18.42 → 11.24 MB** in Set and
**104.02 → 59.85 MB** in B+ (−39.0% / −42.5%). These are allocated bytes
across the pass, not RSS. New predecessor, buffer and proof counters are
attributed in the owning spans. No recording detail is turned off.

| Native AOT workload | Paired CPU / wall change | Interpretation |
|---|---:|---|
| Set source, 21 pairs, recording off | −1.05% / −0.98% | Near parity |
| B+ source, initial 21 pairs, recording off | +3.17% / +3.39% | Initial mixed result |
| B+ source, independent 31 pairs, recording off | −3.84% / −3.80% | Initial slowdown did not reproduce |
| Set / B+ checkpoint, 21 pairs, recording off | −1.72% / +0.31%; −0.13% / −0.43% | Near parity |
| Set diagnostics, initial nine pairs | +6.86% / +6.91% | Initial slow result retained |
| Set diagnostics, independent 31 pairs | −2.18% / −2.83% | Initial slowdown did not reproduce |
| B+ diagnostics, nine pairs | −4.85% / −3.82% | Separate, smaller cohort |

Recording-off Callgrind shows Set whole source 451.22M → 450.22M, B+
1,867.66M → 1,865.56M instruction reads. InstCombine's inclusive reads fall
15.70M → 15.12M and 102.28M → 78.86M respectively, but the B+ location of
managed GC differs; the inclusive reduction is not an end-to-end speed claim.
This change's clearest impact is the diagnostic allocation reduction and
retention of exact proof/rewrite observations. Reproducers, images, independent
cohorts, normalized equivalence, and raw profiles are in
`artifacts/benchmarks/instcombine-retained-scratch/`.

## Earlier representation work

This continuation targets the remaining source-compilation bottleneck after
[name and scratch ownership](compiler-name-and-scratch-20261201.md). The exact
Linux x64 Native AOT control is R4
`00b742da5eb1653eb2d93175a41d27b7e3a6e4f16f1a50a7808f9feed6c504f0`;
the candidate is R5
`1aa164c680739d56a575ed6d6ca32e131d332ba325a84bb84109a3d6b7ce25ab`.
Artifacts and reproducible typed runners are under
`artifacts/benchmarks/cache-continuation/compiler/`.

## Result at the compiler and application boundaries

Each exact optimizer replay consumes one immutable lowered LLVM checkpoint.
Separate Callgrind runs enable recording only inside `OptimizeLlvmCore`, with
product telemetry disabled. Both final middle-end checkpoints are byte-identical.
The same checkpoint-to-HPIR journey also produces byte-identical `.mso` files.

| Workload | Whole middle end, instructions | Change | InstCombine, inclusive instructions | Change |
| --- | ---: | ---: | ---: | ---: |
| Set deduplication | 159,782,928 → 150,605,237 | −5.74% | 23,740,420 → 18,111,524 | −23.71% |
| B+ inventory | 700,335,531 → 662,154,172 | −5.45% | 115,946,328 → 88,496,364 | −23.67% |

Recording-disabled native timings pin both images to CPU 6, alternate eleven
fresh-process pairs after one warmup, and separately exercise full source
compilation and checkpoint optimization. The source fixtures are standard
scale, seed 17. All timed emissions match byte for byte within their cell.

| Journey | Paired child CPU median | Paired wall median |
| --- | ---: | ---: |
| Set, full source compile | −6.77% | −6.79% |
| B+, full source compile | −4.49% | −4.52% |
| Set, checkpoint optimize, initial cohort | +4.44% | −1.18% |
| Set, checkpoint optimize, 31-pair repeat | −4.37% | −3.99% |
| B+, checkpoint optimize | −7.72% | −7.79% |

The initial short Set checkpoint cohort has mixed direction and is retained
rather than discarded. A separate 31-pair repeat after three warmups resolves
the direction to −4.37% CPU / −3.99% wall. The two cohorts are not pooled; raw
individual pairs and marginal medians are retained separately. The stage-gated
instruction result excludes startup and decoding. The initial managed timing cohort is also mixed
(Set paired median −14.90%, B+ +3.36%) and is not substituted for native timing.

The independent application oracle was checked, not inferred from equal
artifacts: each native executable runs its own newly compiled Set and B+
portable object on frozen stdin and matches the corpus `expected.utf8` exactly.
Three additional source journeys exercise captured mutable aliases, ordinary
calls and branch-selected object owners through portable serialization, binding,
serialization again, and actual HPIR execution with independently specified
results 77, 71 and 9.

A separate recording-disabled managed probe decodes outside the interval and
measures compiler-thread allocation after two warmups with tiering disabled:

| Workload | Allocated bytes, median | Change |
| --- | ---: | ---: |
| Set | 13,274,944 → 11,816,448 | −10.99% |
| B+ | 66,136,312 → 59,303,392 | −10.33% |

These are allocated bytes, not retained heap or peak RSS. GC generation counts
and raw samples accompany the measurements.

## Five measured paths and their mechanism

1. **GEP indices and simplification.** The public `Indices` enumeration and
   static helper signatures remain intact. Constant/zero predicates now read
   the existing operand slots directly. An internal readonly indexed view lets
   InstCombine and the shared GEP simplifier consume the same operands without
   creating a Range, delegate, Select iterator and array per visit. Constrained
   generic helpers keep that view unboxed. Zero/poison/scalable-index facts are
   collected in one read-only walk, and the final indexed type is computed only
   when a negated-pointer pattern actually needs it. Real intrinsic/constant
   folding and builder rewrite paths still materialize the required owned
   arrays. No predicate result is cached across mutation. Native GEP visitor
   work falls 6,539,320 → 4,228,561 instructions on Set and
   28,151,717 → 17,695,445 on B+.
2. **InstCombine driver traversal.** Sink destination selection and user
   queueing walk the existing intrusive use chain in the original encounter
   order. Preparation walks fixed operand slots. Erasure still snapshots all
   operand identities *before* unlinking, erases, then notifies decrements in
   the original order; only LINQ's intermediate objects disappear. Queue
   uniqueness, duplicate-use visits and LIFO/deferred scheduling are unchanged.
   Sink destination work falls 1,291,634 → 577,629 and
   6,194,894 → 2,664,074 instructions respectively.
3. **Call simplifier arguments.** A read-only indexed argument view replaces
   the unconditional argument-array snapshot. The existing dispatch still
   handles musttail, undefined/null callees and actual intrinsic folding in the
   same order. Only admitted intrinsic simplification creates an argument
   array. Ordinary library-unavailable constant-argument bookkeeping scans
   only when recording is enabled, since its only result is a metric. The
   common `VisitCallBase` still runs. Call visitor work falls
   2,634,393 → 2,179,698 and 14,364,912 → 11,907,214 instructions.
4. **Load/alias-analysis scratch.** `LlvmBatchAAResults` retains its existing
   owner and supplied capture analysis, but creates `LlvmAAQueryInfo` only on
   an operation requiring it. Flags retain their original semantics. Mask
   classification never used that query, so it no longer constructs one.
   A single terminal underlying object needs neither a worklist nor a visited
   set. Composite PHI/select roots retain the exact eight-step budget,
   repeated-edge charging and LIFO expansion, including the peeled root's
   consumed step. Native mask-body work falls 996,165 → 300,522 and
   5,303,466 → 1,539,785 instructions; its name changes because the formerly
   internal query-taking overload now forwards to the query-free public one.
5. **Bounded poison-use proof scratch.** The original poison value and first
   block are natural singleton state. Additional-value and visited-block sets
   now exist only after propagation or crossing to another block. This is not
   a proof cache and changes neither the pre-decrement scan budget nor proof
   precision. Operand visits use fixed slots without per-instruction iterator
   objects. Native proof work falls 816,984 → 470,033 and
   1,823,580 → 969,150 instructions in the exact new pair.

The rows are inclusive and overlap; do not sum them as independent savings.
An earlier B+ recording attributed 35M inclusive instructions to the poison
proof, but 33M were a GC triggered by a HashSet insertion: there were only 169
queries and 1,561 scanned instructions. The new comparison's control attributes
only 1.82M there. This is why a persistent proof cache was rejected rather than
optimizing an allocator-triggered stack frame as though it were a large proof
algorithm. The work counters and whole stage distinguish real work elimination
from where a collection happens to be charged.

## State, telemetry and compatibility

The new indexed views are invocation-local, read-only views over current
operands. They do not retain an old proof or snapshot after a mutation.
Analysis scratch stays with its existing BatchAA invocation; it is neither
pooled nor shared across functions. Public signatures, artifact formats,
pass order, tuning flags and diagnostics are unchanged.

Actual work is observable through the existing sink-neutral recording:
`llvm.gep.indices.*` uses the scoped LLVM-context observer;
`gep.index_view`, `simplify.gep.indices`, `simplify.call.argument_view`,
`arguments.materialized/deferred`, use-chain and operand counters belong to
InstCombine. `aa.batch.created/query.created` and mask leaf/scratch decisions
belong to the owning alias-analysis phase. Poison proof records query, scan,
propagation and set-creation work. Recording-disabled paths create no metric
dictionary or per-query stopwatch. A final Set recording shows 911 indexed GEP
visits, 335 call argument views with zero intrinsic argument arrays, and 327
BatchAA owners with zero query materializations in scalar-combine. Of its 302
scalar-combine mask queries, 298 defer scratch and four enter the original
composite walk. Mem2reg makes 66 poison-use queries with zero additional-poison
sets and four block sets. These counts come from distinct owning spans, not a
sum of nested cumulative snapshots.

Focused acceptance includes GEP mutation/empty/vector result cases, exact
musttail/undefined/intrinsic dispatch, poison propagation and non-root cycles,
the 31/32-instruction scan boundary, real instruction sinking, duplicate-use
queue order, and floating intrinsic transforms. A deterministic small-graph
reference check preserves the old mask result, unique-object visits and exact
budget exhaustion, including self-PHIs, zero-incoming PHIs and 0–10 incoming
edges; actual load forwarding/clobber checks exercise lazy query demand and
external capture ownership. These complement the real-source and independent
corpus-output journeys rather than replacing them.

## Relation to upstream engineering and research

LLVM's [new pass manager documentation](https://llvm.org/docs/NewPassManager.html)
explains both analysis reuse and explicit invalidation. The selected mechanism
avoids new invalidation obligations altogether: remove redundant representation
work and delay scratch, without caching context-dependent nonzero/poison facts
across rewrites. The pinned upstream source remains in `vendor/llvm-reference`.
[Alive2](https://doi.org/10.1145/3453483.3454030) establishes bounded translation
validation for LLVM refinement; this pass does not add a new transformation or
claim an Alive2 check of msync's custom IR. Here the exact complete emitted HPIR
comparison is a direct artifact contract for these workloads, alongside source
oracles and graph-boundary properties for the changed implementation paths.

## R6 reference-numeric short-route repeat

A separate integrated-suite follow-up compares the original `44068d73` image
`3abf3d05a88b…` with exact R6 `0eabea27a195…`, not the R4/R5 controls above.
The initial CPU-9, seven-pair suite reported +6.5% source and +6.9% object wall
changes on reference numeric-record-stream despite lower candidate marginal
source p50. This isolated repeat pins both executables to CPU 6, alternates 31
fresh-process pairs after three warmups, sets the same automatic tier policy
and disables the LLVM object cache. Every execution byte-matches the independent
corpus output, with exit zero and empty stderr.

| Reference numeric route | Child CPU p50, control → R6 | Paired CPU median | Paired wall median |
| --- | ---: | ---: | ---: |
| Source | 47.989 → 45.293 ms | −9.71% | −9.21% |
| Each image's compiled object | 27.072 → 25.420 ms | −4.47% | −5.87% |
| Same control object on both images | 28.010 → 25.280 ms | −10.26% | −10.03% |

The initially reported short-route regressions do not reproduce in this larger
controlled cohort. Both freshly produced objects are byte-identical (SHA-256 `9623a3285784…`);
the same-object cohort additionally fixes their artifact pathname. The object
cohorts are separate repeats, not evidence from different generated code. No production modification was made or
needed. Raw samples, image/object hashes, fixture, oracle and typed replay script
are retained in `artifacts/benchmarks/cache-continuation/compiler/numeric-reference-repeat/`;
the original suite rows remain available and are not overwritten or pooled.
