# SROA compile-cost and pinned-source review

Reviewed current managed SROA, its containers/layout helpers, the pinned SROA.cpp,
and the existing midend JSONL. No production edits, builds, or timing runs.
Pinned LLVM: a55e64432a516fd6507d3ecfba7407cfe425f940.

## Assessment

One concrete translation-specific excess-work defect is worth repairing first:
`OrderedSet.ExceptWith` reverses upstream subtraction's driving collection.
The other opportunities below are allocation/representation improvements, not
incorrect SROA algorithms. I found no executed speculation loop, runaway
requeue, or missing struct-layout cache in this profile. None of these findings
currently attributes the measured telemetry-off +4.738 ms to a particular site.

The 31.098 ms recorded SROA observation is especially unsuitable as a direct
estimate of recurring SROA work: **13.167 ms occurs in one alloca span, of which
only 0.046 ms is its three direct child spans**. The unaccounted interval is in
the slice-construction region, but the receipt does not identify why it elapsed.
It is not evidence for a specific algorithmic or GC diagnosis.

## Ranked findings

### 1. P2 — subtraction scans surviving worklists even when deleted keys are absent

**Locations:** `src/Msync.Optimization/Llvm/LlvmSroa.Data.cs:168`;
caller `LlvmSroa.cs:122–126`; deletion population
`LlvmSroa.Driver.cs:156–183`.

`ExceptWith` always traverses every value using `RemoveAll`, constructs a
capturing predicate, then performs a second set subtraction. After an original
aggregate alloca has been replaced by partition allocas, the deleted original
is normally absent from `PromotableAllocas`, while its newly created partitions
are present. Each such deletion still scans every accumulated candidate;
remaining Worklist entries are scanned too. This survives telemetry-off.

The pinned source has the same three subtraction calls (SROA.cpp:6606–6608),
but its container's `set_subtract` iterates the **removed keys** and calls
`remove`. `remove` membership-tests first and scans its vector only on a hit.
Thus absent original allocas cost a set lookup, not a traversal of all surviving
promotables. Primary source:
[SetVector.h at the pin](https://raw.githubusercontent.com/llvm/llvm-project/a55e64432a516fd6507d3ecfba7407cfe425f940/llvm/include/llvm/ADT/SetVector.h),
methods `set_subtract` and `remove`.

**Evidence/scale:** confirmed cost-model divergence. The existing profile has
94 analyzed original allocas, 69 new partition allocas, and 133 promotion
candidates. `<main>` alone has 44 analyzed, 63 new, 81 promotable. It does not
record actual subtraction comparisons, so their exact number and wall-time
contribution remain unknown. The profile is small enough that this is not by
itself a credible explanation of the entire regression.

**Fix/experiment:** translate `set_subtract` directly: `foreach` removed key,
call existing `Remove`, which already checks `set.Remove` before `values.Remove`.
Preserve insertion order. Root can count removed-key probes and actual vector
removals for the existing midend journey, then reuse the telemetry-off paired
compile experiment. Do not replace ordered worklists or reorder promotion.

### 2. P2 opportunity — presplit pays a heap-backed set per use on the all-unsplittable workload

**Locations:** `LlvmSroa.Presplit.cs:33–57`;
`LlvmSroa.Splitter.cs:61–86` (overlap lookup).

Every partition constructs a `Dictionary<Instruction, HashSet<Slice>>`; each
ordinary load/store instruction inserts its one slice into a new heap-backed
HashSet with its own backing storage. In the supplied midend run, **all 290
slices are unsplittable**; all 133 partitions take the
`presplit.unsplittable_or_contained` branch and no presplit candidates are
recorded. Consequently the maps/sets and overlap queries cannot produce a
presplit result on this run.

This is faithful algorithmic traversal, but not faithful small-container cost:
pinned SROA.cpp:150–151 uses `SmallDenseMap<..., SmallPtrSet<Slice *, 8>, 8>`;
the per-instruction slice set has inline capacity rather than allocating a hash
object and backing arrays for a singleton. The managed implementation has 290
single-slice sets in this run: only load/store slices are recorded, each such
instruction has one memory pointer operand, and there are no intrinsic slices.

**Evidence/scale:** certain allocation/work path; profile presplit scope totals
87 invocations, 0.551 ms and 177,240 bytes. These are inclusive, telemetry-on
observations, not a measured recoverable 0.551 ms or an explanation of +4.738 ms.

**Fix/experiment:** retain the overlap algorithm while storing a first slice
inline in the dictionary value, allocating overflow storage only for genuinely
multi-slice instructions. An even narrower equivalent elimination is to avoid
presplitting when the existing slice vector contains no splittable slice:
every iteration necessarily continues before appending a candidate. Preserve
work/reason telemetry rather than hiding the skipped decision. Compare graph
and output for the retained overlapping-copy presplit properties as well as the
real midend source; then pair the existing compile journey once after the
coherent change. Do not exclude pointer allocations from SROA globally.

### 3. Lower-priority representation opportunity — trivial partition decisions allocate scratch collections

**Locations:** `LlvmSroa.Types.Vector.cs:116–143`;
`LlvmSroa.Rewriter.TreeMerge.cs:15–38`;
`LlvmSroa.PartitionRewrite.cs:57–95`.

Vector viability constructs a candidate List and two `OrderedSet` objects
(each owning a List and HashSet), then candidate-array/enumerator/closure
machinery. Tree-merge constructs two Lists before seeing the scalar first
store and rejecting. Partition rewriting similarly creates empty PHI/select
sets and result Lists even for the simple scalar case. Pinned equivalents use
local/inline small vectors and sets.

**Observed decisions:** all 133 vector queries have no candidates (266 recorded
no-candidate rejections across the two checks); all 133 tree-merge attempts
reject at `store_shape`; there are no PHI/select speculation queries. These
are genuine compiler allocations, unlike runtime NativeDatum struct movement.
Their own allocation attribution is not recorded, so they should not displace
finding 1 or be described as a measured hotspot.

**Remedy:** preserve the source decision sequence and use lazy scratch
allocation/small representations at the rejected paths. In particular, tree
Lists need backing state only after the first eligible partial access. Do not
introduce a separate optimizer, Native type eligibility gate, or scalar-only
algorithm. A single grouped allocation observation after the representation
change can discriminate this from the instruction-creation costs.

## Excluded and bounded hypotheses

- **No worklist/speculation explosion:** 94 analyzed, 133 partitions, 290 slices;
  no `partition.allocas_requeued_for_speculation`,
  `partition.new_allocas_requeued`, presplit requeue, or speculation counters.
  All 133 partitions are immediately promotable; the observed run has no
  problematic post-promotion revisit cascade.
- **No missing struct-layout memoization:** `LlvmDataLayout.cs:185–188` caches
  `LlvmStructLayout` by actual struct identity. Scalar size/alignment queries
  are direct switches; caching all of them is not justified by this evidence.
- Stable slice sorting matches the source ordering. Its LINQ temporary arrays
  (`Data.cs:43–47`) are extra managed allocation, not a discovered sorting
  semantic defect; blindly changing to unstable `List.Sort` would lose fidelity.
- Aggregate load/store preprocessing before escape checking and scalar
  load/store recreation before promotion match upstream `runOnAlloca` and
  rewriting. Their presence alone is not a translation error, and replacing
  SROA with a mem2reg eligibility gate would not implement the requested pass.
- Type selection's two candidate checks, integer viability, partition iterator
  split tails, and source-default PreserveCFG follow the inspected source.
  I found no source-vs-port decision mistake in these compared paths.

## Profile interpretation and next experiment

Source: `.temp/llvm-sroa-midend-tier-aot/O2/compile.jsonl`.
Only final `optimizer.pass.llvm-sroa` metrics were summed for work counts;
alloca/split/delete spans expose the same cumulative per-function dictionary
and must not be summed as work counters.

Selected observations (each row independent; nested rows must not be added):

| Span | Calls | Inclusive time | Inclusive allocation |
| --- | ---: | ---: | ---: |
| optimizer.pass.llvm-sroa | 33 | 31.098 ms | 7,105,968 B |
| optimizer.llvm-sroa.alloca | 94 | 24.447 ms | 4,347,992 B |
| optimizer.llvm-sroa.split | 87 | 5.637 ms | 1,901,680 B |
| optimizer.llvm-sroa.rewrite-partition | 133 | 4.266 ms | 1,376,544 B |
| optimizer.llvm-sroa.presplit | 87 | 0.551 ms | 177,240 B |

Outlier: alloca span `000000000000022c`, `<main>`, source.start 9,
13.1667 ms, 32,896 B. Children: aggregate-accesses 0.0014 ms,
split 0.0440 ms, phi-select 0.0006 ms. Therefore its large elapsed interval
cannot be assigned to partition rewriting, presplitting, or speculation.
If root needs further attribution, add a slice-build span/cause counters on
this actual path rather than treating the entire alloca elapsed time as
recurring slice complexity. The narrow first product change remains the
upstream `set_subtract` translation; assess it against the authoritative
telemetry-off nine-pair compile result, not this one profiled launch.

## Implementation follow-up: removed-key subtraction

The central worklist implementation now translates pinned
`SetVector::set_subtract` directly: enumerate the removed-key collection and
call `OrderedSet.Remove` for each key. `Remove` membership-tests its hash set
before searching the ordered vector. Surviving worklist order is unchanged;
an absent deleted original alloca no longer triggers a scan of its surviving
partition allocas. No SROA eligibility/type/rewrite choice changes.

This follow-up is a source-cost correction, not a measured attribution of the
compile regression. It has not been independently built or timed by its author;
the root owns the focused source/presplit journey and consolidated build.

## 2026-12-01 refresh: allocation candidates at `44068d73`

This bounded refresh reads current source and the existing diagnostic recordings
in `artifacts/benchmarks/deep-optimization/current-bottlenecks/`; it makes no
production edits, builds or new performance runs. The removed-key worklist fix
above is already present. Presplitting also already uses an inline-first
`SliceGroup` rather than a HashSet for every singleton, so that older finding
must not be presented as an outstanding issue.

Only final `optimizer.pass.llvm-sroa` rows are summed for work counts; nested
alloca/partition rows share a cumulative metric dictionary and are not additive.

| Actual SROA work | Set | B+ |
| --- | ---: | ---: |
| Analyzed allocas | 185 | 532 |
| Partitions / promoted allocas | 186 / 186 | 518 / 518 |
| Reused / new partition allocas | 180 / 6 | 518 / 0 |
| Whole / split slice rewrites | 637 / 0 | 1,724 / 0 |
| Rewritten loads / stores | 425 / 212 | 1,157 / 567 |
| Presplit candidates | 0 | 0 |
| Vector queries / no-candidate rejections | 186 / 372 | 518 / 1,036 |

Two narrow demand proofs preserve the existing transformation algorithm:

1. **No splittable slice implies no presplit candidate.** In
   `LlvmSroa.Presplit.cs:31–65`, all four top-level scratch collections and a
   dictionary per partition are allocated before `!slice.IsSplittable` rejects
   every slice. `FindOverlappingCopySlice` is a read-only query; the collected
   unsplittable-load set is private to this invocation and matters only if a
   candidate was collected. A pre-scan of `AllocaSlices.Slices` can therefore
   return false before allocating scratch when no slice is splittable. Preserve
   a concrete admission counter rather than inventing the skipped partition
   visits. Mixed splittable/unsplittable input must retain the complete original
   path. The whole recorded presplit scopes allocate 272,160 / 750,144 bytes,
   which bounds this opportunity; their elapsed times are not isolated off-trace
   savings.
2. **No full-partition fixed-vector memory type implies no vector candidate.**
   In `LlvmSroa.Types.Vector.cs:116–173`, `CheckCandidate` initially admits only
   full-partition `LlvmFixedVectorType` load/store types. Later candidates can
   only be derived by iterating this initial vector list. If the partition has
   no such type, both later loops necessarily remain empty. A necessary-candidate
   pre-scan can avoid the candidate list and both ordered type sets on the
   current all-scalar distribution, while preserving all conflict ordering and
   pointer-defer behavior once any full fixed-vector type exists. Record the
   exact no-initial-vector reason. This is not a native-ABI type restriction or
   a request to disable vector promotion.

Lower priority: `PartitionRewrite.cs:59–89` eagerly creates empty PHI/select
sets and three result lists per partition; current recordings show no actual
PHI/select rewrite demand. Their lifetime ends at this partition's promotion
decision, and only `Rewriter.Pointers.cs:69,82` populate the two sets. Lazy
allocation or state-owned cleared scratch can remove object traffic, but must
not reuse a collection while a rewriter or exported worklist still refers to it.
`Rewriter.TreeMerge.cs:19–20` similarly allocates two lists before the first
ordinary scalar store fails the vector-only shape test.

Whole access cloning before mem2reg is still source-faithful, not an identified
semantic defect. Replacing SROA with a direct-promotion gate would need a separate
equivalence decision, including access types, ABI annotations and naming; it is
not the low-risk recommendation of this refresh.

## 2026-12-01 continuation: strict direct-promotion counterfactual

The later investigation supplies the separate equivalence evidence requested
above. Latest unified-image (`817585917d8c…`) diagnostic receipts in
`artifacts/benchmarks/latency-continuation/unified/current-compiler/` show
532 B+ SROA alloca analyses, 518 partitions, **518 original allocas reused**,
518 promoted allocas and 1,724 rewritten/deleted accesses. No new alloca or
PHI/select speculation work is recorded. Set has176 partitions,170 original
allocas reused and176 promotions. These counts sum **only outer SROA pass
metrics**; child alloca/split scopes contain cumulative snapshots of the same
dictionary and must not be added again. Inclusive diagnostic elapsed times
are182.1ms/50.4ms B+/Set, not recoverable-cost estimates.

This exposes a meaningful repeat: directly promotable same-type scalar slots
undergo aggregate-user traversal, slice construction/sorting, partition/type
proofs and replacement load/store construction, after which mem2reg deletes
the replacement accesses and the original alloca anyway.

### Narrow owner rule

At the existing SROA Worklist.PopBack point, admit only entry allocas with one
constant element, fixed nonzero allocation size, single-value allocated type,
and exclusively ordinary simple non-elementwise loads/stores of exactly that
allocated type. Stores must use the alloca as their pointer, not store its
address. Exclude InAlloca, SwiftError and invariant-load metadata. No GEP,
cast, lifetime/debug/fake-use user or ABI reinterpretation is admitted. This
is narrower than IsAllocaPromotable, which intentionally accepts homogeneous
access types different from the allocated type.

Append admitted slots to the existing PromotableAllocas in the same Worklist
pop order; retain the existing promotion batch and outer iteration. Preserve
RewriteStore's publication of stored alloca pointers (after
StripInBoundsOffsets) to PostPromotionWorklist, because promotion can remove
the last address escape and enable a dependent alloca on the next iteration.
That dependency occurs zero times in the two measured admitted populations,
but is a genuine owner invariant rather than an optional optimization.
For multiple dependencies, publication order is reverse intrusive-use order:
PtrUseVisitor queues Uses then pops LIFO, and stable slice sorting retains that
order for these equal full-range unsplittable accesses. Preserve deduplication
through the existing PostPromotionWorklist, not a second independently ordered
promotion owner. A development discriminator confirms the distinction:
omitting publication leaves the earlier-analyzed target allocated; retaining
publication promotes both slots and returns literal42. Receipt:
`.temp/compiler-sroa-admission/dependency-counterfactual.jsonl`. The maintained
`SroaDriverChecks.StoredAddressPromotionDependency` fixture passes on the old
route and will catch a new gate that omits this publication.

Current load IR has only invariant-load metadata, not LLVM nonnull/range load
metadata. Neither current SROA nor mem2reg generates nonnull assumptions from
loads. Ordinary replacement loads preserve LogicalType through PreserveLoadShape
and RAUW; direct mem2reg uses the original RAUW. PHIs in both routes inherit
the same alloca AllocatedLogicalType. Direct admission leaves allocation
identity/storage view untouched until the same mem2reg owner removes it.

### Discriminating experiment and result

The DLL-reference-only experiment in `.temp/compiler-sroa-admission/` retains
the real State owner, original Worklist order, cleanup and promotion methods.
It inserts only the admission above; private original operations are invoked
through reflection in development code. It does not replace SROA with an early
standalone mem2reg batch. No product project was rebuilt for this experiment.

On the frozen `.temp/compiler3/checkpoints` lower inputs:

| Workload | Entry allocas | Strict admitted | Avoided access rewrites |
|---|---:|---:|---:|
| Set deduplication |185|148|539 (365 loads,174 stores)|
| B+ inventory |532|360|1,254 (857 loads,397 stores)|

None of these admitted accesses has invariant metadata, atomic/elementwise
shape, InAlloca or SwiftError flags. The retained routes have different
temporary instruction names: avoiding doomed loads/stores does not advance
the function symbol table's LastUnique counter. It also changes intrusive-use
list history. This was not hidden by dummy naming or production normalization.

After **analysis-only** normalization of instruction names, naming counters and
use-list order, full checkpoint bytes are identical for both workloads,
including producer bindings, Source, LogicalType and TargetStorageType. The
subsequent unchanged frozen Compiler.OptimizeLlvm and CodegenHpir run on the
**raw unnormalized** checkpoints yields byte-identical MSO objects for both
routes:167,057 bytes Set and624,030 bytes B+. Native execution exits0 and
matches an independent rerun of the original frozen base.mso stdout exactly
under EOF input (SHA256 `2d2c1a19…` Set, `f830948c…` B+). This is an EOF
control, not acceptance of the benchmark's input-driven oracle.

These are older frozen lower inputs, not the latest817 source/checkpoint
fixtures; retain that provenance. Full command, raw LLVM
diffs, checkpoints, objects, metadata comparisons and stdout are in
`.temp/compiler-sroa-admission/Counterfactual.cs` and `counterfactual.jsonl`.
The experiment establishes the mechanism and exact emitted-code equivalence
for these inputs. It does not yet claim a recording-off production speedup.

### Latest817 source and benchmark-input confirmation

The exact attribution sources were recovered from
`.temp/latency-continuation/current-compiler-attribution/`: Set SHA256
`e09998fd750d7eebd46fdac5b1f53e1dfd38489f89abdb827fb15777c9bdb6fb`, B+
`61a15e3fdac265a68b3e1448d41b125e3e619de18f748199213f7591ffbe42a4`.
The actual817 image is `artifacts/benchmarks/latency-continuation/candidate-unified/msync`
(SHA256 `817585917d8c…`), not candidate-final (6ba). That exact817 binary
produced fresh lower checkpoints at
`.temp/compiler-sroa-admission/latest817/{set-dedup,bplus-inventory}/lower.mllvm`.

The same whole-driver counterfactual admits **146 of175 Set allocas**, avoiding
523 access rewrites (351 loads,172 stores), and **360 of532 B+ allocas**,
avoiding1,254 rewrites. The additional role/atomic/elementwise/invariant metadata
exclusion counts remain zero. Both pairs again have identical full checkpoint
bytes after analysis-only name/counter/use-history normalization and
**byte-identical raw-route MSO output** (156,578 bytes Set;623,290 bytes B+).

Actual benchmark stdin is
`.temp/hpir-root-cause/full/{set-dedup,bplus-inventory}/stdin.utf8`.
Running both raw-route objects with this stdin on the exact817 executable
exits0 with empty stderr and byte-matches the original attribution oracle:
Set SHA256 `a15af5f520fb162edbc7bb0af4ccaa3c5bd52cb16497d177f668eed303bb3fad`,
B+ `95a6e2e893afc3740311fe2fd49f285687ef933100c8ef5fdb4443b3216137f0`.
This input-driven acceptance supersedes the earlier EOF-only control.
Receipts: `latest817/counterfactual.jsonl` and `latest817/*-bench.stdout`
under `.temp/compiler-sroa-admission/`.
