# REPL compiler snapshot fusion

The Native control is `f008b9f7e47ca9e7f62836ee0a9b7437dfb429f9dbe188fdacebcd0af67b1f31`,
`artifacts/benchmarks/cache-continuation/candidate-final/msync`. This is an
executable SHA-256, not a Git revision: the authoritative dirty worktree includes
the preceding compiler/runtime performance work. This refinement owns HIR
snapshot construction and accepted-session structural description indexing;
console transport, editor lexing and guest execution changes are separate.

## Observed repeated work

A separate detailed recording of 16 real Native fixed and growing REPL
increments retains the default shell prelude. Each result is checked against
its exact expected integer. A late fixed submission emits one executable
function and twelve LLVM instructions, but semantic HIR first clones 4,727
nodes, 4,384 edges and 292 templates, then seals them to 2,847 nodes and 2,551
edges. Its `compiler.analyze` allocates about 478 KB: the unsealed freeze accounts
for 248 KB and subsequent sealing 209 KB. The retained templates are legitimate
semantic roots, not unused functions that should be disabled. Historical
abandoned construction grows even when the visible export count stays fixed.

The solution removes the intermediate full-arena copy, not the sealing pass.
`SemanticAnalyzer` asks the builder for a sealed snapshot directly. The shared
sealer reads either immutable module arenas or builder arenas synchronously,
marks exactly the same function/template/capture roots, numbers live IDs in the
same order and materializes one owned immutable result. Scope allocation-site
preparation still happens first. Metadata arenas, source text, exported
identities, session dispatches and snapshot node-key relocation all retain their
original meaning. No mutable list backing escapes into a published snapshot.

Public `HirBuilder.Freeze`, `HirSealer.Seal` and `HirSealer.Compact` retain their
contracts. In particular sealing an already canonical immutable module still
returns that original module when no map is requested. There is no session-only
weaker IR, skipped validation, removed template body or alternate lowering path.

## Managed component attribution

The old `tests/Performance/ReplSession` probe depended on retired `Module` /
`ExecutionSession` APIs. It now runs the actual `CompilePhysical` →
`HpirExecutionSession.Execute` → physical acceptance protocol, with exact Number
results and optional prompt binding/concept observations. It references frozen
assemblies rather than building product projects. The existing friend-test
assembly identity provides the internal product protocol; no public compiler
API or runtime ABI was added.

Both frozen hosts complete 256 fixed-export and 256 growing-export submissions,
including the real shell prelude, under .NET 10.0.14 with tiering disabled on
logical CPU 6. The candidate changes only the HIR and Compiler assemblies;
Core, Optimization and Runtime hashes remain common. All 1,024 counters match.
The following table describes the final 64 requests (ages 193–256), not pooled
session ages or Native prompt latency:

| Workload / phase | Median allocation, control → candidate | Median elapsed, control → candidate |
| --- | ---: | ---: |
| Fixed / compile | 1,321,808 → 913,676 B (−30.9%) | 2.312 → 2.293 ms |
| Growing / compile | 2,355,760 → 1,722,120 B (−26.9%) | 5.844 → 4.756 ms (−18.6%) |
| Fixed / descriptions | 282,220 → 224,660 B | 0.693 → 0.603 ms |
| Growing / descriptions | 1,631,376 → 1,535,420 B | 5.038 → 4.039 ms (−19.8%) |

These separate sessions overlap other team builds and are diagnostic component
samples, not a claim about replicated quiet-window tails. Raw first-call/JIT
and GC observations remain in the reports. Allocation counters measure
process-wide traffic, not retained heap or peak RSS. The stronger deterministic
contracts below and the actual Native PTY comparison provide distinct evidence.
The description work's isolated mechanism and exact Native query frequency are
in [the phase probe notes](../../tests/Performance/ReplSession/README.md#accepted-structural-description-index-2026-12-01)
and `artifacts/benchmarks/repl-description-structural-index/`.

## Telemetry and acceptance

The owning `compiler.hir.seal` span now contains actual reachability, numbering
and final `compiler.hir.freeze` materialization work. Work counts expose input
and live nodes, live edges, function/template roots and materialized arenas. A
removed full-arena copy is not reported as a fictitious freeze interval.
Recording-disabled construction creates no observer dictionaries or per-node
stopwatches. Session initializer indexing reports the accepted source boundary,
new/reused node counts and cache outcome without retaining a trace sink.

Focused sealing acceptance passes all existing payload/root/order/invalid-ID
and idempotence controls, then compares direct builder output with the original
`Freeze` + `Seal` route byte for byte as `.mhir` and lowered `.mllvm`. Additional
checks mutate and roll back the builder after publication and verify that the
old module remains unchanged; they cover default arenas, scope-site preparation,
all-live and abandoned-node cases, snapshot-key remapping/ownership and session
dispatch metadata. The maintained `tests/HirSealing` entry now uses the current
LLVM checkpoint boundary rather than retired Native artifact APIs.

The actual HPIR session journey passes O0–O3: stable cells, retained aliases and
old functions, native/guest dispatch, shell prelude, failed-prefix publication,
collection, no top-level replay and reset. Path origins survive directory
changes and resumed writes. Gate-held Process/stdout survives failure and exact
`write_text`, including reset while a child remains active. Separate description
journeys cover pending compilation, editor/compile rollback, mutations observed
through aliases, runtime failure reconciliation and callable shadowing docs.

Raw phase reports, frozen assemblies, detailed Native control recordings,
commands and acceptance receipts are in `artifacts/benchmarks/repl-hir-snapshot/`.

## Engineering context

[Roslyn's workspace model](https://github.com/dotnet/roslyn/blob/main/src/Workspaces/Core/Portable/Workspace/Workspace.cs)
publishes immutable solution snapshots; avoiding redundant construction must
preserve that ownership boundary, not expose mutable working storage. Research
on [hybrid incremental compilers](https://arxiv.org/abs/2002.06183) separates
retained compilation units and reusable summaries from changed work. Here that
principle has a narrow implementation: preserve the complete semantic roots,
materialize the final HIR once, and reuse only accepted-prefix structural
initializer relationships rather than dynamic values or alias observations.

## Integrated Native acceptance

The coherent candidate is `6ba068bec4ecc0b0ba24d2496d0c3dba2c26dd1eaa3fe5152ae7c23640a060bd`.
Two independent colored PTYs run at matched submission ages, alternating image
order per request on CPU 6. Each fixed/growing session completes 512 increments;
all 2,048 numbered responses match and all four processes exit zero. The timer
starts after input render and ends only after the numbered result and next
rendered prompt. Separate high-resolution Linux child-process CPU clocks include
all product threads, not the Python driver. All raw samples and bounded terminal
logs remain under `native/` in the evidence directory.

| Submission ages | Fixed paired wall / CPU change | Growing paired wall / CPU change |
| --- | ---: | ---: |
| 1–128 | −6.44% / −7.86% | −5.34% / −5.36% |
| 129–256 | −8.03% / −10.59% | −9.07% / −10.13% |
| 257–384 | −10.35% / −13.07% | −10.51% / −11.39% |
| 385–512 | −9.88% / −12.23% | −8.35% / −10.13% |

These are one paired session per case, not replicated population-tail estimates.
In the final window fixed wall P50/P95 change 4.491/15.781 to 3.998/11.930 ms.
Growing P50 changes 25.967 to 21.882 ms, but its P95 is effectively flat
(42.757 to 42.883 ms) and P99 worsens (46.948 to 53.554 ms). Each window has
only two samples at/above the nearest-rank P99. The median gains do not imply
that every upper tail improved. Other team work on nonmeasurement CPUs was
present; no sample was filtered or replaced. The candidate also contains the
separate editor/IO improvements, so the complete PTY gain is integrated, not
attributed solely to HIR snapshot fusion.

A separate telemetry-off Callgrind replay collects only
`SemanticSession.CompilePhysical` over 64 fixed/growing increments plus setup
and the default prelude. It excludes execution, descriptions, prompt transport
and startup. Fixed compilation falls 626,649,810 → 569,342,813 simulated
instructions (−9.15%); growing falls 773,094,961 → 697,959,916 (−9.72%).
Each lane's stdout is independently checked as exactly integers 0 through 64.
This isolates the real compiler-work reduction from the integrated PTY result.
