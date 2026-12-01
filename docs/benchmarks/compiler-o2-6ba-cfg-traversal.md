# LLVM CFG traversal representation: current6ba

## Why this path

Recording-disabled replay of the current6ba lowered checkpoints uses the
published Native image `artifacts/benchmarks/latency-continuation/candidate-final/msync`.
This is the current producer, not an earlier Set checkpoint: its whole optimizer
instruction counts are 125,100,807 for Set and 664,634,309 for B+. The respective
predecessor-iterator self costs are 841,815 and 7,287,586 Ir. General use-iterator
self costs are 866,990 and 6,195,381 Ir. Thread-ID access across all iterator
owners costs 1,788,352 and 11,668,704 Ir. The last row is broad attribution, not
an exclusive predecessor cost or a predicted speedup.

The predecessor operation nests an IEnumerable iterator over another use-list
iterator. High-frequency callers include single/unique predecessor queries,
SimplifyCFG, inverse dominator traversal and EarlyCSE. The implementation removes
iterator layering and uses concrete value ranges in these hot owners. It does
not cache CFG edges or proofs, change pass selection, deduplicate parallel edges
or change scheduling. The exact mutation contract is documented in
[the local CFG design](../design/llvm-local-cfg-port.md#allocation-free-predecessor-edges-2026-12-01).

## An allocation regression found and removed

A small actual-assembly control enumerates the same two parallel CFG edges
10,000 times after 1,000 warmups. It reads current-thread allocated bytes before
formatting/console output, with .NET 10.0.14, tiering disabled and CPU 4. Every
reported traversal count is exactly 20,000. Earlier frozen Core/Optimization
assemblies have the same baseline method bodies; they are representation
controls, not whole-compiler current6ba timing comparisons.

| Public compatibility path | Original B/traversal | Intermediate B/traversal | Final B/traversal |
| --- | ---: | ---: | ---: |
| Uses | 48 | 64 | 48 |
| Users | 96 | 64 | 64 |
| Predecessors | 104 | 96 | 72 |

Wrapping the already-minimal public Uses yield loop around a value enumerator
increased its heap iterator state by 16 bytes. That change was rejected after
measurement; the original Uses body remains unchanged. Users removes its inner
Uses iterator. The public Predecessors wrapper walks the shared concrete use
range directly: carrying the complete predecessor enumerator inside another
yield iterator needlessly duplicates Current and metric state. Both public
IEnumerable signatures remain unchanged. The final public paths reduce Users
allocation by 33.3% and Predecessors allocation by 30.77%, without regressing
Uses. Internal concrete predecessor traversal and both predecessor helpers
allocate **zero bytes** in the warmed 10,000-iteration focused check.

These allocation controls guide the representation choice. They do not claim
an equivalent end-to-end speedup; matched real checkpoint emissions and Native
replay timing belong to the combined current6ba optimizer result.

## Compatibility and focused validation

The shared Core value enumerator reads the head on first MoveNext and reads the
current use's Next only on resume. This preserves current-use removal, removal
of the next edge, later head insertion and even retargeting the yielded use into
another nonempty list. A predecessor Current captures the original parent at
yield, even when the terminator is subsequently moved. Exhaustion and disposal
remain sticky. Duplicate branch and switch edges retain their exact order and
multiplicity; single-edge and unique-source predecessor queries remain distinct.

The final Core/Optimization assembly pair passes 42 focused traversal/counter/
allocation expectations, 234 dominator mutation comparisons and 216 dynamic
mutation comparisons. Scope-owned counters record actual walks, edges, empty/
exhausted traversals and short-circuit disposal. Recording-disabled traversal
performs no dictionary work. No shared graph cache or ambient observer is added.

Raw current6ba baseline Callgrind files, the three frozen representation
controls, probe source, exact DLL/image hashes and focused logs are retained in
`artifacts/benchmarks/compiler-o2-6ba-cfg/`. The public controls use the same
source with references to each frozen Core/Optimization pair. See `index.json`
for exact identities and environment; the main Native timing is deliberately
kept separate from this component-allocation receipt.
