# Snapshot element ownership, from callback return to collection

The sparse numeric-record workload materializes every row *before* selecting
one of seven. Its transform callback updates the RNG even for discarded rows.
The optimizer may change the *representation* of the snapshot, but skipping
six of seven callbacks would change the program.

Previously the producer tested only whether the callback returned a guest
pointer, representing every reference-valued word as a borrowed location. For
a Scope callback whose every LLVM return directly names a heap allocation,
the element is the allocation base. The producer now selects the existing
exact-offset representation for that word. Borrowed aliases, unknown returns,
and static text stay on their original path. No object is copied, flattened,
moved or allocated differently. The growth allocator clears unused capacity
for both kinds of pointer-bearing buffers. This is a more precise legal layout
for the existing format-8 growth service, not a bytecode/ISA change. Existing
programs load normally; older binaries validating a *new* exact grow layout
reject that unfamiliar layout. The selected root ABI is visible in compiler
site counters, grow spans, layout disassembly and collection profiles.

## Attribution experiment

The native .NET 11 Linux x64 CLI SHA-256 begins `0d419698848f`. Each arm
runs the **same executable, source-generated guest instructions and input**.
The control changes only the single pointer-offset entry from exact to borrow
in the trusted test artifact. The harness requires that complete disassembly
differ only on this one layout line. Every process must return the
independently computed row count, width sum and checksum with no stderr.
Collection counters come from separate profiling runs. Timing uses fresh
processes, telemetry off, CPU 14, balanced randomized three-arm blocks
including a second copy of the control. The snapshot is explicitly eager.

| Input rows | Borrow candidates, old → exact | GC count | Indexed objects, both | Edges, both | Paired speedup CPU / wall | Duplicate-control CPU / wall |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 32,768 (36 blocks) | 66,875 → 10 | 5 | 66,910 | 94,223 | 1.014× / 0.981× | 0.912× / 0.947× |
| 262,144 (18 blocks) | 678,756 → 22 | 11 | 678,812 | 1,011,745 | 1.001× / 1.008× | 1.038× / 1.063× |

The representation removes recovery work, but leaves two dynamic owners
per collection. The first true heap-interior candidate builds the full
index of live allocation bases. At the standard size, recording-disabled
Callgrind sees **40,936,549 → 39,252,987** whole-process simulated instruction
reads (−4.11%). Exclusive Trace falls 5,942,675 → 3,205,207; exclusive Mark
increases 1,642,253 → 3,412,838; IndexObjects is **exactly 1,406,044** in both
runs. Marking owners is still required. The index being built at all matters
more than the tiny remaining query count suggests. The elapsed-time
distributions do not establish an isolated throughput/latency gain.

For the user journey, a separate cache-disabled, integrated clean-control vs.
precursor Native AOT corpus run completed both seeds, each with eighteen
pairs on each route, with identical checked outputs. The paired wall change
(candidate relative to control) is +31.3%/+28.5% for bound, +1.5%/+44.9%
for relocatable and +2.2%/+9.5% for source (17/503 respectively). These
are noisy multi-change process comparisons on a contended host, not the
causal effect of the one root. The root change cannot be sold as a 20×
application speedup.

`tests/HpirPipeline/HpirTransformChecks.cs` checks source compilation, portable
and bound round-trips, exact vs. borrowed layout selection, forced actual
collection in the record workload, and shared field mutation through 65,536
distinct retaining records and 16,384 aliases. It also checks empty and
partially consumed transformations and real bounded input journeys.

Reproduce the mechanism cohort with:

```sh
python3 tests/Performance/Hpir/snapshot_roots.py --binary /path/to/msync \
    --cpu 14 --blocks 36 --rows 32768 --output .temp/snapshot-roots
```

Receipts (full samples, executable/source/artifact hashes, oracle, SQLite
counts, Callgrind data, integrated corpus results) are under
`artifacts/benchmarks/whole-product-20261207/snapshot-roots/`.

## Residual owner recovery in revision B

Two legitimate borrowed pointers (the transform's captured environment and
the mutable RNG cell) previously caused a collection-wide index build on
each collection. In a heap with at least three slabs, the collector now
checks a candidate's *containing slab* before indexing every object. If its
address lies in the first 1,024 bytes (32 minimum block widths) of the slab,
walk actual extent headers to determine the owner. The 32-header budget is
shared by **all probes in the collection**, rather than renewed per pointer.
A free extent or header gap resolves the candidate as non-owning. At the end
of an occupied extent, padding and the inclusive one-past address retain
their owner, just as on the full index. Far pointers, a spent budget and
small heaps enter the established global-index and interval-cache path.
Nothing changes on object allocation, ordinary stores or read-only session
ownership traversal.

With the exact artifact, full-index entries are **66,910 → 0** (32,768 rows)
and **678,812 → 0** (262,144 rows). Peak collector scratch shrinks from
263,424 → 1,792 bytes and 2,098,432 → 3,328 bytes respectively; these are
GC scratch, **not** application RSS. Traced edges, collection counts,
reclamation and checked output agree. Recording-off standard Callgrind
39,253,689 → 36,977,898 (−5.80% whole-process instructions) isolates the
index contribution. In dense Set and broad-expiration Set, the full index
remains useful and its size does not change. Whole-process instructions
increase 190,439,478 → 190,574,596 (+0.071%) and
248,928,679 → 249,299,056 (+0.149%), respectively.

The table reports an independent 48 balanced A/A/B block repeat on CPU 14;
the first 18-block cohort is preserved separately. The same independently
checked bound artifact and inputs ran on both .NET 11 AOT binaries; the
prefix-only experimental build is `e9b75f594eeb…` and the control
`0d419698848f…`. These binaries also have different linked image layouts.
Original dense controls are reused, **not** recompiled to make them fit
the optimization.

| Bound case | Paired CPU / wall speedup | Duplicate-control CPU / wall |
| --- | ---: | ---: |
| Exact sparse 32,768 | 1.030× / 1.009× | 1.006× / 0.992× |
| Exact sparse 262,144 | 1.105× / 1.106× | 1.002× / 1.002× |
| Archived borrowed sparse | 0.991× / 1.026× | 0.996× / 1.035× |
| Archived Set | 0.975× / 0.977× | 1.002× / 1.001× |
| Archived broad-expiration Set | 0.991× / 0.993× | 1.002× / 1.009× |
| Archived B+ | 1.002× / 0.987× | 1.014× / 0.987× |

Large sparse retains an end-to-end benefit in both cohorts (1.133× and
1.106× wall); timing on standard sparse and dense inputs is mixed. The
first Set cohort gave 1.117× wall while the larger repeat gives 0.977×;
the latter is a measured trade-off rather than a universal speed claim.

Collection spans expose prefix attempts, headers, matches, budget and
the specific full-index admission reason; per-function profiles aggregate
the work. The maintained runtime property uses 9,000 live objects and
27,000 deterministic randomly placed probes, covering marked exact bases,
interiors, padding, one-past, gaps, released and reused storage. It checks
the sparse and dense decisions and their budget. Both the original
session-reference controls and source-level session handoff controls pass.
The native redirected REPL also materializes 65,536 nested retaining
records, then mutates a previously declared shared object through both
aliases in later submissions and prints exactly `9`, `65537`.

## Integrated release-mode check: both mechanisms together

On final Native AOT B (`343b650ed8762e319d91cff7c98832fa6cd495089b46173c40ffee2125bf60fc`),
the one-layout control runs both arms on **the identical binary** with the
prefix code enabled throughout. All guest opcodes and all inputs match. This
eliminates separate-image startup, code alignment and other in-flight
compiler/runtime changes as explanations of a between-arm instruction change.

| Rows / balanced A/A/B blocks | Wall p50 ms borrow → exact | CPU p50 ms borrow → exact | Within-block CPU / wall speedup | Duplicate-control CPU / wall |
| --- | ---: | ---: | ---: | ---: |
| 32,768 / 36 | 23.32 → 23.19 | 22.05 → 21.34 | 1.009× / 1.018× | 0.947× / 0.944× |
| 262,144 / 24 | 93.16 → 80.44 | 91.57 → 78.57 | **1.161× / 1.125×** | 1.007× / 1.016× |

The large case still allocates exactly 262,175 objects, collects 11 times,
traces 1,011,745 edges and reclaims 23 objects in both arms. With exact
elements, 22 dynamic owner queries take 164 header reads across all
collections. Full-index entries fall 678,812 → 0, and peak GC scratch is
2,098,432 → 3,328 bytes. At standard size, the five actual collection
spans have 2 prefix matches each and visit 14/15/15/15/15 headers,
with zero index entries. All spans expose their owning function/site.

Final native source, independent portable compile → bind → detached run and
redirected REPL alias journeys agree. The reference executable rejects the
new exact-buffer shape with its existing E0401 artifact ABI diagnostic;
the new executable accepts the existing borrowed form and replays its
unchanged semantics. Receipts for this final image use the `revision-b-*`
directories, `b-diagnostics.db`, `b-*-alias.out`, and `revision-b-repl.out`
under the same artifact root.
