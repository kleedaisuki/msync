# Terminal type resolution: remove graph machinery from leaf queries

## Scope and selected result

The control is exact Linux x64 Native AOT image
`c3080c857b922e7e97aad6269a69118a6937ef57d3ad6e41bda55f717027ced4`.
The frozen source is `instcombine-retained-scratch/source`; the experiment
preserves that tree and changes only `SemanticAnalyzer.RecursiveTypes.cs`.
The selected Native image is
`5a0e39d82472f5a851fc7538a14f37297d81ce951e66e22fa214e8b725319f76`.

`ResolveHirType` previously allocated its recursive display closure and active
shape dictionary for every query. Even a shallow-resolved primitive/function
leaf then allocated a visited set to establish that it has no graph edges.
The new wrapper performs the same initial shallow resolution and returns a
closed terminal immediately. Graph edges remain exactly the old walk's Shape,
Element and Alternatives; signature/concept resolution remains at its original
owning boundaries. Open parameters still enter the original graph walk.
The same terminal admission follows witness availability and shallow resolution
inside that walk. There is no result cache, mutation epoch, changed typing rule,
new artifact format, or skipped witness/query resolution.

All producer writes to `SemanticContext.Substitutions` name open type-parameter
keys. A closed result of the existing shallow resolver is therefore stable;
this is the actual producer contract, not an additional runtime validation.
The new `type.resolve.terminal`, `graph`, and `graph_terminal` counters attach to
the existing owning compiler observations rather than allocating a new span for
every trivial query.

## Native latency and executed work

Fresh processes use recording off and CPU 6. Every invocation checks exit,
empty stdout/stderr and the emitted MSO digest outside timing. Both images
compile the exact same source/path and produce byte-identical artifacts.
The smaller Signal source is an actual neutral cell in the earlier broad
application screen, not an invented arithmetic microbenchmark.

| Workload | 31 alternating AB/BA CPU / wall | Independent randomized A/A+B CPU / wall | Same-image A/A CPU / wall |
|---|---:|---:|---:|
| Set source | **−4.04% / −3.92%** | **−5.54% / −5.43%** (31 blocks) | −2.33% / −2.62% |
| Signal source | **−3.92% / −3.58%** | **−5.19% / −4.39%** (31 blocks) | +0.39% / +1.59% |
| B+ source | −0.56% / +0.38% | −7.36% / −9.06% (16 blocks) | −4.53% / −5.57% |

B+ user latency remains small/mixed across these separate cohorts; do not
advertise the shorter repeat as a robust 7% gain or pool unlike cells into a
single score. Set and the smaller Signal repeat in a beneficial direction.
Other builds/VM activity was present on separate assigned CPUs, so CPU, wall,
order, all samples and true A/A controls remain available.

Recording-disabled complete Native source compilation instruction reads are
443,570,579 → 430,432,731 on Set (−2.96%) and
1,823,143,980 → 1,763,469,993 on B+ (−3.27%). These are simulated executed
instructions, not elapsed-time shares. Independent managed Analyze allocation
controls on frozen assemblies are:

| Workload | Control → selected allocated bytes | Change |
|---|---:|---:|
| Set | 17,739,952 → 16,292,768 | −8.16% |
| B+ | 82,027,496 → 75,449,344 | −8.02% |
| Signal | 1,725,464 → 1,485,920 | −13.88% |

These allocated-byte results are not peak/resident memory or Native latency.
Finalized HIR node/function counts remain 4,200/39, 8,461/105 and 469/9.

## Actual decisions and correctness

Detailed Native observations report:

| Source | Direct terminal queries | Graph queries | Terminal queries within graph |
|---|---:|---:|---:|
| Set | 3,926 | 508 | 13 |
| B+ | 17,016 | 2,145 | 16 |
| Signal | 663 | 16 | 0 |

The counts retain real ownership, including instantiation, flow solving,
standard-module analysis, summary freezing and plan application. The unchanged
source/object/bound programs execute real corpus stdin with independent stdout
oracles in both off and automatic machine execution. Actual CLI diagnostics
preserve byte-identical E0203, E0202 and E0214 excerpts, exit outcomes and owning
failure causes, followed by successful same-REPL recovery.

An independent [direct-method audit](../../artifacts/reviews/semantic-scalar-type-resolution-20261201/README.md)
runs the same 14 discriminants on control and candidate: closed/nullable
identity, open aliases, unresolved parameters, missing/present witnesses and
RequiredAt, Range/alternative order, recursive payloads, circular-query failure,
and recovery. No fallback or relaxed diagnostic policy is introduced.

## Attribution which led here, and a rejected candidate

The fresh c308 Set profile initially attributes 55.0M inclusive instruction reads
(12.4% of the launch) to `RetypeFlowValue` and nearly all of that to full type
prototype construction. A direct-shape/lazy-default candidate is semantically
sound and preserves Native MSO bytes. However, the whole launch falls only
443.57M → 439.23M (−0.98%), and its first 15-pair user timings are mixed. Much of
that large owner entry was naturally positioned GC rather than removable
prototype work. The candidate is retained as `rejected-retype.cs`, not selected
or combined with the terminal resolver.

A single managed gc-verbose capture then records twelve actual Analyze calls
on the unchanged B+ input, with tiering disabled identically to the allocation
control. All 9,222 allocation ticks carry stacks; their allocation weights total
1,017,706,384 B. Disjoint nearest-compiler-frame weights include
ResolveHirType 30,699,960 B, its NeedsResolution 37,411,328 B and ResolveGraph
19,828,640 B (87.94 MB combined). This is sampled allocation attribution, not an
exact object census or a Native performance sample. It identifies the repeated
terminal-query graph machinery which the selected small change removes.

## Artifacts and integration

Exact source SHA-256:
`3934373fb1798bd08e096cd42c408605b0c18c253d53784f45c8beaef3623b44`.
The selected source is ported to the shared worktree; the rejected retype file
and all cache/prototype experiments remain outside production.
Raw inputs, source archive, Native image/debug file, traces, complete timings,
allocation capture/reader, typed reproducers and digests are under
`artifacts/benchmarks/compiler-semantic-front-c308/`. The parent combines this
single-file overlay with other accepted work and owns final integrated Native
acceptance; this workstream makes no combined-image speed claim or commit.

## Follow-up on 95e1033a: existing closed-export proof reuse is rejected

The next integrated control is Native executable
`95e1033a4639eab5a8bed90a05efa28445df8802b1fb02e07070c0454a67bdd6`.
Fresh B+ compilation on that image executes 1,693,853,561 instruction reads;
ResolveHirTypeGraph still owns 67.38M inclusive and SourceReturnShape 161.82M.
The actual source snapshot is cloned independently, with the three temporary
optimizer Hoist/Branches files reconciled to their shared production versions;
the parent's source is not modified.

A five-line counterfactual queries the **existing** analyzer-owned
`exportTypeParameters` table after unchanged shallow resolution. A false entry
already proves a graph has no open parameter on the same Shape/Element/
Alternatives edges. It reuses that fact without a new cache, a new scan or
context-dependent admission. Actual Native decisions skip 269/508 Set graph
queries, 934/2,145 B+ graph queries and only 3/16 Signal graph queries. A separate
[actual-method review](../../artifacts/reviews/semantic-closed-export-reuse-20261201/README.md)
preserves result Type IDs, misses, open-context rebinding, cycles and witness
requirements on both control and candidate.

Correctness is insufficient for selection. All 31 recording-off pairs produce
identical MSO bytes, and exact CLI diagnostic/REPL recovery checks pass, but
Set paired CPU/wall changes +1.98%/+1.56% and B+ +3.10%/+3.00%.
Signal's apparent −11.95%/−12.46% cannot be explained by three skipped graph
queries and is not promoted as a causal result. On B+, the whole-launch
instruction count increases from 1,693,853,561 to 1,779,661,968 (+5.07%).
The inclusive GC1 count increases 430.94M → 521.31M while Analyze remains
nearly flat (825.08M → 823.21M) and OptimizeLlvmCore rises 551.64M → 599.39M.
This identifies collection-position/liveness as a material confounder, not
new optimizer transformation work or proof that cache lookup itself costs
those instructions. No CPU/latency gain on the dominant source workloads
justifies promoting the extra admission.

The extension is **not ported**; the selected production source remains
SHA-256 `3934373fb1798bd08e096cd42c408605b0c18c253d53784f45c8beaef3623b44`.
Counterfactual source/image, source-stage profiles, actual admission traces,
all timing samples, MSO digests and smoke receipts are retained separately in
`artifacts/benchmarks/compiler-semantic-front-next/`. No further version or
additional cache is inferred from this negative result.
