# Retention without leaf tracing: private heap kinds and direct offset views

The accepted heap mechanism separates retaining an object from scheduling work
for its outgoing edges. On the frozen sparse numeric stream, 66,870 of 66,890
old queue pops had no edges. The final array-view Native AOT control removes
those leaf pops, halves peak trace workspace and reduces whole-process simulated
instructions by 4.83%. Its 31-pair cold-process cohort reports −11.21% CPU and
−8.88% wall. Pointer-rich Set/B+ controls keep their ownership and collection
work; their small latency differences are not a universal-speedup claim.

This follows the actual residual profile in
[current bottlenecks](current-bottlenecks-20261201.md), not an assumption that a
numeric workload only performs arithmetic. Older allocator/owner-index work is
in [heap allocation and GC](heap-allocation-gc-20261130.md).

## Actual work and the counterfactual

A development-only isolated Runtime recorded per-layout popped blocks and
borrow checks from the unchanged frozen bound artifacts. All outputs matched
the independent fixture oracle. Counts sum across collections, so retained
objects can appear more than once. They are Trace work, not stack-root scans.

| Frozen bound workload | Old queue pops | Edge-free leaf pops | Leaf share |
| --- | ---: | ---: | ---: |
| Sparse numeric | 66,890 | 66,870 | 99.970% |
| Set reference | 12,090 | 8 | 0.066% |
| Set broad expiration | 45,177 | 7 | 0.015% |
| B+ inventory | 10,428 | 1,652 | 15.842% |

Sparse's actual leaves are mainly 24-byte scalar records. Only 20 carrier pops
perform its 66,875 nonnull matching borrowed-pointer checks. Leaf bypass does
not eliminate those owner lookups or their sorted object index. Every observed
offset list is an `int[]`; this directly motivates the final offset backend.
The current frozen Set artifact already contains the earlier direct snapshot
change: its seven collections must not be pooled with older eight-collection
Set artifacts.

## State ownership and implementation

- An allocation starts with unknown trace kind in its existing private extent
  header. The first successful mark classifies it from the current authoritative
  layout and element count. `NoTrace=4` and `HasTrace=8` use previously unused
  low bits; allocation size already masks all four low alignment bits.
- A leaf still sets the normal marked bit and returns the same newly-retained
  Boolean. It has no outgoing work to enqueue. A pointer-bearing allocation
  follows the existing work queue and exact/borrow scan.
- Live sweep preserves kind bits; free/coalesced/reused storage discards them.
  A different object reusing an address learns its own kind. Zero-element
  pointer buffers have no edges. Negative session counts still denote one
  record, as before.
- There is no new allocation-time classification, per-layout owner table,
  barrier or lookup dictionary. In particular, session layout adoption can
  extend its table without invalidating a constructor-time metadata cache.
  The only new heap counter is a classification count; leaf and queue totals
  derive from actual queue pops and sweep live objects rather than per-mark
  leaf/queue increments.
- Last-owner and table-owner intervals are now published after Mark succeeds.
  A hit therefore already proves that owner marked in this collection and
  returns false without rereading/rechecking its mark bit. Adjacent new owners
  still call Mark. The interval cache is reset before sweep/address reuse and
  is not itself a root.
- Trace selects direct lengths/indexing for actual `int[]` exact/borrow offset
  views. The original IReadOnlyList backend remains for general lists, with no
  copying, rejection or stronger metadata ownership contract. First-kind count
  reads use the same direct-array view where present.

The production collector still distinguishes exact roots from borrowed
interiors, preserves its inclusive padding/one-past recognition, and leaves
allocation, collection policy, safepoint/root maps, object identity and source
failure ownership unchanged. No artifact format or public record API changes.
The pointer-free/retention distinction is established production practice:
[BDWGC's interface](https://hboehm.info/gc/gcinterface.html) distinguishes
pointer-free collected allocations from pointer-containing ones, while its
[marking overview](https://hboehm.info/gc/gcdescr.html) describes pending mark
work. This implementation keeps msync's existing precise physical layouts and
nonmoving collector rather than importing a conservative scanning policy.

## Native measurement

Two Runtime assemblies share one frozen source snapshot and differ in heap
code. They reference the frozen decoded Core and the last default CLI ILC
inputs (`93b6aca0a705…`), then link separate executables without replacing that
default. Co-loaded Path development code is common to both controls and the
frozen applications issue no Path services. The snapshots, DLLs, ILC responses,
references, binaries and hashes are retained. The final variant is named
`span` in the artifact directory for historical probe naming; the product
backend uses direct `int[]` views, not a new Span wire representation.

Linux x64 Native AOT, SDK10.0.403/runtime10.0.14, CPU7, `MSYNC_JIT=auto`, recording
off, three warmups and 31 alternating fresh-process pairs per case. Compilation
and binding are outside timing. Each invocation checks exact independent-oracle
stdout. Child CPU and monotonic wall samples are retained separately.

| Same bound artifact | CPU p50 before/after ms | Median paired CPU / wall | Callgrind before/after instruction reads |
| --- | ---: | ---: | ---: |
| Sparse numeric | 28.326 / 23.234 | −11.21% / −8.88% | 83,987,292 / 79,926,659 (−4.83%) |
| Set reference | 68.240 / 68.139 | −2.81% / −3.04% | 222,187,817 / 221,714,244 (−0.21%) |
| Set broad expiration | 85.489 / 84.214 | −1.17% / −1.21% | 283,044,565 / 281,151,340 (−0.67%) |
| B+ inventory | 65.884 / 68.185 | +2.70% / +2.67% | 218,980,301 / 218,957,155 (flat) |

B+ required a discriminating repeat rather than claiming either a gain or a
regression from that cell. Fifty-one independently randomized four-arm blocks
include the identical original image twice. Its A/A paired change is +3.17%
CPU/+3.53% wall, while the array variant is +0.73%/+0.90% and the intermediate
lazy variant +1.77%/+1.69%. The array marginal CPU p50 is 65.448 versus 65.699 ms.
These are separate cohorts, not pooled samples: B+ latency remains unresolved
at this precision, with neutral causal instruction work. Small Set changes
also should not be advertised with the confidence of the sparse work reduction.
Callgrind is simulated executed-instruction evidence, not a hardware PMU count.

All four retain exact guest calls/instructions, machine entries, allocated
objects/payload bytes, collection counts, traced edges, borrow candidates/
matches and reclaimed objects. Search/cache counts vary slightly with address
hashing/ASLR while ownership results remain identical. Sparse still has 32,796
allocations, five collections, 94,223 traced edges and 66,875 borrowed matches;
its queue work is 20 and peak trace workspace is 525,056 → 263,424 bytes (−49.83%).

### Rejected and intermediate forms

The constructor-time per-layout flag map was rejected when inspection found
`AdoptSessionLayouts`: the execution heap survives append-only REPL submissions.
The allocation-time kind variant avoided that map but added interface Count
reads to every allocation. Its Set/B+ instruction work rose 0.82%/0.42%, and
its initial Set latency cohort regressed. It is not the accepted design.
Lazy private classification removes that allocation cost. Its intermediate
31-pair cohort improves sparse CPU5.34%, with pointer-rich instruction costs
+0.18–0.54%; the direct-array backend removes those virtual offset accesses.
Every rejected/intermediate cohort is retained under distinct names.

## Telemetry and real journeys

Collection spans and runtime profiles publish actual leaf/queued objects,
kind classifications/reuses, array/list trace objects and avoided duplicate
borrow-owner mark checks. Array count is queued objects minus rare general-list
objects; no per-array-path counter is incremented. Source/function ownership
and existing allocation/collection failures stay with their existing producer.
The final shared managed replay verifies all four array-path totals and exact
semantic counters through the sink, not just private heap observations.

Focused heap and actual native-image controls pass exact and unaligned borrow
edges, array and mutable-List representations, two live sweeps, leaf-to-pointer
and pointer-to-leaf address reuse, zero buffers, adopted appended session
layouts, one-past/padding/header boundaries, suspended callers, collection,
cancellation after a completed output effect and one-shot failure handoff.
The final array Native AOT prototype passes all 15 public-module snapshot
journeys and three real REPL recovery/state journeys, including 1,024 aged
submissions and constructor-specific nullable instances.

The measured isolated native prototype predates only the final array/list
telemetry projection and the parallel Input-result release work. Its heap
kernel is the accepted one; the combined release-source image owns final
all-route latency qualification. This scope distinction is retained rather
than assigning unrelated compiler, I/O or JIT changes to this heap mechanism.

Receipts: `artifacts/benchmarks/heap-leaf-20261201/`. `span-compare/` is the
selected kernel cohort; `native-compare/` and `lazy-compare/` are the rejected/
intermediate controls. `receipts/bplus-discriminate.json` contains the A/A
repeat. `frozen-inputs/` preserves actual artifacts/stdin/oracles, `source-*/`
contains exact Runtime DLL/kernel/ILC inputs, `runtime-snapshot.tar.gz` and
`frozen-refs/` preserve common inputs, and `sha256.json` identifies all payloads.
Probe scripts retain their original `.temp/heap8` context and are development
receipts, never product dependencies.

## Residual follow-up: thin adjacent-owner cursor (817 baseline)

The next actual native residual profile (`817585917d8c…`) still spends 4.19M
self instruction reads in MarkBorrow, 3.02M in Trace and 2.87M in Mark out of
80.08M total. Sparse's 66,875 nonnull borrow candidates have about 66,758
adjacent-owner hits. Object disassembly identifies a larger issue than the four
counter increments: the combined MarkBorrow routine saves/restores five
callee-saved registers for its cold general-owner path on every invocation,
and adjacent owners call Mark after their header was already read for extent.

The accepted follow-up keeps the hot cursor small and explicitly inlinable.
Slab/object indexing, table lookup and binary owner recognition move unchanged
to the noninlined `FindBorrowOwner`. An adjacent owner of unknown/pointer kind
uses the noninlined `MarkAdjacent`, which preserves Mark and queue ownership.
An adjacent owner already classified NoTrace retains directly from that same
validated header: it sets the ordinary marked bit only when needed and returns
the identical newly-marked Boolean. Cursor publication still follows successful
retention. There is no guess about whether an arbitrary borrowed address is a
base, no widened extent, and no new allocation or collection policy.

All original counters and their update order remain active with recording both
on and off. A slow-adjacent-retain count increments only in the cold helper;
`gc.borrow_adjacent_leaf_hits` is derived from total adjacent hits minus that
count. Existing match/cache/lookup counters and failure behavior are preserved,
not approximated from candidates or silently suppressed. The extra state is one
8-byte diagnostic counter per execution heap, not per guest object.

### Exact native controls

The isolated Runtime compiles against the frozen 817 Core and CLI ILC inputs;
all other Runtime source is one frozen snapshot. Shared production source was
left unchanged until these controls completed. Linux x64 Native AOT,
SDK10.0.403/runtime10.0.14, CPU7, `MSYNC_JIT=auto`, recording off, three warmups
and 31 seeded randomized three-arm fresh-process blocks. Every run matches the
same frozen bound artifact's independent stdout oracle. The third arm is an
explicitly **unshipped, measurement-only counter-free control**.

| Frozen workload | Control / split CPU p50 ms | Split median paired CPU / wall | Control / split Callgrind instruction reads |
| --- | ---: | ---: | ---: |
| Sparse numeric | 24.757 / 23.455 | −5.09% / −5.62% | 80,075,954 / 78,023,940 (−2.56%) |
| Set reference | 66.886 / 67.905 | +0.56% / +0.76% (near-flat) | 221,714,211 / 221,617,149 (−0.044%) |
| Set broad expiration | 90.259 / 88.686 | +0.13% / −0.04% (near-flat) | 281,394,059 / 281,011,872 (−0.136%) |
| B+ inventory | 66.573 / 65.558 | −8.22% / −10.01% (noisy) | 219,079,814 / 219,014,804 (−0.030%) |

B+'s marginal CPU p50 changes only −1.52%; the larger median paired value is
not a robust claimed B+ speedup. Sparse's causal reduction is stronger: 39,475
adjacent known-leaf retains avoid Mark, its self work falls 2,865,978 →
1,642,253, and the generic adjacent helper contributes 682,075. MarkBorrow's
standalone native symbol disappears as the thin routine actually inlines into
Trace. Trace self instructions therefore rise with absorbed work; that is not
a regression in collection work. Whole-process instruction reads include all
of these locations and are the comparison denominator, not a sum of selected
exclusive percentages.

The counter-free control reduces sparse instruction reads only to 79,810,233
(−0.33%) and measures −0.43% paired CPU / −0.01% wall. That small upper-bound
experiment does not justify observation dispatch, duplicated production modes,
or reduced diagnostics. Its binary is labeled UNSHIPPED and is never used for
recording-on equivalence or as product code. The structural split, not counter
removal or counter algebra, is the merge decision.

With recording on, all four split controls retain exact guest calls,
instructions, machine entries, allocated objects, collection counts, traced
edges, leaf/queued objects, borrow candidates/matches and reclaimed objects.
Only address-hashed owner-search/cache outcomes can vary slightly with ASLR.
The focused control additionally covers first-time and already-known leaf
retention, an adjacent owner already marked by an exact root, inclusive
one-past, storage reused as a pointer-bearing object, native suspended-caller
collection and cancellation. The native split image passes 15 public-module
snapshot journeys and three real REPL journeys including 1,024 aged submissions.
Specific old failure producers and source attribution remain at their original
collection/allocation owners; the counter update sequence around a throwing
ordinary Mark is unchanged.

Receipts: `artifacts/benchmarks/heap-borrow-cursor-20261201/`, including the
separate split/counter-free binaries, exact Runtime DLL/kernel/ILC inputs,
common source snapshot, raw randomized samples, compressed Callgrind/profiles,
focused logs, public journey receipts and hashes. Changed production paths are
`HpirHeap.Borrows.cs` (hot/cold split), `HpirHeap.cs` (derived slow/leaf counter),
`HpirDiagnostics.cs` and `RuntimeProfile.Hpir.cs` (sink-neutral publication).
The landed Borrow/Heap SHA-256 prefixes are `94ffab551534…` / `e897c7b3602…`;
`source-landed/` and `sha256.json` retain complete identities. Combined-image
merge verification owns the final release-wide timing; these isolated heap
results do not pool unrelated compiler, LLVM or I/O work into the improvement.

## Follow-up controls: preserve partial-class source order

The next collection investigation uses the frozen `7d635955e2ba…` Native AOT
image and the same bound sparse/Set/B+ artifacts. A concrete isolation error was
found before accepting another runtime change: compiling all unchanged Runtime
files first and appending the overridden `HpirHeap` partials changes instance
field layout. The no-source-change rebuild reads `allocatedSinceSweep` and
`nextSweep` at offsets `0x68/0x70`, versus `0xc0/0xc8` in the frozen image. Its
sparse latency differs materially despite almost identical instruction counts.
That control cannot support a causal latency conclusion about the prototype.

The corrected projects enumerate the frozen original `Compile` items in their
original order and substitute each override **at its existing position**. Their
unchanged control restores the original field offsets and has an identical
entire executable `PT_LOAD` byte hash
(`5460aa8bbe2ba56595b31876178ccf719a75b6704a014933785ecc83da07e417`).
Original source order is therefore part of an isolated Native AOT experiment's
controlled inputs, not merely a build-system cosmetic. A source override must
not silently reorder a partial type's declarations. Whole-image integrated
acceptance remains separate from this isolation issue.

### Bounded metadata reuse and direct pointer-buffer counterfactuals

**No additional production Runtime change is accepted from this follow-up.**
Both experiments preserve exact/borrow root meaning and the existing owner
lookup; all original counters remain active with recording both on and off.
They are separate unshipped experiments, not modifications to the accepted thin
cursor above.

1. A single current layout ID/kind, cleared after collection and invalidated
   before session layout adoption, reuses only a kind learned from an actual
   authoritative first mark. Empty cardinalities never seed a layout's kind.
   There is no global map, allocation-time classification, or guest-pointer
   ownership in the cache. First-kind classifications/layout reads are
   27,317/13 (sparse), 2,241/73 (Set reference), 7,317/77 (broad), and 4,551/2,212
   (B+). An additional cold-read variant moves only real metadata misses out of
   Mark; actual native disassembly reduces its callee-saved register prologue
   from six registers to four. It retains all detailed read/reuse/empty metrics.
2. A separate direct buffer path recognizes actual `int[]` exact offsets empty,
   borrowed offsets exactly `[0]`, and stride exactly `sizeof(nint)`. It loads
   entries in the same order and invokes the unchanged MarkBorrow, including
   nulls, interior pointers and inclusive one-past. Every other representation
   and layout takes the unchanged array/list loops. Negative session
   cardinality still scans one record. Two Trace invocation-local counters
   report fast buffers/structural edges through Sweep, collection spans and
   census accumulation/merge. There are **no additional heap instance fields**.
   Sparse actually uses ten such buffers containing 94,213 structural edges.

The final observations are recording-off true CLI processes on CPUs7/11, exact
frozen bound artifacts/oracles, three warmups, then 41 seeded randomized blocks
with five fresh processes per arm per block. A second arm runs the identical
original binary to expose A/A variation. CPU includes child user+system time;
wall uses monotonic elapsed time. CIs and all raw samples are retained.

| Frozen workload | Cold-cache Ir change | Cold-cache CPU / identical-control A-A | Direct-buffer Ir change | Direct-buffer CPU / A-A |
| --- | ---: | ---: | ---: | ---: |
| Sparse numeric | −2.29% | −3.56 / −2.35% | −3.21% | +4.77 / +2.88% |
| Set reference | −0.126% | +2.47 / +1.93% | +0.018% | +3.31 / +0.41% |
| B+ inventory | −0.061% | +2.96 / +0.52% | +0.035% | +2.24 / +0.82% |
| Set broad expiration | −0.198% | +1.49 / −1.59% | +0.225% | +1.34 / −0.92% |

Sparse Ir is 78,124,504→76,333,977 for cold-cache and
78,125,140→75,619,316 for direct-buffer. Its owner lookup counts are identical,
so those sparse instruction reductions are causal. Tiny container Ir deltas
also include native placement/ASLR variation in address-hashed owner lookups;
they are not attributed wholly to the changed metadata/loop path. Neither
candidate establishes a robust end-to-end improvement. In particular, sparse
cold-cache's CPU interval is −6.03% to +6.54%, and direct-buffer's is −3.19% to
+8.06%; A/A is materially variable too. Nominal container latency increases
provide no reason to spend additional state or dispatch complexity here. A
lower simulated instruction total is not an acceptance substitute for actual
CPU/wall improvement, nor evidence that a different collector is needed.

The original guest calls/instructions/entries, allocated objects, collections,
traced edges, leaf/queued objects, borrow candidates/matches and reclamation are
exact in all four native comparisons. The cold-cache image independently passes
15 public source/object/bound snapshot journeys and 23 real REPL state/recovery
journeys. The direct-buffer image passes the four frozen native bound oracles
and focused null/interior/one-past/reuse checks plus explicit array versus List,
nonzero offset, padded stride, exact+borrow mixed fields, empty buffers and
negative session cardinalities. Array arms deliberately use explicit `int[]`;
C# collection expressions targeting IReadOnlyList can emit wrappers, which
exercise the general backend rather than this array path. The independent
[review](../../artifacts/reviews/heap-layout-kind-20261201.md) finds no substantive
semantic/lifetime/accounting defect; performance, not correctness, rejects the
prototypes.

Production collectors do exploit known object-layout descriptors, as in
[CoreCLR's GCDesc implementation](https://github.com/dotnet/runtime/blob/main/src/coreclr/gc/gcdesc.h)
and [BDWGC's descriptor/kind separation](https://hboehm.info/gc/gcdescr.html).
Here that useful idea is already partly realized by private per-block first-mark
bits. The additional bounded reuse saves metadata work but does not establish a
system-level win on the current frozen workload. The earlier locality/allocation
trade-offs discussed in the [heap investigation](heap-allocation-gc-20261130.md)
remain relevant; there is no evidence here supporting a broader allocator or
moving-GC rewrite.

Receipts: `artifacts/benchmarks/heap-trace-buffer-20261201/`. Its README separates
early source-order-confounded arms, the code-identical ordered control, bounded
cache variants and the direct-buffer candidate. It preserves native binaries,
DLLs, original Compile order, source snapshots, frozen project inputs and all
measurement/check receipts. `unchanged-production.json` verifies the shared
Runtime heap/borrows/globals/diagnostics/census files remain byte-identical to
this follow-up's frozen production baseline. Only this reusable evidence note
and the review are delivered by this follow-up; no prototype is silently shipped.
