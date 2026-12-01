# Source middle end: reuse completed dominator analysis

## Scope and mechanism

The control is exact .NET 10 Native AOT image
`7d635955e2bae857c66c011b203882d61cfb8b71f4d1d8472180cd6b5dae2ad1`.
Fresh lowered checkpoints and the full source compile routes use the same Set
and B+ sources as `unified-cohort-compact/current-attribution/`, not rewritten
fixtures. All work stays in the source middle end; the external LLVM machine
pipeline and runtime are unchanged.

Two redundant analysis representations are removed:

1. **Postdominator root discovery already performs the required DFS.** The old
   finder constructs a second `Construction`, reverse-walks the CFG from every
   real exit, then throws away that complete numbering, parent relation and
   reverse-edge list. `FullDFS` repeats the same traversal in the same root
   order. Discovery now uses the primary construction. When trivial exits cover
   every block, its exact completed DFS feeds Semi-NCA directly. Nontrivial root
   selection, including infinite components and root-redundancy checking, clears
   provisional numbering and retains the old final walk. There is no cross-query
   cache and no state reused across a graph/view mutation.
2. **The forward tree is maintained until SCCP, which now reports its CFG edits.**
   SROA, loop canonicalization/rotation and LICM already explicitly maintain the
   tree consumed by subsequent prefix passes. LICM can split exits; the invariant
   is maintenance, not an assertion that it never changes CFG. SCCP is the first
   owner without an updater. Its actual `ChangeToUnreachable`, `RemoveEdges` and
   `DeleteBlock` producers set `CFGChanged`. The caller reuses the maintained tree
   only when this flag is false, and otherwise constructs the same fresh tree as
   before. Instruction-only DCE does not invalidate CFG dominance.

`LlvmSccp.Run` retains its existing public signature and unique method name;
`RunWithCfgChanges` exposes the explicit result without introducing a same-name
method-group/reflection ambiguity. Language behavior, artifact versions, aliases,
resource lifetimes, diagnostics, pass ordering and all transformation rules stay
unchanged.

This changes representation ownership, not the dominator algorithm. Semi-NCA's
semidominator/nearest-common-ancestor stages and their DFS premise are retained:
see [Georgiadis's original dissertation, §2.3](https://www.cs.princeton.edu/techreports/2005/737.pdf)
and the [LLVM construction implementation](https://llvm.org/docs/doxygen/GenericDomTreeConstruction_8h_source.html).
The pinned upstream source also separates root search from final DFS; the
managed owner can avoid rebuilding its completed analysis in the common
all-exit-reachable case.

## Exact work and independent semantic gates

| Actual source work | Set | B+ |
|---|---:|---:|
| Postdominator constructions | 39 | 105 |
| Postdominator blocks | 410 | 3,092 |
| Old root-discovery + final DFS node visits | 820 | 6,184 |
| New visits / reused completed nodes | 410 / 410 | 3,092 / 3,092 |
| Reused forward trees after SCCP | 29 | 83 |
| Required forward refreshes after SCCP | 10 | 22 |
| Forward constructor count, before → after | 78 → 49 | 210 → 127 |

Actual Native diagnostics reproduce every admission count. Pass-work counters
outside the new analysis decisions are identical; no work is shifted to
InstCombine. Tree-numbering walks decrease from 52→50 and 163→147.

[Independent postdominator validation](compiler-7d-postdom-validation.md) compares
root order, immediate parents, levels, DFS intervals and the full relation matrix
on finite/multiexit, disconnected, infinite, duplicate-edge and CFGDiff batch
views, using an independent virtual-exit fixed-point oracle. It includes the
mutually distinguishing reuse and provisional-numbering rejection paths.

The [SCCP preservation validation](compiler-7d-sccp-cfg-preservation-validation.md)
checks instruction-only changes versus real branch/block/switch mutation and
fresh flag state on reruns. On both actual source checkpoints it compares the
maintained tree with a freshly built one after SROA, canonicalization, loop
motion/rotation, and CFG-preserving SCCP+DCE. The reusable population includes
rotated and LICM-changed functions, demonstrating why generic `pass.changed`
flags would unnecessarily reject preserved analysis.

Final raw optimized checkpoint and MSO bytes match the control exactly. Native
source and object execution both match independent real-stdin stdout oracles
`a15af5f5…` / `95a6e2e8…`, with zero exit status and empty stderr. Additional real
captured-alias, call/field and branch-owner sources return 77, 71 and 9. Actual
CLI E0100 and E0203 journeys preserve exact excerpts, ranges, related declaration,
help and exit status; no new failure path is introduced.

## Native and allocation measurements

The postdominator-only image is `695d99dee1deb96227bd94bfdb05253eb8a8ef41b6ba365343fbe635fd0c8657`.
The final combined image is `d037cfe66dc49976321efd91fba9b8aa8b5e6c1f3364ee3b0d4014a8173bddfa`.
Both use isolated overlays on frozen control source, SDK 10.0.403, and matched
x64/dehydrate/optimization/method-folding settings.

Recording-disabled Callgrind counters measure the actual owning interval:

| Counterfactual / owner | Before → after instruction reads | Change |
|---|---:|---:|
| Postdominator-only, B+ gated `OptimizeLlvmCore` from fresh lower checkpoint | 578,306,130 → 560,593,244 | −3.06% |
| Combined, Set full source process | 477,495,219 → 475,683,862 | −0.38% |
| Combined, Set `OptimizeLlvmCore` inclusive | 99,798,804 → 98,044,177 | −1.76% |
| Combined, B+ full source process | 1,902,616,472 → 1,870,690,084 | −1.68% |
| Combined, B+ `OptimizeLlvmCore` inclusive | 623,948,521 → 590,956,841 | −5.29% |

Inclusive symbols overlap and must not be added. In the B+ full source profile,
Analyze stays 925.38→926.28M and GC1 is 505.59→487.78M. This distinguishes removed
middle-end work from mere relocation of an unchanged collection into a different
symbol. Gated checkpoint and whole-source profiles are separate cohorts.

Recording-disabled managed allocation, with decode outside the measured interval
and tiering disabled, is 8,970,416→8,699,048 B for Set (−3.03%) and
47,882,920→45,751,096 B for B+ (−4.45%). These are allocated bytes, not peak memory.
Natural-heap managed elapsed results are retained too: Set 42.63→53.30 ms,
B+ 298.37→280.02 ms; these unpaired, collection-position-sensitive intervals are
not substituted for Native invocation timings.

### Complete source compile latency remains small/mixed

Every timed launch is fresh, recording-disabled, CPU 6 pinned, and checked for
identical emitted bytes. Cohorts are not pooled or selectively trimmed.

| Combined Native cohort | Set paired CPU / wall | B+ paired CPU / wall |
|---|---:|---:|
| Randomized 24-block A/A+A/B | +2.31% / +1.71% | +1.72% / +1.27% |
| Corresponding identical-image A/A | −1.48% / −1.30% | −2.47% / −2.51% |
| Independent randomized 48-block A/A+A/B | +2.27% / +2.65% | −0.59% / −0.54% |
| Corresponding identical-image A/A | −0.33% / +0.15% | −1.01% / −1.00% |
| Equal-frequency, alternating AB/BA, 31 pairs | +0.70% / +0.56% | −0.84% / −0.79% |

The three-arm experiment executes the baseline executable twice per block and
the candidate once. The separate two-arm cohort removes this cache-frequency
asymmetry; it does not retroactively invalidate the first two cohorts. The
observed source-compile latency effect is near neutral/small mixed, not a
significant whole-source win. The delivered improvement is demonstrated less
middle-end analysis, allocation and instruction work, with preserved output.

An additional same-tree in-place `Recalculate` experiment saved only another
22 KB / 102 KB versus the combined implementation. Its extra refresh wrapper
was removed; no additional Native build or speed claim is made for that small
allocation-only refinement. The low-coverage KnownBits/FP/poison cache ideas were
also rejected; a measured but lower-priority nonzero-source admission is
preserved [separately](../reviews/llvm-performance/instcombine-proof-sources.md).

## Telemetry and artifacts

Actual construction records `dfs.root_discovery.reused`,
`dfs.root_discovery.nodes_reused`, and
`roots.discovery.nontrivial_requires_renumbering`. SCCP owns
`rewrite.cfg_changed`; the function owner records `analysis.dominator.reused_after_sccp`,
`rebuilt_after_sccp`, and `refresh_reason.sccp_cfg`. Existing source/function/view
context remains attached. Recording-disabled paths allocate no observation maps.

Independent postdominator-only receipts are under
`artifacts/benchmarks/compiler-postdom-dfs/`; combined Native images, phase work,
raw source latency cohorts, profiles, sources and checks are under
`artifacts/benchmarks/compiler-dominator-reuse/`. The two independent validation
packages are linked above. Typed Python scripts are development infrastructure,
not product dependencies. No public push was performed.
