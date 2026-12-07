# Linux x64 whole-product latency: six default groups plus loopback SSH

The published 0.9.9 image completed **92 distinct wall-latency cells** with
the harness oracles: 36 application cells, 18 tree deployment cells, 14
editor cells, 10 PTY session cells, 7 ordinary CLI and 7 persistent
interactive cells. These categories have different latency boundaries;
cell counts measure coverage, not usage or business value.

## Revision B: matched result

**92/92 wall-latency cells passed their user-facing oracles; 0/92 reached 20×.** The fastest measured ratio was 2.74× for the broad-expiring-window Set run from source. These are final integration measurements, not extrapolations from its separately measured numerical-loop microbenchmark.

The paired control was SHA-256 `8bb3bea01f19902956f18b839ea1daa411d4f09278713a240038f076af2ce09a`; revision B was `343b650ed8762e319d91cff7c98832fa6cd495089b46173c40ffee2125bf60fc`. The [portable measurements](whole-product-20261207.json) include both image and sidecar hashes, harness configuration, timings for every cell and the estimator used. The two hashes differ from the separately frozen release snapshot below.

| Group | Cells | At least 20× | Observed ratio range |
| --- | ---: | ---: | ---: |
| applications | 36 | 0 | 0.74–2.74× |
| cli | 7 | 0 | 0.79–1.22× |
| editor | 14 | 0 | 0.66–1.91× |
| interactive | 7 | 0 | 0.98–1.32× |
| io | 18 | 0 | 0.89–1.11× |
| session | 10 | 0 | 0.82–1.17× |

| Selected matched workload | Control p50 (ms) | Revision B p50 (ms) | Speedup |
| --- | ---: | ---: | ---: |
| Set, broad expiring window, source | 228.697 | 91.149 | 2.74× |
| Set, reference, source | 208.737 | 79.105 | 2.63× |
| Set, reference, portable object | 66.014 | 57.557 | 1.11× |
| Set, reference, bound | 66.414 | 77.976 | 0.92× |
| Local source tree, first deploy | 222.434 | 230.604 | 0.96× |
| SSH upload source tree, first deploy | 500.888 | 583.442 | 0.90× |
| SSH download source tree, first deploy | 733.400 | 664.491 | 1.10× |
| REPL scalar, persistent | 2.550 | 1.989 | 1.08× |
| Editor, 400 bindings, whole edit burst | 36.947 | 38.738 | 0.99× |
| PTY, growing state, submissions 193–256 | 11.299 | 9.692 | 1.17× |

Speedup is the median of baseline/candidate pairs where applicable, so it need not equal the ratio of the two marginal medians. On the default application matrix, the substantial source gains coexist with very different object and bound results. In all 72 measured SSH invocations across both arms, the harness observed exactly one client, one authentication and one session. These same-host deployment and receipt counts say nothing about WAN round-trip time or how often a user runs a source script.

The B broad screen put the 128-statement source check at 0.79×. An independent 41-block four-arm [cache admission repeat](source-compilation-cache-20261207.md) with no cache entry ever created returned 0.985× paired wall and CPU for that check. Three-pair screens can discriminate a large target but do not convert every apparent regression or gain into a stable effect.

A separate 21-pair B editor repeat checked the largest submillisecond outliers.
Typed hover and repeated semantic tokens measured 1.03× and 1.06×, rather
than the broad screen's 0.71× and 0.68×. Realistic selected completion
resolution retained a smaller penalty: control/candidate p50 0.208/0.230 ms,
paired ratio 0.85×, versus 0.66× on the screen. The flat-400 initialization
screen's 1.91× gain also disappeared (repeat 0.96×). Receipt:
`artifacts/benchmarks/whole-product-20261207/revision-b-editor-repeat.json`.

Reproduce the full B matrix with the release command below, replacing its binary with B, adding `--baseline CLEAN_AOT`, changing affinity to `--cpu 6` and using a fresh `--work` and `MSYNC_SOURCE_CACHE` directory. Full original group receipts, oracles and logs are in `artifacts/benchmarks/whole-product-20261207/candidate-b-raw/`.

## Release snapshot

The release executable was SHA-256
`88bf4cca55ae3442536c4b813847e5dfc859dd1641701ab522a3e6298724b534`,
matching the packaged manifest. The snapshot used Linux x64, CPU 10, Auto
tier, three observations and one warmup where supported, seed 17, standard
size, both application distributions, all three routes, and both first
deployment and redeployment on each transport. Each PTY case was one
256-submission session with separate 64-submission age windows.
The host also had an unrelated long-lived VM assigned CPUs 8–10; these
numbers are a workload snapshot, not an arm of a speedup comparison.

| Selected release journey | Wall p50 (ms) |
| --- | ---: |
| CLI version / small check | 1.605 / 15.206 |
| Set reference, source / object / bound | 626.370 / 107.984 / 104.530 |
| Signal reference, source / object / bound | 186.173 / 64.313 / 45.009 |
| Source tree, local first deploy / redeploy | 281.395 / 387.128 |
| Source tree, SSH upload first deploy / redeploy | 569.172 / 1,552.414 |
| Source tree, SSH download first deploy / redeploy | 802.682 / 679.266 |
| Persistent LSP hover / edit-to-response | 0.211 / 6.728 |
| Editor 400-binding completion after edit burst | 23.579 |
| PTY fixed state, submissions 193–256 | 5.888 |
| PTY growing state, submissions 193–256 | 16.859 |

### Launch boundary control

A stripped static x86-64 ELF consisting only of a Linux `write` of the
12 expected stdout bytes and `exit(0)` was compared with the same-toolchain
clean 0.9.9 control running `--version`. Fresh processes, same argv tail,
stdout/stderr pipes, /dev/null stdin and byte-exact oracle, CPU 6,
256 randomized pairs after four warmup pairs. Python subprocess launch through
output collection and wait took median **2.330 ms** for the AOT CLI and
**0.929 ms** for the static control. A 20× target against this AOT control
implies 0.117 ms. The control demonstrates a substantial outer cost on
this host, not a mathematical lower bound on every implementation, CPU
or process-launch API. The release snapshot above uses a separate harness
and CPU; its release timing is not the denominator of this comparison.

### Reproduce

```sh
python3 tests/Performance/run.py --binary artifacts/publish/linux-x64/msync \
  --cpu 10 --route all --samples 3 --warmups 1 --scale standard \
  --io-transport local --io-transport ssh-loopback --io-transport ssh-download \
  --work .temp/whole-baseline-20261207
```

Local receipts: `artifacts/benchmarks/whole-product-20261207/release-raw/`,
`release-summary.json`, `release-summary.md`, and
`version-boundary-control.json` in the same artifact directory.

## Intermediate attribution control

An intermediate integration image (`0d419698848f…`) ran against a clean
same-toolchain control (`8bb3bea01f19…`) on CPU 6. The 36 application,
14 editor, seven interactive and ten session cells passed; zero of these
67 cells reached 20×. The largest measured ratio was 3.12× on repeated Set
source. This image predates the final integration and does not stand in
for it. Three-pair screens discriminate large targets cheaply; small
regressions require repetition. Two examples illustrate why:

* Flat-400 open hover initially appeared 0.60×. In a separate 15-pair
  editor run the paired ratio was 0.98×.
* Reference numeric-record-stream on bound code fluctuated on the busy host.
  A second 15-pair application run measured 0.72×, but a separate 24-block
  randomized crossover checked the same input/output and additionally
  recorded child CPU. Clean control/old artifact: 32.29 ms wall, 29.89 ms
  CPU; precursor/old: 27.29/24.82 ms; precursor/its own: 26.60/25.39 ms.
  This crossover did not confirm the screen's penalty. The older loader
  rejects the newly produced range-buffer layout, so the three arms compare
  matching pairs and a new runtime loading the old artifact, not an
  unsupported old runtime loading a new artifact.

The raw intermediate results and focused repeats are kept under
`artifacts/benchmarks/whole-product-20261207/` alongside the release snapshot.

## Matched full-product design

Integration A (`e43040389ed4…`) ran all 92 matched cells against the
same-toolchain control (.NET SDK 11.0.100, Linux x64 Native AOT). Every oracle completed. Zero cells reached 20×;
the best paired ratio was 2.96× (reference Set from source). The small
file/source regression screen (0.67×) led to separate checks on source-cache
admission and a revised candidate. All paired upload/download observations
used one SSH client, authentication and session per invocation on both arms.

The independent full-product runs use CPU 6 for the harness and descendants.
Each arm compiles its own artifacts. Regular invocations are fresh processes
with warm OS pages; the standard benchmark's warmups give repeated source
paths a chance to hit the candidate's normal on-disk source cache. One
initially empty private cache directory is dedicated to each integration
experiment. These source timings are not first-ever compilation times. The
session baseline and candidate are independent age-matched PTYs, not pairs
of individual key events; the session startup cell has one observation per
arm. Every table is a screen for a large target; 3 pairs do not estimate
small regressions or tails precisely. The suite supplies no representative
workload weights, so a change in a cell cannot establish average production
speedup. OpenSSH 10.0p2 loopback and local ext4 are the transport and filesystem tested; production WAN behavior needs its own lane.

## One continuous author-to-deployment workflow (revision B)

A separate experiment times five actual sequential CLI processes as one operation,
rather than adding medians from unrelated metrics. In a fresh workspace, a
developer checks a file, runs it locally, explicitly compiles the prepared
program, uses a second msync script to deploy the bound file, and runs that
file from a staging directory without source. Each sample starts with a new
private source cache; the check can benefit the following source invocation
only under the ordinary product policy. Explicit compilation is still real work.
The local and deployed runs receive different runtime inputs (seeds 17 and
18), with independent result oracles, and the deployed bytes must equal the
compiled bytes. Fixture setup and verification are outside the timed interval;
process creation, output collection, binding, durable file installation and
execution are inside.

| Standard fixture | Clean control p50 | Revision B p50 | Median paired wall speedup |
|---|---:|---:|---:|
| Numeric record stream | 319.65 ms | 365.15 ms | 0.95× |
| Set deduplication | 1,607.95 ms | 1,260.10 ms | 1.28× |

Linux x64 CPU 3, nine randomized pairs after one warm-up pair; these busy-host
screens distinguish this full workflow from the much larger gains in particular
hot loops or cached checks. They do not establish a population-wide slowdown
for numeric programs. Different p50s need not reproduce the median pair ratio.
To repeat, run [the workflow driver](../../tests/Performance/Corpus/deploy.py)
with `--baseline OLD --candidate NEW --cpu 3 --samples 9` and
`--workload numeric-record-stream` or `--workload set-dedup` plus an
`--output` JSON path. [Numeric record samples](../../artifacts/benchmarks/whole-product-20261207/revision-b-deploy-numeric-record-stream.json);
[Set samples](../../artifacts/benchmarks/whole-product-20261207/revision-b-deploy-set-dedup.json).
