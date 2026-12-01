# SimplifyCFG traversal and scratch reuse

The starting Linux x64 Native AOT CLI is `c3080c857b92…`; the isolated
candidate is `718bcf09f170…`. Frozen lowered Set/B+ checkpoints and actual
source files are identical across arms. The optimized checkpoints and emitted
MSOs compare byte for byte, and both actual native source/portable output
paths match the independent corpus stdin/stdout oracles.

## What disappears

- The function's iteration owns one local worker and one lazily created
  dispatch builder. Each block still resets the builder's insertion point and
  source, and reads the current CFG. Detailed block metrics are cleared and
  copied to the owning observation before the next block. Neither the old
  public single-block API nor rewrite/iteration order changes.
- The duplicate-predecessor query continues from its first two concrete edges
  rather than restarting a LINQ pipeline. An eligible predecessor is an empty
  unconditional block, hence contributes only one edge. The first eligible
  block does not require scratch. A second eligible block opens the existing
  merge path; parallel noneligible edges do not become distinct merge
  candidates. The general switch-arm path still deduplicates its targets.
- The old no-predecessor/single-self conditions share one walk. No-PHI and
  singleton-PHI blocks do not allocate a removal set. A two-successor
  comparison needs neither a temporary hash set nor two recipe queries.

These are representation changes to the existing
[upstream SimplifyCFG algorithm](https://github.com/llvm/llvm-project/blob/a55e64432a516fd6507d3ecfba7407cfe425f940/llvm/lib/Transforms/Utils/SimplifyCFG.cpp).
There is no CFG fact cache, mutation epoch, transformation suppression, or
change to source/range/failure ownership.

## Evidence

Recording-off native Callgrind, at the same lowered-checkpoint entry:

| Scope | Set instructions | B+ instructions |
|---|---:|---:|
| Whole process | 191.48M → 190.00M | 1,056.62M → 1,036.88M |
| SimplifyCFG inclusive | 8.79M → 7.19M | 104.25M → 64.94M |
| Duplicate-predecessor query inclusive | 1.095M → 0.306M | 20.80M → 2.59M |

Inclusive counts can contain descendant GC work and are not additive or wall
shares. Actual 31-pair unrecorded checkpoint CPU is −5.89% Set and −3.46% B+
(wall −4.69% and −3.15%). Whole-source CPU/wall is −2.14%/−2.77% Set and
−0.12%/+0.31% B+; the B+ full-source result is near parity. The initial
two-pair diagnostic screen was noisy/slower; independent actual B+
diagnostic replay of 11 balanced pairs is −1.12% CPU and −1.61% wall.

The ordered telemetry comparison preserves all **738 / 7,374** block
observations and their existing transformation outcomes, omitting only
changed traversal/allocation counters from equivalence. Detailed pass
allocated bytes fall **8.09 → 6.91 MB / 78.24 → 64.79 MB**. B+ uses 105
workers, creates the dispatch builder 71 times, reuses it 5,377 times, and
defers predecessor scratch in 981 qualifying queries. Independently focused
actual-DLL probes cover the retained metrics, builder source reset, no-edge/
single-self/multiedge cases and encounter order.

Receipts, exact input hashes and matching output bytes:
`artifacts/benchmarks/compiler-cfg-scratch-20261201/`. Independent source
review and counterexamples:
`artifacts/reviews/simplifycfg-scratch-20261201.md`.
