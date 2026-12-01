# InstCombine nonzero proof-source admission at compact 7d635955

## Decision

The strongest observed residual proof repeat is failed dominating-condition
search for nonzero call arguments. It is a measured secondary opportunity,
not evidence for a broad KnownBits/proof cache or an established end-to-end
speedup. The parent selected the larger same-owner postdominator DFS reuse
first; no production implementation or new Native profile was made here.

## Exact input and work counts

Baseline Native image: `7d635955e2bae857c66c011b203882d61cfb8b71f4d1d8472180cd6b5dae2ad1`.
Sources and DLLs are frozen under
`.temp/latency-continuation/unified-cohort-compact/`.
Native source traces are in
`artifacts/benchmarks/latency-continuation/unified-cohort-compact/current-attribution/`.

Only outer `optimizer.pass.llvm-instcombine` metric dictionaries were summed;
visit/worklist dictionaries are nested delta observations and were not added
again:

| Work count | Set | B+ |
|---|---:|---:|
| Functions / iterations |39 / 39|105 / 105|
| KnownBits visits |161|176|
| KnownFP visits |20|168|
| Nonzero visits |564|2,433|
| Nonzero unknown |560|2,316|
| Nonzero proven / heap-result proofs |4 / 4|117 / 117|
| Dominating-condition use edges examined |2,345|15,288|
| Dominating-condition twenty-use cutoff |0|446|
| Dominating-condition successful proof counter |0|0|

Every function has one InstCombine iteration. The receipts do not support
another full-fixpoint optimization, a large KnownBits recursion problem, or
an assertion that poison/TTI dominates this input. No poison scan counter is
present in these pass snapshots; some APIs permit metrics-null calls, so this
absence alone is not a call-count proof for every poison helper.

Detailed diagnostics also have substantial observer work: B+ worklist spans
total 464.45 ms while visit spans total 81.60 ms. Current VisitWithTrace copies
the whole metrics dictionary before each visit and scans it afterward. The
477.30 ms detailed outer pass duration must not be presented as recoverable
proof-analysis cost or recording-disabled execution time.

## Measured source-admission coverage

A DLL-reference-only observer runs the frozen compiler and examines the actual
function after each Call visit carrying `value_facts.nonzero.dom_uses` delta.
It inventories potentially relevant opcodes and classifies nonconstant pointer
arguments without modifying the graph. The aggregate deltas exactly match the
Native trace counts above:

| Observation | Set | B+ |
|---|---:|---:|
| Call visits carrying dom-use work |279|1,453|
| Dom-use edges in functions with no ICmp/Trunc/integer-div/rem instruction |2,288 / 2,345|15,288 / 15,288|
| No such source both at pre-InstCombine DCE completion and query point |2,155 / 2,345|15,288 / 15,288|
| Dom-use edges in functions with no pointer ICmp |2,345 / 2,345|15,288 / 15,288|
| Nonconstant AS0 pointer arguments in those function snapshots |0|0|
| Nonconstant non-AS0 pointer arguments in those function snapshots |399|1,961|

The pointer argument inventory is once per function snapshot, not per query
and not a distinct-SSA-value count. Function opcode coverage is a query-point
observation, not a claim that an unimplemented conservative monotone feature
index would necessarily skip exactly those counts under every mutation.
Raw per-function data and observer source are durably archived in
`artifacts/benchmarks/compiler-instcombine-proof-sources/`; original execution
workspace: `.temp/compiler7-proof-owner/`.

## Exact necessary condition and owner invariant

`LlvmIntegerValueFacts.Context.cs:IsNonZeroFromDominatingCondition` can return
true through only these source branches:

1. A dominating direct load/store through the queried pointer, restricted to
   **address space zero**.
2. The queried value as an integer div/rem denominator, with valid context.
3. An ICmp excluding zero, whose user graph reaches a dominating branch edge
   (optionally through logical-and propagation).
4. An i1 Trunc of the queried value, again reaching a dominating branch edge.

Therefore, for a non-AS0 pointer, absence of ICmp, Trunc and integer div/rem
throughout the function is a sufficient *necessary-source rejection* for
this subroutine: its answer must be false, without scanning that value's first
twenty uses. Keeping the broader opcode set avoids relying on additional
well-typed-IR assumptions about pointer Trunc/division forms.

This must **not** bypass all IsKnownNonZero work: constants, assumptions,
heap/allocation/operator and recursive PHI/GEP proofs occur before this
dominating-condition subroutine and keep their existing behavior. AS0 pointers
retain the original path, because a direct memory access can prove them
without any comparison opcode.

A possible small owner model is a per-InstCombine-Work conservative capability
bit initialized from the entire function. A new qualifying instruction only
changes false to true; deletion never changes it back. Opcode is immutable,
so replacing operands of an already represented qualifying instruction cannot
invalidate a previously true bit. Every insertion owner must notify it,
including Builder.OnInsert **and RunCore's direct insertion of a returned
replacement**, not merely the builder callback. Incomplete RPO/visited-block
coverage during preparation must not silently omit a possible proof source.

This stores no semantic proof result, caller context or negative answer. It
has no per-value proof-cache invalidation problem, but it does require this
new owner capability to be threaded into the exact subroutine; that API scope
and expected small whole-source effect justify keeping it secondary.

## Discriminating acceptance before any adoption

- Non-AS0 argument, no qualifying opcode: baseline dom search returns false
  and the source-admission path returns the same false result.
- AS0 argument followed by a dominating load/store: retain its positive proof,
  despite no comparison opcode.
- Non-AS0 pointer compared against null on a dominating edge: retain the
  positive proof and exercise the indexed true branch.
- Nonnull assumption bundle or heap-result value with no comparison: preserve
  the earlier nonzero proof; reject an implementation that skips the public
  query wholesale.
- Start without a source and insert a qualifying ICmp through each insertion
  owner: capability must become true before the next query. A deletion keeps
  it conservatively true. Repeated first-twenty-use cutoff behavior remains
  unchanged on the non-admitted path.

If implemented later, compare exact optimized graph/producer annotations,
MSO bytes and independent stdin/stdout oracles, then a recording-disabled
Native same-input matched A/A cohort. Eliminating 15K edge inspections is not
by itself evidence for a significant whole-source improvement.
