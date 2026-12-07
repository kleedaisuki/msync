# Source-to-relocatable reuse: where compilation savings reach users

Fresh source execution used to run binding, semantic analysis, the LLVM-derived
middle end and HPIR lowering on every invocation, even when every compiler
input was identical to a prior successful invocation. An explicit `.mso`
already separated this work from contextual binding and effects. The [source
cache](../design/source-compilation-cache.md) applies that same separation to
repeated file-source `run` and `check`, without requiring the user to maintain a
second file. Source that changes, a new compilation identity, cold slots,
explicit compiler stages, REPL and source-free execution remain distinct.

## Counterfactuals that changed the design

The first run-only Native AOT precursor (`0d419698848f…`) saved end-to-end
wall time on the seeded standard corpus: 3.34× for Set and 10.90× for B+ over
seven randomized blocks against clean 0.9.9 (`8bb3bea01f19…`). Each invocation
ran the full program; the harness checked the independent fixture result.
These are warm compiler-output-cache launches, not cached program output.
Success depended on how much of the original path was compilation.

The subsequent integrated `e43040389ed4…` also used the cache for source
checks. Unlike a run, a check can accept a previously authenticated successful
full compilation without decoding the physical image. Nine randomized blocks
gave the following median paired wall ratios (clean control / warm candidate):

| Journey | Wall ratio |
| --- | ---: |
| 1-transfer source check | 0.78× |
| 128-transfer source check | 0.75× |
| Standard Set source check / source run | 8.19× / 3.52× |
| Standard B+ source check / source run | 25.29× / 10.54× |

The first two were regressions. Separate phase observations found 2.82/9.50 ms
in their entire uncached compilation, versus 5.68/8.35 ms just initializing and
computing the cache key on warm launches. A cache that helps a compiler-heavy
workload can slow a simple file-sync language program. The selected version
uses a cheap slot fingerprint to detect empty slots, defers creation and full
authentication until needed, and publishes successful compilations only when
their observed cost warrants reuse. A fingerprint never selects executable
content without authenticating the full input identity.

## Selected integrated image: 343b650ed876

Linux x64 .NET 11 Native AOT, same clean 0.9.9 control, nine randomized
four-arm blocks, CPU 12. Wall milliseconds below are **marginal medians**;
ratios are medians of **within-block** control/candidate ratios. They need
not equal the quotient of the displayed medians.

| Full CLI journey | Clean wall (ms) | Empty cache (ms) | Warm cache (ms) | Warm paired wall / CPU |
| --- | ---: | ---: | ---: | ---: |
| Standard Set source check | 204.28 | 190.48 | 31.37 | 6.52× / 6.93× |
| Standard Set source run | 258.56 | 268.03 | 78.20 | 3.21× / 3.37× |
| Standard B+ source check | 773.75 | 740.33 | 25.70 | **29.07× / 30.16×** |
| Standard B+ source run | 805.87 | 761.23 | 73.80 | **11.06× / 10.94×** |

Empty-cache paired wall ratios for the four rows were 1.039×, 0.976×,
1.002× and 1.046× respectively. These are integrated-image comparisons,
not evidence that writing a cache accelerates a cold compile. The source
check exceeds 20× for one compiler-heavy workload at this warm boundary.
Actually running that same application also incurs decode, bind, runtime
and input/output costs, so the complete user execution stays at 11.06×.

The initial nine-block small/batch screen remained noisy: warm-directory
paired wall 0.971×/0.712×, CPU 0.969×/0.915×. Neither exercised directory
acquired a cache entry. In a separate **41-block** four-arm repeat, CPU 13,
one-transfer checks were 16.53 → 17.22 ms (paired wall/CPU 0.974×/0.978×)
and 128-transfer checks 22.44 → 22.55 ms (0.985×/0.985×). The corresponding
cache-off candidate paired wall results were 0.985× and 0.955×. Thus the
large batch penalty did not repeat, but short checks do not gain speed.
Separate source traces confirm 0.03 ms slot selection, 0.01 ms empty lookup
and no digest provider or cache-file creation. These short-path results and
the application cells are not pooled.

The Native failure/context journey independently checked same-size/same-mtime
edits, changed optimization and source identities, successful checks without
decode, two real working directories with distinct transferred bytes, identical
cold/hit E0300 excerpts, recovery with fresh stdin, corrupted entry refresh,
storage failure, failed compilation and simultaneous fresh writers. The
existing real LLVM word32 cache journey also passed authenticated hits,
refresh and simultaneous writers after moving common private-file handling.

## Reproduction

```sh
taskset -c 12 python3 tests/Performance/Hpir/source_cache_pairs.py \
  --control OLD_NATIVE --candidate NEW_NATIVE --pairs 9 \
  --work .temp/source-cache-pairs
python3 tests/Msync.EndToEnd/source_cache_journey.py --binary NEW_NATIVE
```

All four arms are fresh CLI processes with identical source paths/content and
stdin within each cell. The sampling arms are clean baseline, candidate with
cache disabled, candidate with the cache directory initially absent, and a
candidate with a previously exercised cache directory. File-cache deletion
occurs outside the timed interval. The warmer of the last two may still select
direct compilation for inexpensive sources. CPU affinity, image/source digests,
individual CPU and wall observations, authenticated hits and phase evidence
are in `artifacts/benchmarks/source-cache-20261207/`. Registry/catalog changes,
concurrent publication, source diagnostics and cwd-sensitive transfers are
separate semantic concerns, not part of the latency ratio.
