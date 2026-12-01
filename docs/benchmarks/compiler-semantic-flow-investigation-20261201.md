# Semantic flow and return-scheme cost investigation

## Scope and evidence

This read-only inspection follows the combined Linux x64 Native AOT B+ source
profile in
`artifacts/benchmarks/latency-continuation/unified-cohort-parallel-verified/current-attribution/bplus-compile.inclusive`.
It does not change production code or claim a measured candidate speedup.

The recorded whole launch is 1,844.72M simulated instruction reads. Nonrecursive
inclusive entries include `Compiler.Analyze` 925.12M,
`HirFlowGraphBuilder.Analyze` 200.53M, `FlowSolver.Solve` 194.16M,
`HirTypeProjection.Call` 180.05M, and `SourceReturnShape` 177.28M.
Recursive call-tree entries have separate totals and are not additive with
these entries. The flow builder's post-solver replay and other overhead are
bounded by the roughly 6.37M difference between its entry and the solver,
about 0.35% of the whole launch. Replacing the final replay is consequently
not a high-value first intervention.

The detailed source trace has 226 flow preparations. One lexical body at
`msync-stdlib:///0.8.0/containers.msync:18696+248` occurs 53 times; the bodies
at `19715+739` and `46084+115` occur 20 and 17 times. This is not sufficient
evidence of duplicate work: different argument/capture contracts may require
different return schemes and flow facts.

## Existing mechanisms to preserve

- `SourceReturnShape` handles type constraints only, without executable
  publication or applying callee effects to its caller. A concrete scalar
  result annotation already bypasses fingerprinting, context construction,
  and body projection.
- Return-scheme keys include argument semantic types, known Booleans,
  denotations, eager-range state and required static input paths. Reusing
  schemes only by template ID would lose real inputs.
- `SemanticContext.QueryFork` already borrows parent facts through
  `SemanticFacts`; it does not eagerly clone every semantic dictionary.
- The flow solver already uses mutable facts within a block and freezes at
  publication boundaries. Its builder retains per-node incoming facts for
  `ProjectReturn`, reachability, and semantic reads. Dropping non-read points
  without accounting for return projection changes behavior.

## Rejected low-evidence key speculation

An initial inspection suggested canonicalizing unread captures in
`SourceReturnShape.SchemeKey`, as `InstantiateCore` already does before
specialization. Closer inspection does not establish a useful missed key:
`AppendStaticInput` already projects member facts through `Usage.FieldReads`.
An unread module Scope can contribute only its stable structural type, not
its complete changing heap. Runtime literals are not appended by that helper.
No actual same-template/same-demand key divergence was demonstrated, so this
is not an implementation target. The repeated lexical bodies alone do not
justify another cache or broader reuse.

`PrepareFlowCore.Place` also repeats `Subject`/`SchemePlace` lookups while
building and solving a flow graph. Its preparation-local place dictionary
could serve cached successful lookups, but the inspected profile does not
establish that lookup as a significant owner. It remains lower priority than
future callable-domain expansion and source return-scheme generation.

## c308 discriminator: avoid rebuilding discarded retype prototypes

The newer exact source profile at
`artifacts/benchmarks/compiler-semantic-front-c308/set-dedup-symbols.inclusive`
has 443.57M whole-launch instruction reads. Nonrecursive inclusive
`FlowRead` is 55.62M; `RetypeFlowValue` 55.00M; `ValueForType_0` 54.93M;
`ScopeForLayout` 53.84M. These are nested entries, not independent shares.

`RetypeFlowValue` first calls `ValueForType(type)` to construct an entire
recursive prototype of the projected schema. For each existing compatible
field, it then discards that prototype field and calls `RetypeFlowValue`
again, constructing another full prototype for the child. Even its existing
region-cycle test occurs after prototype construction.

A concrete simplification is a direct-schema path when `type.Shape >= 0`
and the input has an existing Scope. The canonical layout supplies field
names, admitted-null metadata and required field types without constructing
semantic field values. Recurse using the compatible existing fields, clearing
the same observations/known payloads as before. If any field is missing or
incompatible, lazily construct the original complete prototype once and use
its exact default field value, preserving shared defaults and recursive
placeholder behavior. Keep the existing general path for alternative-only
schemas or inputs with no Scope. Move the existing active-region revisit
check before prototype construction, after storage-constraint adjustment.

This changes no cache contract, borrow ownership or alias identity. Counters
for direct-layout projections, avoided full prototypes, fallback prototypes,
and region-cycle returns would discriminate its actual applicability. Exact
Set/B+ emitted artifacts and mutable/recursive structural-view user journeys
are the useful acceptance evidence; the above profile establishes a target,
not an already-measured implementation gain.
