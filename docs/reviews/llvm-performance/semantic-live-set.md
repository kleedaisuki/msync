# Compiler phase roots and semantic live-set ownership

## Context and decision

The exact B+ Native AOT full-source profile after scalar promotion (`63d6…`)
contains 1,900,379,489 instruction reads. Analyze accounts for 923,834,108
inclusive and OptimizeLlvmCore 623,595,540; recursive semantic symbols can exceed
the whole-process total and must not be summed. GC1 accounts for 504,936,372
inclusive. These facts identify meaningful work and collection placement, not
an unspecified memory leak or a reason to tune collection policy.

Durable probe sources, raw snapshots, route comparisons, exact object hashes
and independent native stdout/stderr are archived in
`artifacts/benchmarks/compiler-semantic-live-set/`.

The question here is whether obsolete semantic owners survive into lowering
and optimization, or whether the semantic live set belongs to active analysis.
Source inspection plus bounded weak-reference and cache-census probes answer
these as separate questions. Development probes are under
`.temp/compiler-live-roots/`, reference frozen managed DLLs only, and do not
rebuild the product or collect another large profile. Forced collection is
used only inside development observers to establish reachability; it is not
a proposed product operation or a latency measurement.

## Ownership graph

`Compiler.Analyze` creates SourceBinder/BoundProgram/HirBuilder and a
SemanticAnalyzer. The analyzer owns entryState, published FunctionInstance
cache and an InstantiationWorkspace with a distinct query-instance cache.
`FreezeSealed` returns owned immutable HIR arrays, not a reference to the
builder or analyzer. The static StandardSourceCatalog intentionally retains
Lazy standard-library source strings and parsed Documents for reuse.

`LlvmHirLowerer.Lowering` owns the HIR module and lowering scratch during the
Lower invocation. Its result exposes the concrete NativeCodeType/Layout lists,
not the LlvmNativeMetadata object that holds HIR. SourceFunctionInfo and
TemplateFunctionInfo carry IDs, strings and integer lists, not semantic
contexts; runtimeCalls values are an enum, not retained callbacks. No returned
LLVM-graph backedge to SemanticAnalyzer/BoundProgram/HirBuilder was found.

## Boundary weak-reference observations

On fresh B+ source with SHA256 `61a15e3f…`, a NoInlining managed probe records:

| Explicit retained result | Reclaimed semantic owners | Managed live bytes after collection |
|---|---|---:|
| Sealed HIR | Binder, BoundProgram, HirBuilder, analyzer, entryContext, query workspace |2,791,264|
| LLVM graph after lowering helper returns | All above and sealed HIR |8,493,120|
| HPIR program after optimizer/codegen helper returns | All above and LLVM graph/context |2,678,048|

Receipt: `.temp/compiler-live-roots/bplus.jsonl`. This rules out a result-object
retention chain; it does not by itself establish the liveness of arguments in
the real nested product call stack.

The complementary actual `Compiler.LowerHpir(Analyze(...),trace)` route still
has a live sealed-HIR WeakReference at first SROA completion **and at Optimize
completion**, although every semantic analyzer/builder/workspace reference is
already dead. Live bytes are 9,296,680 at first SROA and 7,841,464 at Optimize
completion in this observer. Receipt: `bplus-product-route.jsonl`. This is a
concrete phase-call-stack lifetime, not a graph cache. A source-only NoInlining
AnalyzeAndLower helper that returns the graph before Optimize/Codegen is the
small counterfactual to test. Native AOT timing/GC effects require the root's
actual frozen image comparison; the managed forced-collection values are not
an estimated speedup.

A matched original-nested versus proposed split helper control is retained in
`RouteComparison.cs` and `route-comparison.jsonl` under the same probe directory.
It warms standard source parsing, then uses NoInlining AnalyzeAndLower returning
only the graph before the same Optimize/Codegen operations. The split path
itself has no GC calls, null assignments or cache clearing. Only its development
observer performs collection to establish roots. Both routes emit identical MSO
bytes for fresh817 Set and B+ inputs. At first SROA and Optimize completion,
original HIR remains alive and split HIR is dead:

| Observer point | Set original → split live bytes | B+ original → split live bytes |
|---|---:|---:|
| First SROA completion |3,958,296 →3,685,232|9,389,424 →8,582,656|
| Optimizer completion |3,717,664 →3,358,696|7,905,488 →7,093,848|

This isolates approximately 0.81 MB of avoidable B+ phase-call-stack roots in
this managed control. It does not imply a corresponding Native AOT wall-time
improvement; production scope/liveness and natural collection placement still
belong to the root's integrated image measurement.
Both raw MSO routes additionally run on the exact 63d6 Native image with real
corpus stdin and byte-match independent Set/B+ stdout, exit 0 and empty stderr.

## FunctionInstance owner census inside Analyze

At every `compiler.semantic.freeze_summary` completion, the probe reflects
the analyzer's published cache and queries.Instances independently. All 110
completion observations and the final snapshot are retained in
`.temp/compiler-live-roots/bplus-census.jsonl`. High-water marks are maxima
over snapshots, never sums of cumulative nested values:

| Owner | Published instances | Query instances |
|---|---:|---:|
| Entries |104|6|
| Summary Objects entries |409|16|
| Summary Cells entries |1,785|35|
| Summary Indexed entries |0|0|
| Top-level WriteEvents entries |66|0|
| NestedInputs entries |297|1|
| Unique reachable SemanticValue objects |4,150|206|
| Unique reachable SemanticScope versions |1,051|29|
| Unique reachable SemanticCallable objects |2,764|198|
| Unique reachable SemanticWriteEvent objects |425|0|

The observed final counts equal the high-water marks. The reachable-object
walk follows actual summary roots, collections, tuple fields and semantic
records by reference identity; it finds no SemanticContext or SemanticAnalyzer
backedge. Unique counts are separate per owner and may overlap across caches;
do not sum them as a global unique-object count.

The accountable active-analysis owner is therefore **published specialization
summaries**, not an accumulating query-cache history. BuildInstance reserves
promises before recursive analysis; FreezeSummary traverses result, formal
arguments/captures, capture cells and exported effects, then retains reachable
Objects/Cells/Storage/contracts. Removing these summaries indiscriminately
would break recursive promises, repeated specialization reuse or projected
effects/aliases. A larger live-set redesign must distinguish still-needed
formal summaries from shared/obsolete scope versions while retaining those
contracts. Merely clearing the six-entry query cache or adding Dispose at the
phase boundary does not address the measured owner population.

## Native source-frame counterfactual: rejected

The proposed source-only boundary was implemented and built as a two-file
counterfactual over exact Native control `63d6b5c3a60aa417e39cccb4faf9721d6fc78a78e4cca989b9ce587893408480`.
It added a cold `NoInlining AnalyzeAndLower` helper and routed source compilation
through that helper before Optimize/Codegen; explicitly supplied HIR kept its
old route. The experimental Native image is
`4e5183f023a609f09771f4c381873ad8f92e9cc8aedcaa188bebdf7b546d5037`.
SDK 10.0.403, target x64, dehydrate, optimization and method-body-folding knobs
match the control. No product GC calls, null assignments or cache clearing were
introduced.

This change is **not retained**. A randomized 24-block A/A+A/B Native source
compile comparison on CPU 6 (two warmup blocks, seed 81763) found:

| Workload | Candidate paired CPU / wall change | Identical-image A/A CPU / wall change |
|---|---:|---:|
| Set | −0.40% / −0.12% | +0.55% / +1.16% |
| B+ | −0.93% / −1.35% | −1.06% / −0.72% |

The candidate improvement does not exceed the identical-image control noise.
A separate recording-disabled B+ whole-source Callgrind comparison gives
1,901,237,440 → 1,903,018,425 total instructions (+0.094%); GC1 inclusive
506,574,655 → 507,321,857. There is no demonstrated natural Native GC saving.
The first profile ran on CPU 7; during the last candidate profile all threads
were moved to CPU 6 after another agent reported a CPU 7 timing collision.
Profile elapsed times are not used; that agent invalidated its overlapping warm
cohort. The randomized unprofiled source compilation cohort stayed on CPU 6.
These tiny instruction differences are not characterized as a demonstrated
regression either: the evidence simply does not warrant a forced frame boundary
or extra product entry point.

The experiment passed exact source→MSO equality, independent Set/B+ source and
object execution with real stdin, and byte-identical actual CLI E0100/E0203
failure excerpts, ranges, related declaration and exit status. Detailed trace
recorded the source boundary event and unchanged owning compiler phases. These
checks establish equivalence, not performance value. Both product files were
restored exactly to the frozen control after the measurement; the original
three retained scalar-SROA/CFG optimizations are unchanged.

This distinguishes managed reachability from the production question. The weak
reference probe uses detailed observers and forced full collection, which can
change inlining, stack-root lifetime and collection generation. A smaller live
root set in that control does not establish a lower natural Native invocation
cost. The useful larger follow-up remains accountable published specialization
summary storage during Analyze, with its exact census above—not an unproven
cross-phase semantic-workspace leak.

The complete negative-result receipt, scripts, experimental two-file source,
Native image, full-source profile, source/object oracles and CLI failure output
are retained in `artifacts/benchmarks/compiler-source-frame/`.
