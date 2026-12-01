# Crosscut Native AOT performance

Linux x64 with SDK 10.0.403. The integrated executable is
`4a7c38e0418e27cf096afe8948038def6045628ac6f660a33cbd287a3c55fc9b`,
compared to the previous verified image `f008b9f7e47c…` (R7). These
are executable hashes. Measurements do not combine workload distributions,
application routes, transports, or REPL session ages.

| Group | Faster by >5% | Within ±5% | Slower by >5% on first pass |
|---|---:|---:|---:|
| Application source / object / bound | 15 | 17 | 4 |
| CLI | 2 | 5 | 0 |
| Editor | 6 | 6 | 2 |
| Interactive | 6 | 0 | 1 |
| PTY session age windows | 8 | 2 | 0 |
| Local deployment | 2 | 4 | 0 |

These are magnitude thresholds, not statistical significance.
The application cohort uses 11 alternating pairs; CLI / editor /
interactive use nine observations per arm; local deployment seven.
The PTY session comparison is a ratio of single-session per-age p50s;
the independently [paired REPL control](repl-hir-snapshot-20261201.md)
provides stronger same-age evidence.

Against the original `44068d73` product image (`3abf3d05a88b…`), not
R7, an independent nine-pair run gives 25 of 36 application cells over
5% faster, ten within ±5% and one initially over 5% slower. The only
such cell, dominant-policy relocatable, is replayed in 48 randomized
blocks with the two byte-identical artifacts and both executables.
Its own-object result is −16.34% paired CPU / −15.78% wall; both
fixed-path new-vs-old comparisons are also faster. The original noisy
cell is retained and is not pooled. Separately, vs R7 the B+ standard
object is −6.0% wall and heap-scheduler object −16.8%; their source and
bound comparisons are retained separately in the same receipt.

The four warm application cells whose original wall timings were
more than 5% slower underwent randomized 4-arm reruns on fixed
artifacts, with 3 warmups/arm and 24 or 48 complete blocks. The Set
bound change becomes −0.77% paired CPU / −0.64% wall. The sensor
object becomes −2.04% / −2.63% and its bound route −1.74% / −0.73%.
Sparse numeric relocatable becomes +0.79% / −0.34%; the corresponding
bound route improves −6.97% / −7.50%. The repeats do not overwrite or
pool with the initial grid.

For local source-tree deploys, the staged-publication capacity change
gives −8.44% first deploy and −24.38% redeploy, retaining four dedicated
flush workers. The other four local deployment cells are within
±5%; independently checked small-file CLI tree copies give −7.17%
source and −6.83% object paired wall. Native failure preserves the
published prefix, removes owned temporary files and successfully
retries. SSH download also checks exact output, modes, nanosecond
mtimes, and a single authenticated session in each phase.

The [lazy Path snapshot](path-text-pipeline-20261201.md) work admits the
previously rejected stock `local-range-copy` corpus. All 15 extended
smoke fixtures now work on all three routes. Its standard 144-row
fixture gives source/object/bound wall p50 231.6 / 197.6 / 220.2 ms
(seven checked observations each). There is no before speed to divide
by: the old producer rejected this input. Timing is recording-off.
An initial separate instrumented smoke run overwhelmed the default
profile observer queue; it is retained as a failed diagnostic receipt,
not counted as a timing result. Lossless diagnostics in the actual
Native failure/success journey include growth, source and publication.

The metadata-only follow-up relinks the exact integrated Native AOT
object, changing only the native wrapper's accepted arguments. It adds
the two harmless modifiers used by automation, `--no-telemetry` and
`--no-config`, for version-only stdout pipes. The unmodified production
startup harness now measures 14.85 → 2.04 ms p50 (−86.09% median of
25 pairs), 24.22 → 3.07 ms p95. All 64 option/mode/descriptor comparisons
against R7 pass, including the managed error fallbacks; PIE remains.
This result does not accelerate source compilation entry or terminal
output. The relinked image is `3e556bdb123d…`.

The separate [LLVM cache provider study](llvm-code-cache-and-runtime-20261201.md)
changes one sidecar at a time with the same binary and already-populated
cache. It does not explain changes in these automatic x64 suite rows.
Likewise, isolated heap marking and Path construction controls attribute
mechanisms and are not substitutes for the production matrix.

The integrated Linux archive with the new LLVM 22.1.8 SHA bridge passes
the native provider smoke and its 502-entry manifest audit. An object
written by the BCL provider is read by the new provider and then the
BCL provider, keeping both SHA-256 and mtime identical. Unmodified
system LLVM without the optional export also passes compile and
fresh-process hit. This local sidecar requires glibc 2.38; it is not
native acceptance of the older floor, ARM64 or Windows.

Receipts, exact binary hashes, independent repeats, timing scripts,
and integration logs are under `artifacts/benchmarks/latency-continuation/`:
`crosscuts-core.json`, `crosscuts-other.json`, `crosscuts-cells.*`,
`crosscuts-local-sync.json`, `*-crosscuts-repeat.json`,
`sparse-crosscuts-factorial.json`, `path-stock-corpus.json`,
`path-stock-observer-overflow.json`, `crosscuts-original-core.json`,
`policy-original-crosscuts-factorial.json`, `crosscuts-ordered-containers.json`
and `version-modes/`. Packaged evidence is separately under
`artifacts/benchmarks/jit-tier/packaged-crosscuts-smoke/`.

The subsequent `55ca8f9fad8e…` follow-up passes the 36 application
oracles, maintained Path journey, redirected standard-I/O journey and
metadata compatibility. Its timing grid is a different cohort
(`next-core.json`). Fixed-path randomized repeats do not reproduce the
large sparse-source regression (−0.31% CPU / −0.44% wall), but reference
Set bound still gives +8.73% CPU / +6.92% wall versus `4a7c`; its
relocatable route improves −2.96% / −2.92%. Callgrind on the exact bound
artifact shows 224.07M → 222.59M whole-process instruction reads, so
extra instruction reads do not explain this wall result. The follow-up
is not treated as a uniformly faster replacement.

## Unified native-vs-original measurements

The next frozen project, `817585917d8ce525c04ba306c8237efc56df7e675897853ba725a3b636acfe57`,
combines direct heap-array edge traversal, the flat Path cohort queue,
LLVM Connection/Process emission and the first complete named prompt
journey. The source manifest and Native AOT publish receipt are
retained at `artifacts/benchmarks/latency-continuation/unified/`.
This is not the final freeze of the subsequent retained-input direct
function and conversion compatibility work.

Against original `44068d73`, the 11-pair Linux x64 application run
gives **28/36 over 5% faster, 6 within ±5%, and 2 over 5% slower**.
The two slow cells are replayed in independent 48-block experiments
with the original executable repeated as an A/A control. Signal source
is +0.24% CPU / +0.64% wall, while the dominant-policy byte-identical
portable object is −6.92% CPU / −4.79% wall. The A/A wall shifts are
−0.91% and −1.11%; the initial slowdowns are not reproduced. These
cohorts are separate, not pooled replacements for the grid.

Set's old bound slowdown is also not reproduced in either independent
48-block same-path replay: `55ca` vs `4a7c` is +0.65% or −0.51%
paired wall, while the new unified image is −5.34% wall / −5.12% CPU
in the latter block. That run's A/A repeats exactly the `4a7c`
binary and artifact path and gives +0.75% paired wall. All outputs
are independent-oracle checked; A/A measures host variability, not
a significance interval. Repetition and CPU placement follow the
practical [LLVM benchmarking guidance](https://llvm.org/docs/Benchmarking.html).
Changing the experimental unit to whole executions or equal-age requests
rather than pooling them is also consistent with the distinction between
levels of variation in [Kalibera and Jones](https://kar.kent.ac.uk/33611/).

The previously fixed stock Range<Path> source is now a valid common
before/after control. Seven alternating actual CLI pairs compare
`4a7c` to `817585`; all file hashes, flat names and unselected
outputs match the existing 144-row oracle:

| Standard seed | Source | Relocatable | Bound |
|---|---:|---:|---:|
| 17 | −44.03% | −45.77% | −51.07% |
| 503 | −42.76% | −45.95% | −44.74% |

These are paired wall effects. Two-row smoke cells are mixed, and
standalone component allocation grows about 25% cumulatively while
the shared publication queue, copy buffer and worker limits remain
8 stages, 64 KiB, and 4 workers. The exact native failure controls
retain E0300 and its excerpt/cause, publish only the prefix, preserve
receive-side unrelated data, clean up private files and pass recovery.
The intermediate-target-link control also matches the older ordered
semantics; it is a real effect, not a simulator.

The separate six-cell default local deployment run compares directly
to R7: source-tree −7.81% first deploy / −20.30% redeploy, release
−12.74% / +2.02% and artifact −0.54% / −1.97%. The incremental
comparison to `4a7c` is mixed, including a +5.29% first source-tree
repeat and −1.54% redeploy. Scalar tree copying does not use the flat
Path cohort, so the Range effect is not extrapolated to that workload.

All 13 typed controls pass an independent oracle on source, object and
retained bound input, including staged compilation and physical,
automatic and explicit LLVM modes. At 32,768 runtime-fed operations,
the automatic-only nine-pair CPU sample gives Path −35.4%, String
−23.4%, Type −22.1%, Connection −29.8%, Process −10.5%, Range −7.4%,
Object −4.0%, Word32 −63.2%, and scalar parse −9.1%. These per-type
fixtures are not app-wide gains. The initially slower Number, Bool
and Function controls are retested using 48 randomized blocks,
two original A/A arms, own and common artifact lanes, and exact
output. Own-artifact CPU / wall changes are +0.10% / −1.05%,
+2.72% / +2.83%, and −0.11% / −1.37%. The Bool A/A wall is +4.20%;
none of those is evidence of a universal speedup.

Against R7, the default CLI startup is 12.29 → 1.92 ms p50 (−85.9%
paired) and the 400-declaration editor open+hover is 47.04 → 13.42 ms
(−67.9% paired). Unpaired default-suite fixed-REPL ratios initially
suggest a slowdown. Equal-age dual colored PTY execution, 512
submissions in each of fixed and growing workloads, does not reproduce
it: four age windows each improve by **4.8–13.6% fixed** and
**4.8–21.0% growing** in paired Enter-to-next-prompt wall. The
per-window distributions are retained; they are not pooled or
reported as a general p99 result.

The exact packaged archive is independently extracted and passes the
real standard-library and fresh-process LLVM cache compile/hit
smoke. Its 502-entry manifest and byte-identical re-archive verify
the exact CLI and pinned bridge library. `readelf` reports glibc
**2.38 for both the Debian CLI and sidecar**, so those artifacts are
not the Ubuntu 22.04 release-floor proof. Raw archive and receipt:
`dist/unified-validation/` and `unified/package.json`.

The explicit cached-LLVM million-operation probes on this image
improve Connection CPU by 69.16% and Process by 13.11% compared to
the earlier bridge-only LLVM image. The separate 8M-sample signal
repeat is **+7.28% CPU**, despite a byte-identical native loop object;
the earlier timing delta is not attributed to the newly emitted type
operations. It does not reproduce in the independent
[24-block A/A-controlled rerun](llvm-cache-hash-and-native-imports-20261201.md#preserved-numerical-timing-delta).
The earlier underlying data are
`artifacts/benchmarks/jit-tier/unified-imports-pairs.json` and
`unified-signal-repeat.json`.

A separate CLI built from the same frozen source **inside Ubuntu 22.04**
is `db105cf6d23f…`. It imports at most GLIBC_2.34, actually runs on
the image's glibc 2.35, and produces the independent oracle from the
detached frozen signal under x64 auto. The independent Jammy LLVM source
build and SQLite also require no more than 2.34. The extracted archive
passes the actual typed cold/cache-hit smoke on glibc 2.35 and the
526-entry package audit. See `unified/jammy-cli-smoke.log` and
`artifacts/release-validation/jammy-20261201/root-alignment-evidence.json`.

## Combined LLVM, numerical and borrow-cursor freeze

`5288ccc9821fb02990926a73d53a7cc55078a69e3e56eda548d67c955602dd1f`
includes the ordering/OOM corrections, x64 + LLVM FutureLift, the
two optimizer de-duplications, the borrow cursor split and the LLVM
x64 exact-integer lowering. It does not include the in-progress REPL
carrier compatibility work or the x64 leaf-call proposal. The nine-file
final overlay, immutable source manifest and actual output receipts are
under `artifacts/benchmarks/latency-continuation/unified-cohort-llvm-heap-number/`.

Detached Process executes 100,001 lifts with 200,000 dependencies in both
cold LLVM and fresh-process cache-hit runs; 99,997 lifts take the native
path. The hit emits no IR. A real missing executable with two native
lifts retains the original error/status/excerpt and a real child succeeds
on retry. The 2M signal emits six actual hardware-exact conversion sites
and observes 10,192,672 integer remainder executions with exact output.
The sampled Set and sparse bound runs keep each collection's respective
live/reclaimed counts, bytes, edges and borrow matches. Sparse now retains
39,475 known adjacent leaf owners through the direct header path in five
collections; the seven-collection Set uses none. The exact combined DLLs
also run the 219-operation/carrier LLVM matrix and the raw floating boundary
and alias contracts. These are mechanism checks, not timed samples.

The original optimized CLI `3abf3d05a88b…` versus this image gives 26/36
application cells over 5% faster, seven within ±5% and three over 5% slower
on the first standard, two-distribution application screen (source/object/
bound, 11 pairs). A separate build job briefly used the same logical CPU for
28 seconds during that run; the raw grid and overlap are retained. The
three apparent slow cells are independently replayed after that job moves
away, in 48 randomized blocks each with the identical original as an A/A
arm, the candidate on the exact original path/artifact, and on its own:

| Initially slower cell | First paired wall | Common-artifact CPU / wall | Own-artifact CPU / wall | A/A CPU / wall |
|---|---:|---:|---:|---:|
| Live policy, reference bound | +13.18% | −10.11% / −9.52% | −12.11% / −12.85% | −1.33% / −0.47% |
| Signal, long-bursts object | +10.14% | +0.75% / −0.19% | +3.59% / +2.92% | −1.87% / −3.51% |
| Sparse numeric object | +6.76% | −8.89% / −6.68% | −3.97% / −3.96% | +4.04% / +3.98% |

No >5% regression reproduced. This is not a pooled result or proof that
every application cell gets faster. It does not replace the remaining
unified interactive/editor/installation platform gates.

The **same** 5288 executable subsequently completes the other five
default-group lanes against 3abf, for 80 independently checked cells
including the 36 above. `six-groups.json` and `six-groups.md` preserve
the first measurement without overwriting it with repeat results:

| Group | Cells | Over 5% faster | Within ±5% | Over 5% slower |
|---|---:|---:|---:|---:|
| Application | 36 | 26 | 7 | 3 |
| CLI | 7 | 3 | 2 | 2 |
| Local deployment | 6 | 2 | 4 | 0 |
| Interactive | 7 | 3 | 3 | 1 |
| Editor | 14 | 5 | 5 | 4 |
| PTY session | 10 | 5 | 2 | 3 |

These are magnitude thresholds, not significance calls. The session
group compares unpaired session window medians in the initial grid.
The six groups use different semantics and denominators; there is no
single pooled percentage.

- CLI startup is 20.77 → 2.54 ms marginal p50 (−88.15% paired). The
  initial short-check and single-file-source increases do not reproduce
  in 48 exact three-arm suite blocks: candidate wall −2.70% and −3.97%;
  control A/A +1.59% and −2.89%. Both routes retain the original checked
  output/file metadata.
- Flat400 open and typed hover is −65.40% in the initial editor grid
  and −66.35% in an independent 31-pair run. Its +25.1% repeated-token
  and +52.8% completion-after-burst cells become +1.17% and −20.15%;
  A/A shifts by +3.01% and +14.24% on these same requests. Other initial
  editor slow cells also do not reproduce. A 61-request standalone
  hover repeat is +2.77% paired/A/A −1.52%, not the initial +10.90%.
- Equal-age colored dual PTY compares the exact 512 submissions, paired
  by age with alternating order. All four fixed-state windows improve
  7.6–21.6% and all four growing windows improve 7.8–14.9% in paired
  Enter-to-next-prompt wall. The test does not compare PTY startup.
- The default local deployment includes unchanged/mixed cells, not a
  universal I/O claim. The larger Path-cohort gain applies to its separately
  verified list-driven route, not to all tree copying.

The `typed-all.json` receipt separately covers 13 exact native type/
numeric controls across source, relocatable and source-free bound stages
and off/auto/LLVM execution; this is functionality coverage, not another
timed comparison. All latest group and targeted replay receipts live in
the 5288 directory named above.

### Packed Native AOT startup image d6a308e7ba9b

This is the same compact executable pipeline and guest/runtime source freeze as
`7d635955e2ba…`, with the Linux Native AOT startup pack integrated into
its normal SDK publish. See [the mechanism and migration receipts](native-aot-startup-layout-20261201.md#predecode-the-net-startup-stream-at-build-time).
Against original `3abf3d05a88b…`, all 80 default latency cells complete:

| Group | Cells | Over 5% faster | Within 5% | Initially over 5% slower |
|---|---:|---:|---:|---:|
| Applications | 36 | 33 | 3 | 0 |
| CLI | 7 | 7 | 0 | 0 |
| Local I/O | 6 | 3 | 3 | 0 |
| Interactive | 7 | 5 | 1 | 1 |
| Editor | 14 | 7 | 7 | 0 |
| REPL session | 10 | 7 | 0 | 3 |

The exact replays use telemetry off. The two check routes are 10.02% and
12.70% faster; the single-file source and object copies are 6.48% and
14.13% faster. The bare metadata startup row is −88.12% versus the
old reference and still uses the separate native metadata path. Its
speedup is not attributed to predecoding. The targeted 48-block compact
A/A/A/B cohorts and separate LSP/first-prompt/same-age controls are summarized
in the startup note rather than pooled into these cell counts.

The separate opt-in CLI saturation diagnostic checks all requests on
frozen bound artifacts, 24 requests per measurement, three samples each,
and seven explicitly assigned CPUs in a 12 CPU / 24 GiB bounded scope.
Median closed-loop requests/second (not request latency and not part of
the 80 latency cells):

| Workload | 1 worker | 4 workers | 7 workers |
|---|---:|---:|---:|
| Signal hysteresis | 26.67 → 30.42 | 119.24 → 114.44 | 142.93 → 155.17 |
| Set deduplication | 12.14 → 13.51 | 46.54 → 52.08 | 65.24 → 63.77 |

Three samples show a positive single-worker direction and mixed
saturation behavior, not a universal throughput gain. Raw checks,
individual samples, affinity and scope are in `throughput.json` and
`throughput.sqlite` beside the six-group comparison.

### Combined production image 664b81158bde

This freeze includes generation-owned UTF-8 token arrays, long-session startup
image retirement, retained dominator/SCCP analysis reuse, the two selected
x64 Number mechanisms, and the ORC bridge binding with serialized observers.
All 80 default latency checks again complete against `3abf3d05a88b…`. The
initial screen has 64 pairs/cells more than 5% faster, 12 within 5%, four
over 5% slower; these counts do not pool unlike workloads or imply a
universal latency/throughput win.

| Group | Cells | Over 5% faster | Within 5% | Initially over 5% slower |
|---|---:|---:|---:|---:|
| Applications | 36 | 33 | 2 | 1 |
| CLI | 7 | 7 | 0 | 0 |
| Local I/O | 6 | 2 | 3 | 1 |
| Interactive | 7 | 5 | 2 | 0 |
| Editor | 14 | 7 | 5 | 2 |
| REPL session | 10 | 10 | 0 | 0 |

The 48-block Signal bound follow-up is −9.91% paired CPU / −11.19% wall
(A/A −1.74% / −2.38%); the reported +12.94% wall screen does not reproduce.
The 23-pair artifact-batch redeploy is −3.40% wall and flat400 selected
completion resolution is −2.87% in a separate 31-pair editor cohort.
Realistic typed hover does reproduce at +8.51% paired wall
(p50 0.361 → 0.384 ms). The producer versus transport attribution remains
open. Data sources: `six-groups.json`, `signal-bound-repeat.json`,
`negative-repeats.json` in
`artifacts/benchmarks/latency-continuation/unified-cohort-parallel-verified/`.

The actual native Number recurrence at 8,388,608 iterations uses the same
detached bound artifact on both images: **−7.43% paired CPU / −7.03% wall**,
31/31 faster, with A/A −0.49% CPU. Keep this release-image result separate
from the isolated selected numerical mechanisms' −12.07% CPU. The same
release freeze verifies all thirteen typed routes with the interpreter,
native auto, and explicit LLVM, including the staged cross-artifact journey.
Startup source pages are again absent after actual REPL/LSP readiness on
the combined image. LSP readiness is mixed between 12- and 48-block
memory-probe cohorts (+7.30% and +6.22% against the previous startup-only
image; 48-block A/A +4.35%), while the separately controlled product suite
shows −7.49% versus the original reference. The memory delta itself is
about 6.9 MiB in both real service processes.

### Combined InstCombine scratch and direct hover image cd284b8b30a1

The same Linux x64 CLI freeze now includes
[InstCombine scratch retention](compiler-instcombine-work-20261201.md#follow-up-on-the-combined-native-aot-image)
and [direct occurrence selection](editor-hover-20261201.md). Executable SHA-256
`cd284b8b30a12d50f82732bcb2a09edef292ee5de1a5934cf0621a01f441e275`.
All 80 default cells complete against original `3abf3d05a88b…`: 63 more
than 5% faster, 12 within 5%, and five initially more than 5% slower.
Changes are telemetry-off wall comparisons; request pairs and separately
run PTY medians use the boundaries labeled in the receipts.

| Group | Cells | Over 5% faster | Within 5% | Initially over 5% slower |
|---|---:|---:|---:|---:|
| Applications | 36 | 34 | 1 | 1 |
| CLI | 7 | 7 | 0 | 0 |
| Local I/O | 6 | 4 | 2 | 0 |
| Interactive | 7 | 6 | 0 | 1 |
| Editor | 14 | 6 | 6 | 2 |
| REPL session | 10 | 6 | 3 | 1 |

Targeted repeats on the same image do not reproduce the five initial negatives:

- Bound sensor, same detached executable and exact output, 48 balanced A/A/B
  blocks: −13.35% CPU / −14.01% wall; A/A −6.66% / −8.10%. This rules out
  the initial +6.49% wall result at this resolution, not all host noise.
- Persistent REPL copy, six fresh session permutations with 12 paired
  exact file writes each: +2.48% wall, A/A +0.28%.
- The 48-pair real editor journey gives first/selected completion resolve
  −1.1%/−2.2% and typed hover **−4.0%** (0.315 → 0.289 ms),
  versus +8.51% typed hover on the prior image. That editor cohort's +7.9%
  repeated-token first-window result does not reproduce in the dedicated
  48-block exact token control (after actual typed hover): −10.54% repeated
  request wall versus A/A −2.50%. First full token −3.67%, A/A +1.92%.
- The fixed-session 257–384 window is −9.98% wall / −11.31% process CPU
  when alternating identical-age submissions across two colored PTYs,
  instead of +15.52% in the initial separately run sessions. All four fixed
  and all four growing windows are faster in this paired experiment; this
  is not a universal p95 result.

All 13 typed cases pass source/object/bound/staged/detached execution in the
interpreter, native auto and explicit LLVM. The current CLI with the exact
Jammy LLVM payload still generates overlapping B+ partitions, then links the
unchanged cached objects without IR/codegen; invalid input yields E0300 at the
original source range and the valid retry passes. This tests the Linux x64
cohort, not the native Windows/ARM64 payloads.

Raw suites, individual controls, exact image and input identities:
`artifacts/benchmarks/latency-continuation/combined-scratch-editor/`.

The separate opt-in saturation diagnostic also completes on this same
image: 1,440 verified requests, zero failures, five repetitions of 24
bound requests per image/workload/concurrency. The enforced scope uses
seven assigned CPUs and 24 GiB. Median successful requests per second:

| Workload | 1 worker | 4 workers | 7 workers |
|---|---:|---:|---:|
| Signal hysteresis | 30.93 → 32.82 (+6.1%) | 108.30 → 116.49 (+7.6%) | 155.04 → 162.23 (+4.6%) |
| Set deduplication | 12.34 → 13.43 (+8.8%) | 46.18 → 49.93 (+8.1%) | 63.66 → 69.58 (+9.3%) |

This improves the measured cells rather than extrapolating across workload
ranges, larger worker populations, or the separately reported ORC cold CPU
trade-off. The JSON/SQLite receipts record every invocation outcome and the
actual affinity, memory peak and CPU quota.

### Combined semantic graph and x64 allocator image c3080c857b92

The next Linux x64 build includes the accepted
[terminal callable-domain projection](compiler-semantic-graph-arrays-20261201.md)
and [heap-owned x64 bump window](native-inline-allocation-20261201.md), along
with scratch retention and direct hover. Executable SHA-256
`c3080c857b922e7e97aad6269a69118a6937ef57d3ad6e41bda55f717027ced4`.
All 80 default cells complete against the same original `3abf3d05a88b…`.
The 62 faster, 13 neutral and five initially slower cells below are the
unchanged first-screen counts, not reclassified using separate cohorts.

| Group | Cells | Over 5% faster | Within 5% | Initially over 5% slower |
|---|---:|---:|---:|---:|
| Applications | 36 | 31 | 5 | 0 |
| CLI | 7 | 5 | 2 | 0 |
| Local I/O | 6 | 5 | 1 | 0 |
| Interactive | 7 | 4 | 2 | 1 |
| Editor | 14 | 7 | 3 | 4 |
| REPL session | 10 | 10 | 0 | 0 |

Targeted repeats on the same binary resolve all five first-screen negatives.
The 48 complete editor pairs have realistic selected resolve −0.1%, flat400
completion after burst −12.3%, whole burst −9.3%, and selected resolve −5.1%.
Realistic typed hover itself is near parity. The six-permutation, 72-request
persistent REPL copy control reports −0.24% wall (same-image A/A −1.89%).
The new overlay also saves **3.95% CPU / 4.43% wall** on the same detached
sparse artifact versus immediately preceding `cd284b8b30a1…` in 48 randomized
A/A+B blocks (A/A +0.39% CPU / +0.29% wall).

The exact final image passes 13 types through source/object/bound/staged/
detached routes in off, auto and explicit LLVM, and the same three-partition
ORC cold/warm/source-diagnostic/retry journey. The real persistent REPL's
output and diagnostics are byte-identical to the independent allocator
fixture; E0300 remains owned by the earlier submission, with same-session
recovery and retained aliased values. Native B+ source with detailed
observations emits the original object bytes and records the owning callable
graph with nine rounds and 26,943/21,370 scope/function queries.

The separate warm Process 1M control keeps the exact same Jammy LLVM sidecar
and bound program for both images, 24 balanced permutations on CPU 5:
candidate arms −0.96% / −2.58% CPU against A/A −2.10%. A separately measured
isolated allocator image repeats to +1.01% against A/A +0.50%. There is no
repeatable material warmed Process regression on these controls; the
isolated first-screen increase is retained in the allocator notes.

The bounded saturation cohort verifies 1,440 requests with zero failures,
five 24-request samples per image/workload/concurrency, seven assigned CPUs
and 24 GiB. Median successful requests per second:

| Workload | 1 worker | 4 workers | 7 workers |
|---|---:|---:|---:|
| Signal hysteresis | 27.83 → 31.97 (+14.9%) | 105.12 → 119.08 (+13.3%) | 150.95 → 156.94 (+4.0%) |
| Set deduplication | 12.56 → 13.83 (+10.1%) | 46.68 → 53.10 (+13.8%) | 68.40 → 67.86 (−0.8%) |

This is a different executable and scope from the preceding saturation
cohort. It does not show a seven-worker Set gain. Exact overlays,
binary, independent repeats, benchmark samples and SQLite evidence are in
`artifacts/benchmarks/latency-continuation/combined-semantic-allocator/`.

### Combined CFG scratch, startup, and completion image a7915486ee8e

The next Linux x64 Native AOT image adds [CFG scratch reuse](compiler-simplifycfg-scratch-20261201.md),
[fused startup copy and rebase](native-aot-startup-layout-20261201.md#fuse-the-x64-copy-and-address-rebase),
and [direct completion resolution](editor-completion-resolve-20261201.md).
Its executable SHA-256 is
`a7915486ee8e34c8675b75a65fabedfd934e4d4ac53a78fceaca82aa16bc6a9c`.
All 80 default cells pass against the same original `3abf3d05a88b…`.
This is the first-screen count at the descriptive 5% threshold, not a
significance claim for every cell.

| Group | Cells | Over 5% faster | Within 5% | Over 5% slower |
|---|---:|---:|---:|---:|
| Applications | 36 | 31 | 5 | 0 |
| CLI | 7 | 7 | 0 | 0 |
| Local I/O | 6 | 3 | 3 | 0 |
| Interactive | 7 | 6 | 1 | 0 |
| Editor | 14 | 8 | 6 | 0 |
| REPL session | 10 | 5 | 5 | 0 |

In 48 balanced blocks against the immediately preceding `c3080c857b92…`
image, small artifact check is 7.43% faster and LSP initialization 8.98%
faster on paired wall time (same-image A/A +2.05% and +2.13%). The isolated
CFG and completion reports use other exact image pairs and their deltas
do not add to these numbers.

The separate paired PTY journey alternates the same submission ages in two
actual persistent processes. Across four 128-submission age windows, paired
Enter-to-prompt wall is 3.3–16.6% lower for the fixed state and 5.1–15.9%
lower for growing state (against `3abf3d05a88b…`).

All 13 typed cases pass source/object/bound/staged/detached execution with
interpreter, native auto and explicit LLVM. The current CLI and release LLVM
payload generate three overlapping B+ partitions; the warm run links cached
objects without generating IR or machine code again, and invalid input
preserves the original E0300 and source before a successful retry.

Exact images, source overlays and raw receipts:
`artifacts/benchmarks/latency-continuation/cfg-startup-editor/`.

### Combined buffered input and scalar type resolution image 95e1033a4639

The next Linux x64 Native AOT image layers
[synchronous completed buffered-line reads](redirected-input-20261201.md)
and [terminal scalar type resolution](compiler-terminal-type-resolution-20261201.md)
on the preceding combined image. SHA-256:
`95e1033a4639eab5a8bed90a05efa28445df8802b1fb02e07070c0454a67bdd6`.
All 80 default cells complete against `3abf3d05a88b…`. The unmodified
first-screen count is 64 faster, 14 within 5%, and two initially slower:

| Group | Cells | Over 5% faster | Within 5% | Initially over 5% slower |
|---|---:|---:|---:|---:|
| Applications | 36 | 34 | 2 | 0 |
| CLI | 7 | 7 | 0 | 0 |
| Local I/O | 6 | 4 | 2 | 0 |
| Interactive | 7 | 4 | 3 | 0 |
| Editor | 14 | 9 | 3 | 2 |
| REPL session | 10 | 6 | 4 | 0 |

Targeted editor controls are separate, not promotions of the rows above:

- The one-request realistic repeated-token screen is +10.33%. The full
  48-block repeat is +7.31% (same-image A/A −7.81%). The independent steady
  endpoint control after real typed hover sends 31 identical requests per
  fresh process and measures −8.54% per-session median (A/A −0.72%); first
  token is −2.20% against A/A −2.01%. This establishes an endpoint gain in
  its sustained request distribution, not a lower latency on every journey.
- Flat400 completion after burst is +5.67% on the screen. A full 48-block
  repeat gives +13.66% alongside +13.14% A/A, which does not establish a
  candidate-specific regression. Whole burst is separately −11.57%
  against +6.82% A/A.

The input-only predecessor `df61a2839cd3…` versus `a7915486ee8e…` saves
17.01% CPU and 16.44% wall on the same bound 224,000-line policy artifact
with an independent result oracle, and passes split Unicode, CRLF, early
failure source ownership, same-session recovery and PTY cancellation.
The short default policy route is not equivalent to this long-input control.

All 13 typed cases pass the staged/source/object/bound/detached interpreter,
auto and explicit LLVM checks for `95e1033a4639…`. The actual Linux LLVM
journey again observes overlapping cold partitions, link-only warm cache,
an identical source error and successful retry. Raw exact images, suite
receipts, editor A/A controls, typed and LLVM outcomes:
`artifacts/benchmarks/latency-continuation/cfg-startup-editor-input-types/`.
