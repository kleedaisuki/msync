# Independent postdominator root-numbering reuse validation

This validates the candidate that reuses complete ordinary-exit reverse DFS
numbering inside the same dominator Construction. It does not own production
changes or substitute small-graph timing for the real compiler benchmark.
The frozen source/control Native image is SHA256
`7d635955e2bae857c66c011b203882d61cfb8b71f4d1d8472180cd6b5dae2ad1`.

## Independent gates

`LlvmPostDominatorConstructionChecks` builds 12 static CFGs and two non-null
batch-postview rebuilds. It checks every postdominance pair against a separate
virtual-exit set-intersection fixed point. Whether all blocks can reach an
ordinary exit is computed directly from the input edge lists, independently of
the product traversal. Nonterminating virtual-exit anchors come from the
product's selected roots; their selection/order is separately checked against
the frozen baseline, rather than claimed as independently rederived.

For all 14 cases, baseline and candidate snapshots match exactly in selected
root order, immediate-postdominator names, levels, DFS in/out intervals and the
complete postdominance matrices. Both assemblies also pass the existing 234
mutation comparisons, 216 dynamic-dominator comparisons and 548 forward/postdom
updater checks. These are selected thin-host runs against frozen libraries,
without rebuilding the product in shared source directories.

| Admission class | Cases | Baseline → candidate real DFS nodes | Required decision |
| --- | ---: | --- | --- |
| Complete ordinary-exit coverage | 7 static | 2N → N | Reuse once; no nontrivial renumbering |
| Nonterminating components/no exits | 5 static | Unchanged | Never reuse provisional numbering; take clear-and-renumber path |
| Batch post-view sparse chain | 1 | 12 → 6 | Full batch rebuild using the provided view, then complete-numbering reuse |
| Batch post-view with infinite SCC | 1 | 22 → 22 | Full batch rebuild, nontrivial discovery and original renumbering |

Static cases include a shared-predecessor multiexit graph, reordered physical
block order, disconnected finite regions, duplicate switch edges, loops with
reachable exits, cyclic multiexit regions, a no-exit cycle, a self-loop, two
nonterminating components, a reachable exit plus disconnected SCC, and a branch
choosing between an exit and an infinite component.

The batch controls deliberately leave the physical six-node dense CFG
unchanged. A post CFGDiff describes either a sparse chain or a five-node
infinite SCC plus isolated exit. Each operation records the actual batch
reconstruction threshold/completion counter. The new postdominator tree must
reflect that logical view, not the physical graph: in the chain, block 1
postdominates block 0 even though the untouched dense graph has bypass edges.
This distinguishes same-owner/same-view reuse from stale numbering reuse.

## Receipts and reproduction

Raw semantic snapshots, per-case work counters, build/run logs, exact baseline
and candidate Core/Optimization libraries and identity manifests are retained
under `artifacts/benchmarks/compiler-7d-postdom-validation/`. The permanent
focused selector is `--llvm-postdom-contract` in the NativeOptimization tests.
The oracle and fixtures are in
`tests/NativeOptimization/LlvmPostDominatorConstructionChecks.cs`.

Validation runs use .NET 10.0.14 with tiering disabled; no latency result is
claimed. All selected builds report zero warnings/errors. The parent owns
fresh real Set/B+ checkpoint-to-MSO identity and Native source/end-to-end timing.
