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

## 2026-12-01: nonlocal owner reuse

The next actual Set census exposed the limit of the single-owner/adjacent-owner
cursor: 38,263 of 45,242 interior-root candidates still reached general owner
recognition. A temporary isolated host recorded actual candidate addresses and
validated object intervals. Replaying that stream with 16/32/64 direct-mapped
slots eliminated 44.9%/51.7%/56.3% of the remaining searches. We retained 32
slots, hashed by `(pointer >> 4) ^ (pointer >> 10)`, rather than the larger table.
The stream and typed simulator are retained in the receipts below.

`HpirHeap.MarkBorrow` now checks a collection-local table only after its existing
single-owner and adjacent-owner fast paths, and after the authoritative
`IndexObjects` admission. Entries contain only a previously validated base,
extent and object index; a hit uses exactly the existing inclusive extent
check, including alignment padding and one-past ownership. The table is not a
root and is cleared on index invalidation before sweep/address reuse. Stack-only
or out-of-slab candidates which never create an object index do not probe or
clear the table. Existing alias identity and nonmoving collection policy stay
unchanged.

The cache-only comparison used the exact same bound artifacts and two managed
hosts built from HEAD `44068d73`, differing only in this heap change. CPU10,
.NET 10.0.14, tiering disabled, `MSYNC_JIT=auto`; recording was enabled to count
causal work, not to measure latency. Outputs matched their independent oracles;
collection count, allocation count, matches and peak live bytes were identical.

| Bound application | Previous general-owner lookups | Actual binary searches after | Reduction |
| --- | ---: | ---: | ---: |
| Set reference | 38,263 | 18,877 | 50.7% |
| Set broad expiration | 190,504 | 94,258 | 50.5% |
| B+ inventory | 17,378 | 10,805 | 37.8% |
| Numeric records | 123 | 123 | 0% |

B+'s previous inferred lookup count includes one slab rejection, so its new
17,377 table probes are one below that count. Numeric records retain their
66,752 existing sequential/last-owner hits and have no table hits. New telemetry
records table probes, hits, evictions, actual binary searches and capacity in
both collection spans and the runtime profile. The focused real heap check
covers alternating distant owners, the next object's header, reclamation,
stale pointers, address reuse and zero-index pressure.

### Cost on executions without an object index

Two independently published Native AOT heap hosts isolate table ownership from
the CLI and compiler. In 21 alternating process pairs on CPU10, two million
stack-only candidates per process took 20.876/17.342 ns p50 before/after; this
shows no demonstrated trace regression, not a general speedup claim. A synthetic
loop creating, collecting and disposing 100,000 empty heaps shows the real
ownership cost: managed allocation rises from 224 to 1,024 bytes per heap and
paired lifecycle cost rises by 345 ns. The table itself is 768 bytes, and counters
account for the remaining size increase. The production owner is one heap per
execution, not per guest object or call. This bounded once-per-owner cost is
accepted in exchange for halving nonlocal Set searches; it must not be described
as free or as an allocator-wide speedup. Production latency belongs to the
integrated Native AOT cohorts, not this managed attribution run.

Receipts: `artifacts/benchmarks/mature-jit/aggregates/borrow-owner/` contains the
actual pointer stream, simulation, raw compressed before/after telemetry,
cache-only census, focused check logs, small Native AOT host source/binaries and
all paired samples. `../sha256.json` identifies every receipt and native/managed
host. The owner-index design remains grounded in the existing
[BDWGC pointer-owner separation](https://www.hboehm.info/gc/tree.html); this change
memoizes successful recognition rather than changing tracing or allocation.

## 2026-12-01: preserve allocation ownership without reentering the interpreter

The residual actual bound B+ profile contained 33,480 machine entries and 21,246
AllocateObject service calls, although heap allocation itself consumed only
0.69% of whole-process simulated instructions. The problem was the service
transition, not a missing allocator algorithm. The runtime now exposes one
execution-owned managed allocation callback to both native backends. Its four
C-ABI arguments are an opaque owner handle, active guest frame, instruction PC
and authoritative layout ID. It calls the existing `AllocatePayload`, preserving
clearing, allocation accounting and source-aware OOM conversion. It neither
copies the allocator nor reconstructs layout or alias facts.

The key simplification is that `HpirHeap.Allocate` never collects by itself.
The callback rejects before any allocation if the execution heap is absent or
`WantsCollection` is true. These cases take the original interpreter import,
which adopts the native stack and performs the existing safepoint root scan.
Successful no-collection allocations continue in machine code. A normal
`GCHandle` keeps the managed owner alive for the borrowed native invocation;
execution cleanup explicitly frees it. This follows the documented
[unmanaged callback ABI](https://learn.microsoft.com/en-us/dotnet/api/system.runtime.interopservices.unmanagedcallersonlyattribute?view=net-10.0)
and [opaque GCHandle lifetime](https://learn.microsoft.com/en-us/dotnet/api/system.runtime.interopservices.gchandle?view=net-10.0),
without pinning or introducing a second root representation.

Cancellation is checked before invoking the callback. A callback exception is
stored on its owner and returns the same rejection boundary; after adopting the
stack, the managed executor throws that original cause before replaying the
import. Failed Call/import attempts are counted once on the failure path;
secondary observation failures are retained and aggregated only at the managed
handoff. No primary exception crosses the unmanaged boundary and no failed
allocation side effect is retried.

### Exact native same-artifact evidence

R5 `cache-continuation/candidate/msync` versus R6
`cache-continuation/candidate-runtime/msync`, Linux x64 Native AOT, CPU10,
`MSYNC_JIT=auto`, unchanged frozen bound artifacts and independent-oracle stdout:

| Application | Machine entries before / after | Ready allocations | Collection bailouts |
| --- | ---: | ---: | ---: |
| B+ inventory | 33,480 / 15,223 | 18,257 | 4 |
| Set reference | 44,982 / 36,230 | 8,752 | 2 |
| Set broad expiration | 70,697 / 36,465 | 34,232 | 7 |
| Numeric records | 32,103 / 21 | 32,082 | 5 |

Every application preserves exact total guest calls/instructions, native guest
calls, allocated objects/payload bytes, collection count and borrowed-root
candidates/matches. General owner-cache search counts can differ slightly with
address hashing/ASLR; their ownership results remain identical. B+ has exactly
21,828 objects, 810,122 payload bytes, four collections and 18,197 borrow matches
in both images.

Recording-disabled B+ Callgrind decreases from 228,014,716 to 220,467,392
whole-process simulated executed instructions (−3.31%). Exclusive Execute work
falls 67,572,550 to 63,432,264 (−6.13%) and InvokeImport falls 7,837,364 to
5,792,580 (−26.09%). The remaining callback transition cost is included in this
whole-process comparison; removing machine entries is not itself a latency
speedup. The root's separate same-artifact Native AOT cohort on CPU5, three
warmups and 13 alternating pairs, measures B+ paired CPU −6.98% and wall −7.17%
(`artifacts/benchmarks/cache-continuation/runtime-incremental-pairs.json`).

The focused `machine-allocation-test` checks the real unmanaged callback,
cleared payload, untouched collection bailout, existing native suspended-caller
and interior-root collection journey, exact counters and one-shot failure
handoff. A completed `ready` output synchronously cancels the next allocation;
its original source/PC is retained, no extra object is allocated and the output
is not repeated. The final rare-failure accounting source is tested in the managed host; the R6
native image predates that edit and the final two hot-path simplifications:
Attach now skips an unchanged heap-reference store, and the common no-failure
gate is inline while exception dispatch remains out of line. These preserve all
outcome counters and ownership behavior; final integrated native acceptance owns
their latency. All 15 public-module snapshot journeys also pass through R6
Native AOT.

Receipts are in `artifacts/benchmarks/mature-jit/aggregates/allocation-native-r6/`
and `allocation-owner/`, including raw compressed profiles/Callgrind, image
hashes, exact stdout, causal census and focused source/check logs. No benchmark
program, comparer, tree layout, GC policy or physical artifact format changed.

### Held argument-copy experiment

A separate method-only prototype selects frozen parameter/operand arrays and
copies spans instead of repeated IReadOnlyList interface access, preserving a
general-list backend. Matched Release managed-host 15-pair changes were mixed:
B+ CPU −2.99%, Set +2.80%, numeric −6.27%, with substantial host JIT startup.
That evidence does not establish a Native AOT benefit. The branch/overload was
not landed and no per-execution copy-plan arrays were added. Receipts under
`aggregates/arguments-held/` explicitly describe this unshipped prototype;
an earlier mismatched-configuration exploratory timing was discarded.

## 2026-12-01: subsequent leaf-tracing reduction

The [leaf tracing follow-up](heap-leaf-tracing-20261201.md) separates retaining a
reachable object from enqueuing outgoing work. The accepted private lazy-kind
and direct-offset-view kernel removes sparse numeric queue pops 66,890 → 20,
halves peak trace workspace, and reduces its whole-process instruction reads
4.83%. Its standalone 31-pair CPU cohort is −11.21%; Set/B+ small timing cells
remain qualified by their separate A/A evidence, not pooled into that claim.
The note retains the rejected allocation-time kind variant and the session
layout-adoption invariant that rules out a constructor-only layout cache.
