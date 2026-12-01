# DSE condition-source admission after CFG scratch changes

Read-only investigation, 2026-12-01. No production changes or new product build.
The profile owner is native image `a7915486ee8e…`; inputs, exact image identity,
recording-off Callgrind and separate Native diagnostic traces are in
`artifacts/benchmarks/latency-continuation/cfg-startup-editor/current-attribution/`.
The parent independently investigates instruction numbering and analysis
invalidation; those topics are outside this note.

## Confirmed candidate: reject the source-empty DSE condition phase

`LlvmDeadStoreElimination.Redundant.cs:EliminateViaDominatingConditions` traverses
every dominator-tree node. Even while its active condition dictionary has no
possible matching fact, it materializes each block's definition sequence through
`OfType<MemoryDef>().ToArray()`, examines stores and allocates an empty scoped
list for every child. This is repeated negative-query work, not an observed
optimization of the input.

The retained source facts recognized by `DominatingConditions` are narrowly:

1. A conditional branch on a NUW truncation of a load.
2. A conditional branch on an equality/inequality comparison involving a load
   (with the existing pointer replacement admission when needed).

An existing-DLL probe replays actual O2 from the frozen lowered checkpoints and
calls the **actual private recognizer** on every function block at the completion
of DSE Collect and of DSE end-of-function, immediately before the condition
phase. It does not duplicate that recognizer in the probe. It observes:

| Actual DSE owners | Set | B+ |
|---|---:|---:|
| Functions entering DSE | 14 | 46 |
| Supported condition sources at Collect | **0** | **0** |
| Supported condition sources immediately before phase | **0** | **0** |
| Blocks in these functions | 273 | 2,043 |
| Unordered stores at Collect | 289 | 631 |
| Unordered stores immediately before phase | 286 | 631 |
| Dominator-child scoped-list sites | 259 | 1,997 |
| Existing successful dominating-condition store deletions | 0 | 0 |

A conservative source-presence bit can be collected during the **existing**
Collect traversal. It need only recognize the coarse branch/load forms, leaving
the actual pointer proof to the condition phase. A positive bit may remain
positive. The preceding DSE stages delete instructions or merge store payloads;
they do not insert a new conditional branch/comparison/load source. Deletion
cannot turn a previously absent source into a present one. Thus source absence
survives to this phase without a proof cache, mutation epoch, second graph scan
or broader analysis invalidation machinery. Preserve the actual phase span and
record `no-source` at its owning phase if implementing it.

A more local option keeps traversal but carries the number of pushed active
conditions and skips store examination when it is zero; use an active count,
not dictionary.Count, because empty stacks remain after child pop. It also
avoids scoped-list allocation when the current block has no conditions. Global
source admission covers all measured owners; this local option addresses
source-sparse functions with a mixture of applicable and irrelevant subtrees.

### Magnitude calibration

The Native detailed phase totals are 16.37 ms Set / 1.48 ms B+, not comparable
with recording-off latency. Set's long phase can include a triggered collection.
The B+ `Visit` inclusive profile row is 25.90M, **not an independent recoverable
budget**: the function recurses and nested inclusive rows duplicate descendant
work. Recording-off B+ self counts are only 282,466 in recursive Visit, 10,735 in
the outer Visit, and 85,680 in the recognizer, out of 1.796B whole-process reads.
These are modest work-saving grounds, not a promised large whole-source win.
The admission should compete on actual Native timing/allocations, not the
recursive inclusive headline.

Probe source, raw per-function/phase rows, inputs and frozen assembly identities:
`artifacts/benchmarks/compiler-query-admission-20261201/`. The small net10.0
probe references existing Core/Hir/Compiler/Optimization DLLs, uses the compiler's
existing friend assembly name, and ran on CPU 0 with shared compilation disabled.
No runtime/user-visible validation was removed in this investigation.

## Secondary confirmed query: failed InstCombine nonzero use scans

The prior [nonzero source-admission inventory](instcombine-proof-sources.md)
still matches the latest traces: Set/B+ inspect 2,345/15,288 dominating-condition
use edges, with no successful condition proof, and B+ reaches the 20-use cutoff
446 times. B+ self instruction reads in `IsNonZeroFromDominatingCondition` are
582,764 (0.03% of the current whole-process profile). This remains an exact
source-admission candidate, not a broad KnownBits cache; the earlier note owns
its insertion/CFG/context obligations. It is secondary to larger production
workloads and is distinct from the already delivered snapshot/scratch changes.

## Unconfirmed source lead, not an adoption recommendation

`LlvmEarlyCse.Memory.cs:MatchingValue` performs invariant/generation and potentially
MemorySSA clobber proof before the final `GetResult(matching, expectedType)` for
loads. If that final type check must return null, the earlier proof cannot
produce a usable replacement. Moving result-type admission before memory proof
could avoid whole MemorySSA demand for such cases while preserving its existing
writeback-value ordering. The actual corpus has 199 B+ MemorySSA generation
queries and 48 demanded graphs, but existing source/instruction telemetry does
not identify their result-type mismatch count. Therefore this is only an
unmeasured discriminating probe, not a claimed real workload speedup.
