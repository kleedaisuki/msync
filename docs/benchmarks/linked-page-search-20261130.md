# Search the representation that the container actually owns

2026-11-30 · Starting commit `68e4fc0b`. This is a causal standard-library
experiment; the final integrated CLI matrix is a separate delivery result.

## Mechanism and ownership

Current HPIR standard containers use ordinary guest Object graphs. B/B+ pages
own bounded `_Chain` sequences, not the native indexed vectors and page-slot
arenas described by the pre-HPIR representation note. Tree occupancy and the
degree-eight policy remain unchanged: an ordinary page holds at most 15 keys.

The old page search used binary search, but each midpoint indexed a linked
sequence from its head. It reduced comparison count while repeatedly traversing
the same links. The actual B+ inventory profile attributed 12.2M HPIR instructions
to `_Chain::at` alone (58,796 calls). A single ordered link walk now finds the
lower bound; B+ child selection is the corresponding upper-bound walk. This
keeps O(log n) point operations because page size is bounded independently of
the tree size. General `_Chain::at` additionally starts at the nearer of its
existing two endpoints, rather than ignoring the backward links.

Read-only B+ descent no longer constructs a mutation path that it immediately
discards. `contains` searches for membership directly instead of constructing
an Option with the mapped payload. Mutation descent still retains its path for
split/merge repair, and `get` still returns the established Option. Layout,
ordering policy, aliases, key/value identity, page rebalancing, and immutable
membership snapshots are unchanged. There are no native container handles,
new runtime services, or artifact-format changes.

This is the same workload-sensitive trade-off documented by
[Rust BTreeMap](https://doc.rust-lang.org/std/collections/btree_map/struct.BTreeMap.html):
linear search is useful in small nodes with cheap comparisons. It is not a
claim that linear search is universally better. Research on
[B+ tree layout and small-node search](https://dbis.cs.tu-dortmund.de/storages/dbis-cs/r/papers/2023/cache-optimization/cache-optimization.pdf)
likewise motivates measuring the physical representation instead of counting
comparisons alone. We do not implement that paper's probabilistic re-layout.

## Controlled native execution

Use the same frozen Native AOT host from the first optimization commit,
`artifacts/benchmarks/head-optimization/candidate/msync` (SHA-256
`31ce956601fa0fb5f84d6848fab33ce44fec52ae167fb1abd6089ff7bafdc4d1`).
Prefix the original standard B+ inventory input with either old or changed
container source, binding the family locally. This isolates source algorithms
from simultaneous changes to compiler, allocator, and numerical execution.
It is a source-overlay mechanism experiment, not an unchanged-source product
comparison. Both O2 artifacts are compiled and bound before timing.

Linux x64/KVM, .NET SDK 10.0.403 Native AOT, logical CPU 10, telemetry disabled,
one warmup and 11 alternating AB/BA fresh-process pairs. Every execution checks
the frozen Python independent stdout oracle byte for byte and empty stderr.
CPU is child user plus system; wall includes process startup/load/execution.

| Source-defined inventory | Before CPU p50 | After CPU p50 | Median paired CPU | Before/after wall p50 | Median paired wall |
| --- | ---: | ---: | ---: | ---: | ---: |
| B+ tree, original 768 initial keys and 3,072 mixed actions | 117.93 ms | 93.16 ms | −20.27% | 124.58 / 98.06 ms | −20.29% |
| Same actions and independent map result, B-tree family | 110.31 ms | 95.31 ms | −13.54% | 112.51 / 96.92 ms | −13.32% |

A separate seven-pair custom-order control formats and allocates String keys
for every comparison (512 keys, 4,096 membership queries). Its paired CPU/wall
changes are −0.78% / −0.65%: the numeric benefit is not a promise for an
arbitrarily expensive policy, and this control supplies no regression evidence.

Separate diagnostics runs expose actual source-function work through the
existing `vm.function`, opcode/site, heap, and GC census, including function
identity and source ranges. No telemetry probe is inserted into the library
loop. The record-disabled product follows ordinary source calls.

| B+ inventory census | Before | After |
| --- | ---: | ---: |
| Guest calls | 760,951 | 395,979 |
| HPIR instructions | 29,861,219 | 15,286,062 |
| Machine-phase HPIR instructions | 28,727,666 | 14,169,770 |
| Guest objects allocated | 34,025 | 22,030 |
| Guest payload bytes | 1,202,650 | 813,826 |
| Collections | 6 | 4 |

These are profiled guest-work counters, not hardware retired instructions and
not additive exclusive time. Detailed telemetry timings are excluded from the
latency comparison.

A recording-off Callgrind replay of the exact bound B+ artifacts reduced
whole-process simulated executed instructions from 345,776,270 to 275,223,874
(−20.4%), matching the causal direction of the CPU pairs. Both outputs matched
the independent oracle. This is not a hardware PMU count.

## Independent journeys and observed existing gaps

`tests/Msync.EndToEnd/ordered_lookup_journey.py` passes BTree and BPlusTree on O0
source, O2 portable object, and source-free bound execution from an unrelated
directory. It compares all 745 mutation outcomes, sizes, membership queries,
and mapped values to Python's independent model. It also checks ordered final
entries, half-open range membership retained across alias-clear, case-folded
equivalence, NaN and signed-zero keys, both chain endpoints, sequential removals,
and null results for negative, past-end, fractional, NaN and infinite indices.
All six journeys also pass through the integrated Native AOT CLI's actual
public standard module, without an overlay; its receipt is
`containers/integrated-journey.json`. The saved half-open range is consumed
after alias-clear, so the check exercises retained membership across mutation.

A failing user comparator still prints its successful `ready` prefix once,
reports `E0300` with `ranges.at has no item at index 2`, and highlights the
original user callback expression. Its owning `hpir.execute` and host execution
spans retain the concrete cause and source range. The lower execution spans
inherit the baseline's absence of an explicit diagnostic-code attribute for
this unchanged range-failure producer; the terminal code remains stable.

The older full `btree_bplus_journey.py` currently fails on the unchanged native
baseline: its explicit `validate_walk` operation reaches `E0201` in
`_Chain::push` with a nullable previous-key carrier. Its staged-path assertion
also expects retired `ProjectAddress` disassembly. We do not count this as a
passed validator or weaken its checks. The new journey independently checks
external map semantics without calling this known-broken product inspection.
A proposed Heap leaf-sift elimination was not retained: the initial Range
constructor control already fails on baseline `E0204`, while the real scheduler
constructs an empty Type-based heap and would not benefit from that change.

## Receipts and reproduction

`artifacts/benchmarks/deep-optimization/containers/` retains source snapshots,
compiled B+ before/after payloads, identical oracle stdout, all paired CPU/wall
samples, detailed source-function census, real callback-error observations,
and the independent journey receipt. Typed probe scripts retain their original
`.temp/container-deep/` context in the snapshot; they are evidence, not product
dependencies. Final integrated testing uses the public module directly:

```sh
taskset -c 10 python3 tests/Msync.EndToEnd/ordered_lookup_journey.py \
  --binary artifacts/benchmarks/deep-optimization/candidate/msync \
  --output artifacts/benchmarks/deep-optimization/containers/integrated-journey.json
```

## 2026-12-01: eager Set snapshots without an intermediate chain

`Set.snapshot` previously walked the tree into `_Chain`, then walked that
intermediate chain again to materialize the returned Range. It now generates
exactly `self.count` values directly from the existing ordered successor walk
and eagerly materializes once. It neither invokes the order policy nor changes
its effects; membership is still captured before return, while Object elements
retain identity. No tree, key, page layout or serialized format changed.

The isolated algorithm comparison prefixes frozen before/after stdlib source to
the same original benchmark, compiles and binds outside timing, then runs the
same Native AOT host (`deep-optimization/candidate/msync`, SHA recorded). CPU10,
one warmup and 21 alternating process pairs, exact independent-oracle stdout:

| Set workload | CPU p50 before/after ms | Median paired CPU change | Whole-process Callgrind instructions before/after |
| --- | ---: | ---: | ---: |
| Reference window | 78.620 / 76.074 | +0.25% (flat) | 259,147,773 / 248,736,636 (−4.02%) |
| Broad expiration window | 115.842 / 100.584 | −14.56% | 375,504,832 / 322,347,876 (−14.16%) |

Reference wall paired change was −1.18%; broad wall paired change was −14.22%.
Whole-process Callgrind is simulated executed-instruction evidence, not hardware
PMU counts. Source-overlay latency isolates this algorithm and is not the final
integrated all-benchmark speedup. An observed Set profile removes 3,866 guest
objects (47,069 to 43,203), payload bytes fall from 1,295,444 to 1,109,836, and
collections fall from eight to seven.

A parallel direct B+ entries prototype was measured and removed: despite fewer
guest operations, its native whole-process instruction count was essentially
unchanged (275,536,685 to 275,764,221, +0.08%). The final production source only
changes Set snapshot. No flat-array B+ representation or special comparator
path was introduced.

`tests/Msync.EndToEnd/container_snapshot_journey.py` passes 15 public-module
journeys through integrated Native AOT `mature-jit/candidate-r4/msync`: O0 source,
O2 portable object and source-free bound execution for five cases. Number,
String and Object Set snapshots cover empty carriers, case-folded order policy
with unchanged comparator effects, retained membership after alias-clear and
retained element identity after mutation. Unchanged B+ controls check wrapper
mutation independence, retained Object aliases and membership after clear.
B+ Object entry values preserve their existing erased schema and require the
explicit record cast; the test does not silently strengthen that API.

Receipts: `artifacts/benchmarks/mature-jit/aggregates/snapshot/` retains frozen
before/final source, bound payloads, raw 21 pairs, compressed Callgrind/census,
stdout, source-overlay and integrated acceptance. The rejected B+ source is
explicitly labeled and its noisy preliminary latency is not claimed as a gain.

### Remaining bound B+ boundary

The actual unchanged B+ bound artifact through candidate-r4 executes 228,057,644
Callgrind instructions. Exclusive `Execute` accounts for 29.63%, generated code
12.70%, artifact rehydration 12.14%, `InvokeImport` 3.44% and `CopyArguments`
1.94%. Runtime census counts 33,480 machine entries and 21,246 AllocateObject
services; heap allocation itself is only 0.69% exclusive. This points to the
owning executor/service transition, not a different tree data structure or
malloc implementation. Any direct allocation bridge must preserve adopted VM
stack ownership, exact safepoint root publication, cancellation, source-aware
OOM failures and the existing census; duplicating allocation semantics inside a
second emitter is not justified. Raw profile and unchanged output are in
`aggregates/residual-r4/`.
