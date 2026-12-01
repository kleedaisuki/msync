# Small guest allocations and collection-local owner lookup

2026-11-30 · Runtime-only investigation after `68e4fc0b`.
The integrated application result includes the separate numerical optimization;
this note distinguishes allocator/collector mechanisms from that combined gain.

## Profiles select two concrete costs

The existing Native AOT numeric-record-stream Callgrind recording attributes
11.30% exclusive simulated instructions to `HpirHeap.Nearest`, 4.07% to `Trace`,
2.17% to `MarkBorrow`, 2.11% to `Allocate`, 1.21% to `TakeFree`, and 0.63% to
`FreeList`. These are simulated instruction shares, not PMU cycles or elapsed
latency. The Unicode recording independently shows allocation/free-bin helpers
as recurring work. Current `ObjectAllocations` diagnostic sources still refer
to the retired `NativeProgram` representation, so current HPIR artifact/runtime
journeys—not a legacy fallback—supply the execution evidence here.

### Allocation

Physical guest blocks use the existing 32/48/64-byte free bins, followed by the
existing first-fit general free list. The allocator now checks those small bins
directly, instead of looping over size candidates and repeatedly calling the
by-reference `FreeList` selector. It preserves the exact smallest-applicable-bin
preference, general-list order, split threshold, coalescing, payload clearing,
slab reservation, collection thresholds, and address identity. No wire or
physical block-header change is involved.

The observed numeric run allocates 32,768 row objects: 32,766 occupy 48-byte
blocks and two occupy 64-byte blocks; 1,372 are reused and 31,396 use bump
allocation. New function census fields record actual physical extent classes
and bump/reuse outcomes. The extent is read only inside the already enabled
profile callback, so recording-off allocation does not perform that metric
work or enlarge the two-word allocation return value.

### Borrowed owners

Borrow roots are resolved at collection, not at ordinary stores or allocation.
The collector already has a lazily built, sorted index of occupied object
bases. A by-location field formerly performed a binary search for every owner,
even when materialized aggregate tracing visited consecutive objects.

A successful lookup now retains its owner extent and sorted-index position.
The next candidate first checks that same extent, then the immediately following
indexed extent. Both checks use the **same** payload-padding and one-past bound
as the previous general resolver. Every other candidate takes the unchanged
binary search. This is a checked locality shortcut, not an assumption that
arbitrary pointers or allocations are ordered.

The cursor is not a root and does not retain an object. It is reset together
with the slab/object index after every sweep and on disposal. The mutator never
updates an object-address side table. Addresses, layouts, roots, tracing edges,
reclamation and slab-release policy are unchanged.

The first probe deliberately tried only repeated-owner locality. It produced
zero hits on numeric rows, so that hypothesis was rejected. The successor
shortcut matches the actual distinct-object traversal instead.

## Actual work and latency evidence

Same frozen numeric executable artifact and input, Native AOT integrated image,
CPU5, diagnostics separate from latency samples:

| Collector work | Count |
| --- | ---: |
| Collections | 5 |
| Nonnull borrowed candidates / successful matches | 66,875 / 66,875 |
| Validated owner-cursor hits | 66,756 |
| General owner lookups | 119 |
| Cursor hit fraction | 99.822% |

The native stdout exactly matches the frozen independent oracle. The earlier
managed observation gave 66,752 hits and 123 general lookups; native placement
changes the few allocation-boundary misses without changing semantics.
Collection spans expose candidate/match/cache/adjacency/general-lookup counts
with the existing owning function, source range, root work, reclamation and
workspace metrics. Function census aggregates the same outcomes.

A matched recording-off Native AOT Callgrind comparison runs the exact same
numeric artifact/input through the previous and integrated images. The
allocation method's exclusive instructions, bump work, tracing-loop work and
sweep-loop work are identical. Its changed child work localizes the allocator
reduction to free-bin access rather than to numerical guest execution:

| Actual native function work | Previous Ir | Integrated Ir | Change |
| --- | ---: | ---: | ---: |
| `Allocate`, inclusive | 7,827,912 | 6,941,514 | −11.32% |
| `TakeFree`, inclusive | 2,585,841 | 1,699,467 | −34.28% |
| `FreeList`, exclusive | 737,752 | 16,612 | −97.75% |
| `Nearest`, exclusive | 13,317,579 | 24,059 | −99.82% |
| `MarkBorrow`, inclusive | 20,080,649 | 7,449,222 | −62.90% |

The cursor increases `MarkBorrow`'s own instructions while eliminating far
more binary-search work. Whole-program Ir changes 117,814,570→97,197,924;
that total also includes the numerical change and is not a heap-only speedup.
Ir counts executed instructions, not hardware cycles, allocation bytes, or
wall-clock latency. Independent stdout matches in both recordings.

The isolated managed allocator probe is explicitly **not** a Native AOT
production-speedup claim. It compares current numerical/runtime code with only
the two heap algorithm files restored to `68e4fc0b`. Both variants expose the
same optional telemetry metadata; observation is disabled. Linux x64, CPU5,
`DOTNET_TieredCompilation=0`, five alternating process pairs, three warmups and
nine samples per process. Per-thread CPU time uses Linux `clock_gettime`;
wall samples are also retained. Every operation checks live identity, payload
clearing and reclamation through actual guest heap allocations/collections.

| Synchronous heap workload | Baseline / candidate CPU p50 ms | Paired CPU change |
| --- | ---: | ---: |
| 250,000 mixed small allocations with periodic collection | 10.961 / 11.140 | +3.31% |
| 120,000 allocations reusing retained mixed-size holes | 7.534 / 6.957 | −7.71% |

The direct-bin change is therefore workload-specific under the managed JIT;
these observations do not support claiming a universal allocator gain. Native
AOT instead shows reduced allocator work on the actual numeric workload above;
the full Native AOT same-artifact latency cohort owns production performance. In
particular, the integrated numeric bound-application improvement also includes
numerical work and cannot be assigned entirely to the collector.

An additional empty-free-list guard was explored after those observations but
had no decisive evidence at the integrated source freeze. Its new count state,
guard and telemetry were removed; they are not shipped.

## Contracts and validation

Focused HPIR checks passed for exact/transitive/borrowed roots, one-past and
padding boundaries, exclusion of the next object's header, distinct owners,
cache accounting, dead-owner reclamation, address reuse after cache reset,
coalesced-hole splitting, inactive slab release and future identities. Aggregate
profile outcomes partition every actual allocation and every nonnull borrow.
The broader managed host subsequently timed out in its separate eight-second
process-future gate; that failure is retained, not relabeled as a successful
full host run. Integrated CLI journeys and the final native image own acceptance.

The design follows the existing nonmoving, single-mutator ownership contract.
Production collectors such as [BDWGC's pointer index](https://www.hboehm.info/gc/tree.html)
separate pointer-to-owner recognition from allocation-size organization. The
[Immix study](https://www.steveblackburn.org/pubs/papers/immix-pldi-2008.pdf)
highlights how allocation, reclamation and locality interact; adopting its
moving/region machinery would entail a different space-time and identity
contract. The measured problem here needed only a checked cursor over the
existing immutable collection index and simpler access to existing free bins.

## Receipts

`artifacts/benchmarks/deep-optimization/heap/` preserves raw native/managed
telemetry, both allocator observations, image/artifact hashes, the focused-host
failure log, stdout/oracle evidence and probe source snapshots. Snapshots retain
the original `.temp/heap-perf` execution context and are evidence, not product
dependencies. No compiler output, benchmark source, input distribution, format,
legacy execution route or collector policy was changed by these heap edits.
