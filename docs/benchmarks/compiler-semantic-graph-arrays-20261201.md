# Source semantic callable-graph projections

## Scope and causal attribution

The control is Linux x64 Native AOT image `664b81158bde…` and the frozen
source in `.temp/latency-continuation/unified-cohort-parallel-core/source`.
The real Set and B+ inputs are unchanged source fixtures from
`unified-cohort-compact/current-attribution`.

The B+ recording-disabled Callgrind launch has 1,844.72M instruction reads;
`Compiler.Analyze` owns 925.12M inclusive. `EnrichFutureDomains` owns 347.29M,
but this is not all graph reconstruction in that method: `FutureCallables`
contains 253.75M and `BoundCallableWrites.Resolve` 177.65M. These are nested,
not additive. The resolve owner repeatedly evaluates Scope/function points-to
projections as its source-owned call/write graph reaches a fixed point.

`ScopeValues` already takes unique snapshots at every location set and builds
unique results at each combining source. The old outer `Distinct().ToArray()`
therefore repeats work over singleton, location, empty and child projections.
`FunctionValues` declares `IEnumerable` while returning an array in every
branch, which causes block/return callers to copy the same completed child
again. The candidate makes array ownership explicit and moves Scope union
work to exactly the branch/member/call producers which require it.

The final terminal variant additionally returns known singleton/set/empty
projections before constructing their recursive active-set entries. Those node
kinds have no recursive query edge, so they cannot be active ancestors. All
recursive producers retain the original cycle truncation and traversal order.
There is no cross-query cache, changed fixed-point order, skipped reachable
body, weakened callable identity or merged closure environment.

## Discriminating controls

Two earlier candidates were retained as separate counterfactuals, not combined
with the array change:

- A single reference+storage-owner memo in future-domain enrichment removes
  nested dictionaries and avoids its scalar-path display closure. Managed
  allocation is effectively flat; B+ inclusive Analyze instruction reads fall
  about 2.4%, but the complete launch increases about 0.84%. Its 15-pair native
  B+ CPU observation is faster while Set is flat. This is not sufficient to
  prioritize it over the structurally demonstrated graph work.
- A no-source-write admission in `FutureCallables` preserves current known
  choices rather than rediscovering the initializer. Static review found no
  semantic defect, but Native instruction/managed allocation controls are
  effectively flat. The bulk of the graph cost remains its one fixed-point
  solve. This branch is not selected for production.

The first array-only managed Analyze control lowers allocation from
19,627,416 to 18,556,608 bytes on Set (−5.46%) and from 89,261,744 to
83,223,768 bytes on B+ (−6.76%). Finalized node/function counts remain
4,200/39 and 8,461/105. These are managed allocations, not Native AOT process
latency or resident memory. Separate processes use randomized string hash
seeds, so HIR byte digests across CLR processes are not treated as an oracle;
actual Native CLI comparisons require byte-identical emitted MSO artifacts.

Native timing, final terminal measurements and owning-phase counters are
recorded below. Raw prior controls,
Native source/build receipts and modern source/MSO/bound journeys are under
`artifacts/benchmarks/compiler-semantic-enrichment-20261201/`.

## Dependency-aware fixed-point root reuse

A separate candidate keeps the original fixed-point iteration and evaluation
order, but memoizes complete root Scope/function projections. Each cached result
owns its array snapshot and the identities/counts of the actual Scope/function
sets read while evaluating it. These sets only grow during one
`BoundCallableWrites` generation; they are neither replaced nor cleared. A
changed dependency count invalidates the result, including an earlier empty
answer. Growth of an unrelated set does not cause a redundant reevaluation.

Only an outer query with no active projection tracker can publish a cache
entry. Nested queries keep their original fresh or inherited active set and
record reads into that root's tracker; no ancestor-truncated partial subquery
result becomes a cache entry. Both location-set getters own dependency recording,
covering recursive function results, member receivers and called-template
results. There is no semantic-context/caller cache and no cross-generation state.

This applies the standard unchanged-input principle from
[Clang's dataflow introduction](https://releases.llvm.org/18.1.6/tools/clang/docs/DataFlowAnalysisIntro.html)
to source points-to queries while preserving this solver's existing iteration
and discovery order. It does not import a new global dataflow framework or an
incremental-edit analysis. Broader points-to research such as
[incremental CFL reachability](https://cgi.cse.unsw.edu.au/~jingling/papers/cc13.pdf)
uses different context/reachability representations; those are not needed for
this bounded generation-local reuse.

The managed Analyze allocation control is 17,416,792 B on Set and 79,202,000 B
on B+ (−11.26% and −11.27% versus the frozen control). Node/function counts remain
unchanged. This figure includes the terminal/array changes as well as root reuse;
it does not attribute the entire delta to the cache. Exact Native performance
and whole-launch instruction evidence decide whether this candidate is selected.

## Selected minimal producer and Native result

The selected production overlay is the terminal/unique-array change only.
The cross-round dependency cache is **not selected**: correctness and lower
allocation do not justify extra persistent structures with the observed Native
latency. The nonselected source/binaries remain counterfactual artifacts.

| Recording-disabled owning measurement | Set control → terminal | B+ control → terminal |
|---|---:|---:|
| Managed Analyze allocated bytes | 19,627,416 → 17,741,888 (−9.61%) | 89,261,744 → 81,834,040 (−8.32%) |
| Native whole-launch instruction reads | 451,384,183 → 443,504,372 (−1.75%) | 1,844,723,323 → 1,833,305,166 (−0.62%) |
| Native Analyze inclusive instruction reads | 271,511,043 → 262,879,491 | 925,120,379 → 882,402,032 |

The native figures include naturally positioned managed collection. In particular,
a collection moving between semantic and middle-end intervals can change their
inclusive counts without changing the optimization rules. Neither phase changes
nor recursive inclusive entries are added together or presented as elapsed-time
shares. Byte-identical Native MSO outputs and semantic/alias behavior are the
external contract.

User-visible source compilation remains **near parity**, not a significant
source latency win:

| Exact Native cohort | Set paired CPU / wall | B+ paired CPU / wall |
|---|---:|---:|
| Alternating AB/BA, 31 pairs | +1.66% / +1.72% | −0.47% / −0.40% |
| Independent randomized A/A+B, 31 Set / 24 B+ blocks | −0.90% / −0.36% | +2.69% / +2.72% |
| Same-image A/A in that second cohort | −1.50% / −1.78% | +3.19% / +2.36% |

These separate cohorts show no reproduced large slowdown and do not establish
an invocation speedup. They justify the smaller producer as removed allocation
and executed work, not the larger cache. On that cache, paired CPU/wall is
+3.08%/+2.42% for Set and +1.58%/+1.58% for B+, despite lower marginal p50s.
Its whole B+ launch executes 1.818B instructions versus the selected terminal
producer's 1.833B; that slightly lower count does not yield better user latency.
The smaller array-only counterfactual has an even lower 1.778B launch; this
variation reinforces why instruction counts alone do not choose a product.

Modern callable source journeys use
`tests/Msync.EndToEnd/callable_graph_journey.py`: captured factories, same-name
independent fields, copied closures, alias writes, branch/call/return projections,
transform callback snapshots and unreachable writes execute through source,
portable MSO and bound MEXE under O0/O2 and off/auto. The selected Native
producer passes all 144 route observations. An actual failure/recovery journey
preserves byte-identical E0203 excerpts, callable replacement across REPL
submissions, rejection of the later wrong call and subsequent successful reuse.
The old `tests/HirCallableDomains` still names retired Interpreter/Artifact APIs;
its failed build is not counted as coverage for this HPIR change.

The final telemetry correction reports per-graph query deltas, not pre-graph
lifetime counts, and retains source identity plus fixed-point rounds, graph
sizes, terminal/no-value decisions and actual query counts. This observation-only
correction is compiled and checked separately before the parent combines the
source into its final Native image; it does not change graph evaluation.

### Final source and telemetry acceptance

The exact selected source SHA-256 is
`8043ce5f3fb64c9eacbf99daff8b79e09a58f37acd89ce59c59f24952a375f6d`.
It is ported to `src/Msync.Compiler/Semantics/BoundCallableWrites.cs`.
The final correction changes only observation deltas and a rationale comment
relative to the measured terminal Native core. The corrected compiler DLL is
`75cfa945afa4670f672aed681eea70a9c4cabbe70d5a5337b5ca36b5371d89f6`.
It passes the same 144 CLI route observations under an explicitly recorded CLR
host; those correctness observations are not Native timing samples.

Actual public `Compiler.Analyze` trace records on that DLL confirm source,
parent ownership, successful outcome and the detailed branch counts. Per-graph
Scope queries are 6,619 for Set and 26,943 for B+, excluding the 21/37 queries
made before the solve. Function queries remain 7,007/21,370. Actual terminal /
no-value decisions are 3,482/1,354 Scope and 3,816/993 Function on Set, and
16,453/2,442 Scope and 3,400/2,501 Function on B+. Fixed-point rounds remain
8/9. Receipts are `final-*-graph.json` and `final-managed-journeys.json`.

Two infrastructure mistakes are excluded from acceptance: running native-startup
telemetry from an AOT-configured CLI DLL under CLR attempts the unavailable
`__Internal` native entry, so the final counter check uses an ordinary CLR API
host instead. Initial reference resolution copied the earlier array DLL into
that host; explicit final-DLL hashing identified and corrected this before the
successful records above. Empty/failed trace outputs are not presented as valid
compiler observations. No product workaround or semantic fallback was added.
