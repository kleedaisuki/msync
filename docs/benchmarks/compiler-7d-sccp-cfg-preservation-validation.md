# Independent SCCP CFG-preservation / maintained-forward-tree validation

This gate validates the producer-owned SCCP CFG mutation flag and the exact
ownership invariant allowing the caller to reuse its maintained forward tree.
No production code is changed by this validation work; no timing is claimed.

## Mutation and compatibility discriminator

`LlvmSccpCfgChangeChecks` passes 58 expectations against the new actual
Optimization assembly. It distinguishes:

- actual constant-value replacement, while an unknown branch retains all CFG
  edges and the old dominator tree remains equal to fresh construction;
- an unchanged unknown branch and the old `Run` delegate's false result;
- disconnected-block deletion without pruning a live branch;
- constant-branch edge pruning, followed by a second run whose CFG flag resets;
- a constant conditional with duplicate targets that SCCP does not structurally
  rewrite: the flag remains false rather than guessing from the condition;
- range-driven switch case/default pruning and a new unreachable default, while
  **every original block survives**: the flag must still be true.

For every CFG-false control, original block references and ordered successor
lists are unchanged, and the pre-SCCP tree's immediate dominators/all-pairs
relations match a freshly constructed tree. Return value, `out cfgChanged` and
`rewrite.cfg_changed` on the owning SCCP span agree in both positive and negative
cases. Reflection confirms that `Run` remains a unique public method name, and
the original two-argument method-group signature still binds and executes.

## Actual prefix-pipeline ownership

The important caller invariant is **not** that all earlier passes leave the CFG
unchanged. For example, LICM exit sinking can call SplitBlockPredecessors, but
passes the existing Dominators object to maintain it in place. Earlier SROA,
LoopSimplify, LCSSA, LICM and rotation already consume/maintain that same tree.
SCCP is the later mutator with no updater.

A selected frozen-assembly probe loads the actual fresh7d lowered Set/B+
checkpoints. Per function it executes:

```text
new forward tree
  → SROA(tree) → EarlyCSE(tree)
  → LoopInfo / LoopSimplify(tree) / LCSSA(tree)
  → actual private Compiler.OptimizeLlvmLoops(function, tree, loops, null)
  → RunWithCfgChanges → DCE
```

The private helper is invoked reflectively only in the probe, not duplicated or
reimplemented. The maintained tree is compared with fresh construction after
SROA, after LoopSimplify, after LICM/rotation, and after SCCP+DCE whenever SCCP
reports no CFG mutation. Each comparison checks roots/root node, reachability,
immediate dominators, levels and every ordered block-pair dominance relation.

| Actual workload | SCCP CFG-false / CFG-true functions | Stage × pair comparisons | Earlier rotation-changed among CFG-false functions |
| --- | ---: | ---: | ---: |
| Set | 29 / 10 | 40,290 | 3 |
| B+ | 83 / 22 | 790,349 | 2 |

Every comparison passes. Thus earlier mutation flags would unnecessarily reject
three/two valid reuse cases; maintenance, not absence of earlier transformations,
is the relevant fact. This is an incremental-state-versus-fresh-reconstruction
check, not a claim to rederive the static forward-dominator algorithm itself.

Four additional real-source parse/bind/analyze/lower/O2 journeys exercise six
function-level reuse decisions. Their final caller telemetry reports reuse=6,
rebuild=0 and matching SCCP refresh reasons. These small positive controls do not
replace the mutation fixtures or the 32 actual workload functions requiring
invalidation. The parent owns final Native executable/MSO identity and timings.

## Receipts

The permanent selector is `--llvm-sccp-cfg-change`, implemented by
`tests/NativeOptimization/LlvmSccpCfgChangeChecks.cs`. Exact libraries,
checkpoints, probe sources, raw prefix/source observations, build/run logs and
hash manifests are retained under
`artifacts/benchmarks/compiler-7d-sccp-cfg-preservation/`. Selected thin-host builds
have zero warnings/errors and use matching frozen libraries, without building
products into shared source bin/obj directories.
