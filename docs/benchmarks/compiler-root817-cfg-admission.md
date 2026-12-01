# Root817 SimplifyCFG local-condition admission

## Evidence and scope

The exact published root817 Native image has SHA256
`817585917d8ce525c04ba306c8237efc56df7e675897853ba725a3b636acfe57`.
Its diagnostics are retained in
`artifacts/benchmarks/latency-continuation/unified/current-compiler/`.
Conditional threading performs 253 queries with 251 no-known-edge outcomes for
Set and 2,640 queries with 2,638 no-known-edge outcomes for B+. Each workload
threads only two edges. Diagnostic durations include detailed observation work;
they are not recording-disabled cost estimates.

The edge helper `ConditionalKnownValueOnEdge` rejects a condition whose
instruction is defined in the destination block before reading any predecessor
terminator. The non-PHI owner path nevertheless creates its collection and
repeats this same proof for every predecessor. The result is independent of
which predecessors exist. A local PHI is different: its incoming constants are
handled by a separate owner path and remain eligible for threading.

A small frozen-assembly probe runs the actual `Compiler.OptimizeLlvm` over the
real lowered checkpoints without modifying production code. A read-only trace
observer records branch identity, condition identity, its owning block and
incoming-edge count after common-sink checking, before the threading query. It
only admits a sample when the enclosing block span has one iteration, one
threading query, one no-known-edge outcome, and exactly the same branch,
condition and local ownership afterward. More complicated traces are excluded
rather than guessed. Overall query/no-known-edge counts exactly reproduce the
root817 Native diagnostics.

| Workload | All queries | No-known-edge | Proven unchanged local non-PHI queries | Incoming edges redundantly tested |
| --- | ---: | ---: | ---: | ---: |
| Set | 253 | 251 | 216 (85.4%) | 233 |
| B+ | 2,640 | 2,638 | 2,388 (90.45%) | 2,925 |

These are conservative lower bounds, not a claim that the whole SimplifyCFG
pass cost can disappear. They identify thousands of real repeated small
queries, not a synthetic allocation-only opportunity.

## Mechanism and discriminating controls

The owner now applies the existing edge-helper rejection once before allocating
or enumerating its known-edge collection. It returns the same false result and
retains the existing no-known-edge counter. There is no cache, mutation epoch,
pass omission, changed instruction ordering or relaxed threading rule. Local
PHIs retain their exact incoming-value path; values defined in a parent block
retain predecessor-edge proofs. Each decision is based on the current query's
actual owner, so no fact survives a later graph mutation.

Four controls execute the actual private owner method on real CFG objects:

| Counterfactual | Required existing result | Why it distinguishes the mechanism |
| --- | --- | --- |
| Non-PHI condition defined in destination | false / no-known-edge | Exactly the proof being hoisted out of the predecessor loop |
| Header induction changes; latch tests previous header result | false / no-known-edge | A backedge may carry the prior iteration's comparison, not the recomputed result |
| Definition moved to parent; parent edge tests that value | one threaded edge | Rejecting all non-PHI instructions would be wrong |
| Local PHI with true/false incoming constants | one threaded edge | Rejecting every locally defined instruction would be wrong |

All four baseline controls pass. The loop control follows the rationale in pinned LLVM
`SimplifyCFG.cpp:3631`: a predecessor may observe the value from a previous
loop iteration. Its header PHI increments on the latch, so predicting the next
header comparison from that old result would be incorrect. The candidate-focused checks additionally
require zero predecessor queries for the local non-PHI case, while admitted
parent/PHI controls retain their actual input counts and rewrite outcome.
Detailed owner telemetry distinguishes local proof admission, remaining
predecessor queries/edges and inspected PHI inputs. Recording-disabled execution
uses the existing null-map counter fast path; it creates no new observer state.

## Other examined paths

Root817 SCCP has only seven/six scalar-overdefined call revisits in Set/B+ and no
registered-intrinsic transfer metrics in these workloads. A terminal-result
call cache/guard would therefore address little demonstrated work here.
Likewise, ephemeral tracking visits only 26/38 instructions. Neither observation
justifies a new cache or blanket pass policy. The chosen change stays in
`LlvmSimplifyCfg.Conditional.Threading.cs`.

Raw actual-workload counts, function-level attribution, baseline controls,
probe source, assembly/checkpoint hashes and build logs are retained under
`artifacts/benchmarks/compiler-root817-cfg-admission/`. End-to-end artifact
identity, recording-disabled timing and source execution are checked by the
parent's combined optimizer validation, separately from these observational
counts.

## Candidate work-count validation

The combined candidate passes all six owner assertions across the four
counterfactual CFGs. Running the same real checkpoint probe reports:

| Workload | Local-condition proof admissions | Remaining predecessor queries | Remaining predecessor edges | PHI input slots tested |
| --- | ---: | ---: | ---: | ---: |
| Set | 217 | 32 | 22 | 9 |
| B+ | 2,405 | 231 | 709 | 8 |

Total queries and no-known-edge outcomes remain exactly 253/251 and 2,640/2,638.
The candidate admission count includes cases excluded by the conservative
before/after baseline witness filter. The admitted parent/PHI controls still
perform their original edge rewrite and report the actual tested inputs.

This combined Opt also includes the parent's direct SROA promotion, which
reduces temporary naming work. Post-O2 checkpoint bytes therefore differ in
function symbol-table unique counters and names; they are not used as an
isolated admission-guard output criterion. The guard has no IR or name writes.
The parent owns the exact final MSO/source oracle for the combined producer.
