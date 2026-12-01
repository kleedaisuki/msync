# Compiler, numeric runtime, heap and ordered-container costs

The control is commit `68e4fc0b`, using the frozen Linux x64 Native AOT
candidate from the [previous end-to-end pass](head-optimization.md).
The new comparison isolates compilation from execution: source-route
latency includes both; bound-route latency uses a build-specific artifact
prepared outside the timed interval. Where the source and artifact are
unchanged, a separate same-artifact run isolates runtime effects. Use
telemetry-off pairs for latency and separate traces/Callgrind for
attribution. See the [independent acceptance paths](compiler-runtime-validation.md).

## Integrated product measurements

The Native AOT candidate `3abf3d05a88b…` was compared with the
`31ce956601fa…` control on Linux x64 and SDK 10.0.403. The corpus used standard
scale, seed 17, both shapes where available and the source, portable and
bound routes. Timing disabled recording. The runner alternated seven pairs
after one warmup, pinned to logical CPU 7. These 45 cells passed independent
output checks. Of the 36 core application cells, 25 were faster and the
unweighted median cell change was −8.2%. Nine diagnostic cells are reported
separately. Do not mix these with the previous pass's different baseline.

| Scope | P50 control → candidate | Median paired change |
| --- | ---: | ---: |
| Numeric records, reference, bound | 48.077 → 33.160 ms | −23.6% |
| Numeric records, sparse, portable | 60.708 → 36.140 ms | −37.0% |
| Signal hysteresis, reference, bound | 45.666 → 35.794 ms | −17.0% |
| Unicode manifest, reference, bound | 331.094 → 282.549 ms | −12.6% |
| B+ inventory, bound diagnostic | 106.374 → 76.686 ms | −21.3% |
| Fresh Set O2 compile, child CPU | 247.804 → 238.742 ms | −3.9% |

The separate fresh-compilation cohort used 15 alternating pairs after one
warmup on CPU 8 and records both wall and child CPU. Compile gains were
modest and did not repeat consistently across all sources. The reduced
analysis work below is stronger evidence than treating every short
whole-process variation as an optimizer win or regression.

Two short portable-object outliers were repeated on CPU 8 with 21
alternating pairs and three warmups. The initial paired +49.7%
ordered-calibration and +25.6% bounded-sensor cells became −0.8% and −1.1%
respectively. The sensor nonhit also had unchanged oracle output and
94.41M → 93.94M simulated instructions on the same bound artifact.
This does not establish a general sensor speedup.

The complete table, hashes and raw pairs are `cells.md`, `cells.json`,
`images.sha256`, `applications/`, `compile-pairs.json` and
`route-repeat/` in
`artifacts/benchmarks/deep-optimization/`.

## Compiler pipeline

- **EarlyCSE** owns its MemorySSA unless a caller supplies it. Delay the
  owned graph until a real cross-generation clobber query needs it, building
  from the then-current IR. A supplied graph continues to receive every
  required update. This follows the distinction between analysis demand
  and invalidation in the [LLVM pass-manager model](https://llvm.org/docs/NewPassManager.html).
  The baseline Set compile built 42 EarlyCSE graphs, 35 never queried.
- **DSE** admits a function to the expensive AA/MemorySSA path only when
  it contains a store that its own deletion predicate could remove.
  Atomic and volatile stores keep the existing eligibility rules.
- **HPIR GC root maps** classify uses once and apply block use/kill masks
  over compact root IDs at each solve iteration; PHI operands stay owned by
  their incoming edges. The final per-safepoint reverse walk preserves
  exact and borrowed root offsets. All six frozen post-optimization
  checkpoints produced byte-identical complete HPIR images in the managed
  codegen control, including every root map.

  The block transfer is the ordinary bit-vector liveness equation
  `Input = Use | (Output & ~Kill)`; see the
  [Cambridge bit-vector framework notes](https://www.cl.cam.ac.uk/teaching/1011/L111/bit-vector-frameworks.pdf).
  Root IDs retain SSA identity rather than collapsing interior views to their
  owners; physical owner resolution remains at the existing root-map publication
  boundary. This changes the solver's representation, not the GC contract.

On the identical saved Set input, native optimizer MemorySSA builds fell
93 → 33 and instruction scans 5,936 → 4,257. EarlyCSE built seven and
skipped 35 graphs; DSE skipped 25 functions. Recorded optimizer heap
allocation fell 73.317 → 70.940 MB (−3.24%). The root solver does use
additional preparation storage, about 0.20 MB on Unicode and 0.35 MB on
Set in the codegen observations. Exact pre-middle-end checkpoint replay
still produced all six same portable artifact byte sequences after all
three changes. Phase-gated native Callgrind measured Set optimizer core
instructions −3.34% and Unicode HPIR lowering core instructions −13.66%;
the public-stage timing was noisy, with Unicode codegen child CPU −6.77%
and the other matched stages broadly flat or mixed.

The stages record demand, construction/skips, classified work, solver
passes, and existing source/function context rather than replacing those
records with a whole-compile stopwatch.

### Frozen-checkpoint compiler evidence

The saved pre-/post-middle-end graphs come from the original `68e4fc0b` binary,
so this comparison excludes the concurrent standard-library changes. All six
original core inputs optimize and codegen with the frozen managed producer to
byte-identical complete HPIR images, including code, layouts, source tables and
every exact/borrowed safepoint root. Focused source/artifact/VM journeys also
retain PHI swaps, aliased vector objects and escaping closures through real
guest collections at O0/O2. EarlyCSE's supplied-graph, first-demand, no-demand,
actual-clobber and capped-query contracts passed the existing focused checks.
Released-process/typed-input and nullable-future journeys also passed at O0–O3,
including the selected completion across calls, heap fields, alias writes and GC.

On native Set checkpoint optimization, MemorySSA builds fall **93 → 33** and
instruction scans **5,936 → 4,257**: EarlyCSE constructs seven owned graphs and
avoids 35; DSE avoids 25 zero-consumer functions. Matched diagnostics-level
optimizer allocation falls **73,316,984 → 70,940,112 bytes (−3.24%)**. Unicode
builds fall **9 → 3**, with optimizer allocation **24,040,912 → 23,853,240 bytes**.
Root transfer masks trade additional producer allocation for less repeated work:
Set HPIR selection allocates **2,743,920 → 3,092,992 bytes**, and Unicode
**986,456 → 1,183,488 bytes** at matched detail. Unicode's main root preparation
classifies 1,059 instructions once; four solver passes then operate on eleven
64-bit words per block instead of rescanning the original instructions.

Stage-gated NativeAOT Callgrind on CPU 6, using those identical checkpoint bytes,
records Set `OptimizeLlvmCore` **170,283,645 → 164,603,377 instructions (−3.34%)**
and Unicode HPIR `LowerCore` **12,741,713 → 11,001,133 (−13.66%)**. These intervals
exclude startup and checkpoint decoding/encoding; they are instruction-work
observations, not milliseconds. The public CLI-stage control includes all those
costs: nine telemetry-off alternating pairs give median paired CPU changes of
**+0.49% / +0.48%** for Set optimize/codegen and **+3.41% / −6.77%** for Unicode.
The samples are noisy; Unicode codegen has a lower paired CPU median, while the
other fresh-process stage timings do not establish an end-to-end compiler win.
The final source/bound corpus comparison remains the user-facing result.

Reproduce the phase attribution with `valgrind --tool=callgrind
--collect-atstart=no '--toggle-collect=*OptimizeLlvmCore*'` on `msync optimize
lower.mllvm`, or `'--toggle-collect=*LlvmHpirLowerer__LowerCore*'` on `msync codegen
base-opt.mllvm`, always passing `--no-config --no-telemetry` and a fresh output.
Raw profiles, matched-detail recordings, checkpoints, nine-pair samples and the
typed runner are preserved in `artifacts/benchmarks/deep-optimization/compiler/`.

## Exact integer remainder for guessed constant divisors

The generic x64 binary64 remainder was unconditional `fmod`, worth about
10% of the baseline numeric-record instruction profile. A generic exact-i64
path with integer division did not give a convincing win. The retained
specialization reads existing physical prologue constants as hints. The
generated code checks the actual divisor bits and an exact signed-i64 round
trip of the dividend before using either a power-of-two mask or a reciprocal
multiply-high and one correction. For unsigned magnitude `n < 2^64` and
`M=floor(2^64/d)`, the high word of `n*M` is the true quotient or one less;
subtract `q*d` and reduce once more if the remainder is still at least
`d`. See [multiplication-based constant division](https://doi.org/10.1016/j.heliyon.2021.e07442)
and [LLVM's implementation](https://github.com/llvm/llvm-project/blob/main/llvm/lib/Support/DivisionByConstantInfo.cpp)
for related production techniques.

The original dividend sign bit is restored even for zero. Fractional,
unordered, out-of-range or overwritten-divisor inputs resume the same
system operation with unmodified arguments. This is not a floating-point
fast-math mode and does not change NaN handling, division, reassociation,
or the artifact format. Attributed machine instruction telemetry reports
integer and system hits separately; emission telemetry distinguishes mask,
reciprocal and system sites.

Native same-artifact replay measured 317,689 integer remainder hits in
reference hysteresis and 156,434 in numeric records, with zero system
remainders at those sites. The bounded sensor's remainder divisor is not
in the recognised prologue; its 9,975 system calls are a nonhit control.

## Short ordinal String comparisons on x64

On the frozen Unicode path-manifest fixture, the baseline takes 198,759
equality calls and 65,000 prefix calls. All execute inside the host
service on that image, in contrast to the previously inlined Path spelling
projection. The existing String records already carry the shared
length-in-UTF-16 layout; no additional tag, cache, allocation or artifact
metadata is necessary.

The x64 tier now resolves unequal sizes for equality and an impossible
prefix from the two lengths. For remaining comparisons of at most eight
code units it walks contiguous code units directly; this is ordinal
equality/prefix, not the language's separate scalar ordering comparison.
Empty inputs do not read payload bytes. Longer equal-length comparisons
and possible long prefixes resume the existing vectorized host service
before any guest write. The ordinary per-source-site native census counts
machine and host execution separately. The physical interpreter, other
platforms, and wire formats are unchanged by this change.

The real `string-test` compiled and round-tripped format-8 source, then
executed its typed input-driven comparison loop in machine mode. It checks
empty, unequal sizes, near matches, a supplementary pair, both sides of
the eight-code-unit boundary, and exact host/inline census counts in
addition to the existing Unicode and live-String cases.

Raw baseline receipts under `artifacts/benchmarks/deep-optimization/`
are `unicode-control.sha256`, `unicode-baseline-census.json`,
`unicode-baseline.jsonl.gz` and `unicode-baseline.callgrind`.
On the same bound artifact and checked input, the integrated result has
192,962 inline equalities and 63,122 inline prefixes; machine entries fall
832,291 → 576,207. Whole-process Callgrind instructions fall 1,194.91M →
1,018.35M (−14.8%); other runtime changes also participate in that total.

## Small-object allocation and interior roots

The guest heap is nonmoving, and an interior or one-past borrow roots its
original allocation rather than a nearby unrelated object. The initial
proposal to remember only the most recent owner had no hits on the frozen
numeric-record stream: it visits adjacent record fields in allocation order.
The collection-local cursor now probes the immediate successor before the
same bounds-checked binary search. The managed attribution run on the
unchanged numeric artifact served 66,752 out of 66,875 borrow candidates
through that successor, leaving 123 general searches. The integrated Native
AOT run confirmed 66,756 hits (99.82%) and 119 general searches. The cursor is
discarded with the index after sweep and does not change allocation-time
metadata, reachability, identity, extent bounds, or collection thresholds.

The small free-list allocator uses the existing 32/48/64-byte classes
directly instead of enumerating potential classes. It preserves the
previous exact-size preference and allowed larger-block splits. Allocation
census distinguishes physical class, bump frontier and reuse; the numeric
records go predominantly through the 48-byte class. These counts describe
the mechanism, not a percent reduction in whole-program allocator time.
On the identical numeric artifact, Native AOT Callgrind localizes the
change: inclusive `Allocate` instructions −11.32%, `TakeFree` −34.28%,
and `Bump` unchanged. The isolated managed allocator's thread CPU was
−7.71% for retained-hole reuse and +3.31% for mixed-size bump/churn. See
[heap attribution and limits](heap-allocation-gc-20261130.md).

## Ordered container operations

The current B and B+ pages are ordinary guest linked objects. A binary
search layered on indexed chain walks repeatedly moves along the same
links. The page scan now advances a link and comparison once per entry,
while internal child and leaf lower-bound equality retain their distinct
boundary conditions. Generic indexed chain access starts from the nearer
of its existing head and tail. The read-only B+ path no longer creates the
ancestor records used for mutation or the Option payload just to answer
membership.

An isolated native experiment compiled the original inventory workload
against the two source versions on the same host binary. In eleven
alternating same-host bound pairs the median paired CPU change was
−20.3% (117.93 → 93.16 ms p50); wall change was −20.3%
(124.58 → 98.06 ms p50). The guest instruction census fell 29.86M →
15.29M, heap allocations 34,025 → 22,030, collections 6 → 4.
The isolation does not include unrelated compiler or runtime changes.
See [ordered traversal evidence](linked-page-search-20261130.md) for the
separate BTree result and ordered snapshots consumed after mutation.

## Reproduction

```sh
base=artifacts/benchmarks/head-optimization/candidate/msync
new=artifacts/benchmarks/deep-optimization/candidate/msync
dotnet publish src/Msync.Cli -c Release -r linux-x64 --self-contained true \
  -p:RestoreLockedMode=true -o "$(dirname "$new")"
python3 tests/Performance/run.py --binary "$new" --baseline "$base" \
  --group applications --samples 7 --warmups 1 --route all \
  --distribution both --scale standard --seed 17 --cpu 7 \
  --workload signal-hysteresis --workload numeric-record-stream \
  --workload bounded-sensor-pipeline --workload live-policy-dispatch \
  --workload unicode-path-manifest --workload set-dedup \
  --workload bplus-inventory --workload heap-scheduler --workload ordered-calibration \
  --work .temp/deep/application-replay
python3 tests/Performance/summarize.py .temp/deep/application-replay
```
