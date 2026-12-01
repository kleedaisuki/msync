# SimplifyCFG successor-pair proof reuse

The conditional branch owner already requires exactly one incoming edge on
each of the two successor blocks. The hoist helper used to enumerate both
incoming edge lists again to prove the weaker unique-predecessor property.
Nothing mutates the CFG between the caller's admission and the helper. The
conditional path now passes that existing fact, while a switch still proves
its own unique predecessors and accepts multiple edges from one source.

The same lockstep implementation uses inline spans for two successors and
value-type cursors. The general switch retains its ordered distinct targets;
its compacted reachable cursor span does not replace that unfiltered target
span when deleting CFG edges. PHI and poison/undefined legality, all-equal
order, memory/side-effect flags, and rewrite encounter order stay unchanged.
This follows the [upstream LLVM SimplifyCFG owner](https://github.com/llvm/llvm-project/blob/a55e64432a516fd6507d3ecfba7407cfe425f940/llvm/lib/Transforms/Utils/SimplifyCFG.cpp)
without introducing a predecessor cache or widening a proof beyond its caller.

## Exact Native AOT evidence

Linux x64 control `95e1033a4639…`; candidate `62b6203f8529…`. Diagnostic
replay of the real Set and B+ fixtures records all existing SimplifyCFG phase
identities and all existing outcome metrics unchanged. Only the work and
allocation counts change:

| Counter | Set | B+ |
|---|---:|---:|
| Inline two-successor queries | 171 | 2,359 |
| Redundant predecessor traversals gone | 342 | 4,718 |
| Direct hoist span managed allocation, bytes | 92,816 → 20,928 | 1,178,216 → 84,960 |
| Full SimplifyCFG pass allocation, bytes | 6,909,048 → 6,839,720 | 64,781,352 → 63,911,728 |

Allocations are cumulative allocated bytes, not retained memory. Separately,
31 balanced, recording-disabled Native AOT pairs give checkpoint CPU
**−2.50% Set / −1.97% B+**, wall −2.38%/−1.88%. Whole-source CPU is
−1.27%/+0.10% and wall −1.76%/−0.33%; this is not a large whole-source gain.
The three recording-enabled timing pairs are too small and mixed to establish
a separate diagnostic-mode latency claim.

Optimized checkpoints and emitted portable objects are byte-identical.
Both actual source and detached object runs match independent fixture stdin
and stdout. The independent [review](../../artifacts/reviews/simplifycfg-hoist-pair-20261201.md)
checks the exact product DLL: conditional PHI selection, ordered multiedge
switches, filtering unreachable cursors in different positions, all-equal
rejection and maintained versus reconstructed dominance. A separate direct
fixture checks predecessor counts and original successor edge deletions.

Raw samples, Native binary, source hashes and observations:
`artifacts/benchmarks/compiler-hoist-pair-20261201/`.
