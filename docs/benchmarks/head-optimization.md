# End-to-end performance against 0.9.6 HEAD

The control is commit `5494aa8b`, published from a clean Git archive with
the repository-pinned .NET SDK 10.0.403 for Linux x64 Native AOT. The candidate
uses the same toolchain and fixture inputs. The six default serial groups are
CLI, local I/O, applications, interactive, editor, and colored PTY sessions.
Application source, relocatable, and bound routes are reported separately.
Real OpenSSH loopback upload and download are separate transport controls.
See [independent acceptance](head-optimization-validation.md) for the fixture
oracles and the pre-existing optional corpus failure.

## Integrated Native AOT result

Linux 6.12.113, glibc 2.41, x86-64 KVM, ext4, logical CPU 7. Both frozen
images are msync 0.9.6. Baseline SHA-256 `9a6503ae651c…`, candidate
`31ce956601fa…` (full digests in the receipts). Standard scale, seed 17,
seven alternating observations after one warmup where the harness has paired
observations; editor trials vary order by seed. The two colored PTY runs per
image use 256 submissions and compare the same 64-submission age windows,
not requests pooled between separate processes. Timed runs disable telemetry.
The host was shared and short-cell timing is noisy; larger anomalous cells
were checked separately with more observations rather than discarded.

All **80** default cells passed independent output or protocol checks.
Fifty cells had a lower measured latency, but the wins were concentrated
and there is no general all-cells speedup. Percent change is the median
of per-pair relative changes where paired, not the ratio of these p50 values.

| Default group | Representative checked journey | Baseline p50 | Candidate p50 | Change |
| --- | --- | ---: | ---: | ---: |
| CLI | 256-file tree, source | 340.065 ms | 182.022 ms | −45.9% |
| CLI | 256-file tree, portable object | 327.786 ms | 178.859 ms | −41.5% |
| I/O | Local mixed-release redeploy | 206.236 ms | 113.819 ms | −45.1% |
| Applications | High-rejection bounded sensor, portable object | 85.237 ms | 71.975 ms | −16.8% |
| Applications | Reference Unicode manifest, source | 425.680 ms | 414.221 ms | −11.1% |
| Interactive | Warm LSP semantic tokens | 0.743 ms | 0.672 ms | −10.9% |
| Editor | flat400 whole edit burst | 104.637 ms | 36.326 ms | −64.5% |
| Editor | flat400 completion after burst | 79.211 ms | 15.343 ms | −80.6% |
| Session | Growing exports, submissions 193–256 | 17.572 ms | 13.529 ms | −23.0% (p50 ratio) |

All six local I/O cells improved (16.7–45.1%). Applications were mixed:
19 out of 36 improved, and the unweighted median of the 36 cell changes
was only −0.7%. Interactive improved in five out of seven cells; its
latency-sensitive full-text edit was roughly flat on repeat (+2.2% paired).
Fixed-session and early-session latency did not consistently improve.

Controls and repeats, kept separate from the primary matrix:

- Startup was effectively unchanged (+0.5% paired in the matrix; +0.7% at
  21 pairs). `check-batch` moved from a noisily positive +37.6% in the main
  window to −2.7% on the 21-pair repeat; that does not establish a speedup.
- A 21-pair fresh-editor repeat put cold standard-library completion at
  +1.3%, against +46.4% in the seven-pair matrix, while first tokens and
  repeated tokens remained faster (−39.2%, −14.6%).
- A same-artifact replay of suspect application cells, 22 balanced pairs on
  CPU 9 with separate child CPU, changed the sparse numeric row from
  +31.0% in the main bound cell to −14.1% wall and −14.7% child CPU. The
  reference signal row still cost +3.8% wall and +6.1% CPU on repeat; the
  signal contrast was flat. These rows are not presented as optimized paths.
- A focused native LSP response check (9 fresh-session pairs, 20 identical
  checked requests per session) measured flat400 completion 9.342 → 6.941 ms
  (−21.45% paired, 9/9 pairs faster). It excludes initial analysis and does
  not substitute for the full edit burst.
- Three additional alternating whole-session pairs on CPU 9 independently
  reproduced the benefit for growing exports: age 129–192 was faster in
  all three pairs (median −13.0%), and age 193–256 was faster in all three
  (median −6.5%). Early windows remained mixed, with paired +9.9% growing
  and +10.3% fixed (two of three pairs slower in each).

Raw suites, relocatable receipt indexes, and the full wall-time table are
in `artifacts/benchmarks/head-optimization/` (`serial/`, `cells.json`,
`cells.md`). The separately labeled control receipts are
`cli-controls-repeat.json`, `editor-cold-repeat.json`,
`interactive-controls-repeat.json` and `app-controls-repeat.json`.

## Optional workload and transport controls

- The standard real OpenSSH loopback run passed 12 cells, seven alternating
  pairs each. All six downloads improved (−2.4% to −18.3%), including
  source-tree first deployment 963.939 → 786.052 ms. Uploads were mixed
  (−10.6% to +11.6%); the change does not add concurrency to the remote
  publisher. Raw receipts: `ssh/`.
- The eight working optional application controls passed 24 additional
  standard-size route cells, three pairs each. Sixteen were faster, with
  mixed magnitudes. The ninth, `local-range-copy`, still fails on both
  products at the same HPIR `E0400` for `ranges.transform`; see
  [independent acceptance](head-optimization-validation.md). Raw paired
  receipts: `optional-corpus/`.
- The opt-in closed-loop throughput diagnostic ran the three standard
  independent-process workloads on the bound route at 1/4/12/24 workers
  inside an enforced 12 CPU / 24 GiB scope. All 1,152 timed requests passed.
  At two batches of 24 requests per image/cell, the rates were mixed; this
  is not evidence of a general throughput gain. Raw JSON and per-request
  SQLite: `throughput/`. A reverse-image-order repeat (three batches of 48,
  two workloads and 12/24 workers) passed another 1,152 requests. The two
  biggest initial drops did not reproduce at their original magnitude:
  numeric at 12 workers moved from −18.5% to −2.8% in requests/s, and
  manifest at 24 workers moved from −13.1% to +2.0%. The repeat is retained
  separately as `throughput-repeat/`; do not combine it with serial latency.

## Attribution and resulting changes

- **Process startup.** Callgrind attributes 27.4M out of 36.8M instructions
  (74.5%) in the exact baseline's `--version` probe to Native AOT
  `StartupCodeHelpers.RehydrateData`, before managed entry. It also accounts
  for 26.4% of instructions in the exact baseline's bound bounded-sensor
  program. This is native-image data reconstruction, not guest compilation
  or Linux dynamic loader time. The
  [pinned SDK's target](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/nativeaot/BuildIntegration/Microsoft.NETCore.Native.targets)
  has a layout-only switch; the
  [upstream trade-off](https://github.com/dotnet/runtime/issues/112927)
  is native image size and loader work against startup copying and private
  pages. This repeats the core result of the
  [0.9.5 startup investigation](hpir-machine-blocks.md), with an additional
  per-executable filesystem-cache control. Two builds of the same Git archive, overriding
  `IlcDehydrate=false` in only one, rejected the change on this host:
  warm `--version` wall P50 19.83 → 22.22 ms (paired **+13.9%**,
  31 pairs), child CPU +11.6%. With an advisory per-file cache discard
  before each process, paired wall was +32.3% (11 pairs); this is not a
  globally cold machine test. Simulated instruction count nevertheless
  fell from 36.82M to 14.27M. ELF relative relocations rose from 6,277 to
  414,945, and the executable grew from 23,670,368 to 36,849,176 bytes
  (+55.7%, +17.1% after gzip). Keep the SDK default: removing the dominant
  managed-startup step moved and increased the work in this deployment.
  The raw receipt is `artifacts/benchmarks/head-optimization/startup-layout.json`.
- **Artifact loading.** The bound/portable HPIR reader formerly issued five
  stream operations for each packed 21-byte instruction. Callgrind on the
  baseline set-dedup object shows 6.5M more whole-process instructions for
  `check FILE.mso` than for `--version`. Decode bounded tables in chunks
  of at most 4 KiB, retaining explicit little-endian wire reads, the streaming
  fallback for unbounded streams, and the same structural validation. HPIR
  wire format 8 and HIR format 4 do not change. The existing decode span
  reports successful instruction blocks, records, and bytes; the artifact
  read span owns the input identity and the original failure cause.
  The integrated image decoded the same 2,986 instructions in 48 blocks.
  Simulated whole-process instructions fell 43.31M → 40.51M and exclusive
  buffered-read instructions fell 1.44M → 0.59M on the same portable file.
- **Linux small-file publication.** Diagnostics and `strace` showed that
  queue depth was not effective worker concurrency: the baseline general
  thread pool initially dispatched a series of blocking flushes onto one
  thread. The transfer now lazily owns up to four sync workers, preserving
  its four-file staging bound, one fsync per file, ordered atomic
  publication, and cancellation cleanup ownership. The isolated production
  copy probe showed paired gains of 31.5–43.6% on source-tree deployment
  and 42.1–49.3% on release-tree deployment; report the integrated CLI
  separately. A depth-only change and a Linux kernel-copy experiment did
  not produce convincing broad wins. See
  [I/O mechanism and raw syscall evidence](io-flush-ownership-20261130.md).
- **Ready guest services.** Profile data showed 28,000 number parses in
  policy dispatch, 15,034 in the bounded sensor, and 195,000 native Path
  spelling projections in the Unicode manifest. On x64, generated code
  handles exact short integers (including signed zero) and ready Path
  spelling projection without crossing into the executor. Other Number
  inputs resume at the same original service before any guest write.
  Existing per-site imports retain `machine_inline_calls`; inline number
  parse hits are folded into the same short/general/invalid census.
  Runtime-only, same-image instruction attribution measured 103.96M →
  95.65M simulated instructions on bounded sensor (−8.0%) and 1,342.44M →
  1,196.31M on Unicode manifest (−10.9%), with identical oracle output.
  Corresponding machine entries dropped 25,037 → 12,528 and 1,021,654 →
  832,291. See `runtime-callgrind.json` and `runtime-service-census.json`
  in the evidence directory.
- **Compiler.** Dense per-value SCCP field lattices reduce allocations
  without changing the fixed point. The exact-HEAD Unicode compile
  comparison reduced simulated instructions 155.27M → 153.13M and emitted
  the same .mso bytes. Source-template return discovery caches immutable
  syntax, not context or alias facts. In the integrated Native AOT set-dedup
  check, 19 template bodies were scanned once (519 visited nodes), 689
  requests hit the cache, and analyze allocation fell 9.9%, with identical
  `.mso` bytes. See [compiler evidence](head-compiler-optimization.md).
- **Editor and PTY.** The opening revision now retains eligible semantic
  state for the first append as well as later appends. This avoids
  reanalyzing unchanged top-level bindings and preserves the existing
  invalidation and checked-document diagnostic rules. The isolated
  managed flat400 edit burst was 29.0% faster in seven paired trials; the
  open and cold library requests are separate controls. LSP also reuses
  its transport-owned UTF-8 output buffer and shares a single completion
  edit range, with request-causal serialization/write observations.
  For PTY steady state, warmed Callgrind placed 27% of instructions in
  describing prompt bindings. Prompt projection now skips indexes only
  editor documents need, builds initializer indexes on demand, and
  avoids a field-name join where there is only one field source. It does
  not defer prompt description to the next keystroke.
- **Measurement boundary.** Use telemetry-disabled samples for wall-time
  comparisons. Collect detailed compiler and execution telemetry independently
  of these samples. Inclusive intervals are not exclusive costs and cannot
  be summed to infer wall time. On this host `perf_event_open` is unavailable
  (`perf_event_paranoid=3`); use Callgrind for simulated instruction counts and
  `strace` for syscall behavior instead.

## Reproduction

```sh
root=$PWD
mkdir -p .temp/perf-clean-reference
git archive 5494aa8b | tar -x -C .temp/perf-clean-reference
(
  cd .temp/perf-clean-reference
  dotnet publish src/Msync.Cli -c Release -r linux-x64 --self-contained true \
    -p:RestoreLockedMode=true -o "$root/artifacts/benchmarks/head-optimization/baseline"
)
dotnet publish src/Msync.Cli -c Release -r linux-x64 --self-contained true \
  -p:RestoreLockedMode=true -o artifacts/benchmarks/head-optimization/candidate
python3 tests/Performance/run.py \
  --baseline artifacts/benchmarks/head-optimization/baseline/msync \
  --binary artifacts/benchmarks/head-optimization/candidate/msync \
  --samples 7 --route all --cpu 7 --work .temp/perf-full-paired
python3 tests/Performance/run.py \
  --baseline artifacts/benchmarks/head-optimization/baseline/msync \
  --binary artifacts/benchmarks/head-optimization/candidate/msync \
  --group io --io-transport ssh-loopback --io-transport ssh-download \
  --samples 7 --cpu 7 --work .temp/perf-full-ssh
python3 tests/Performance/summarize.py .temp/perf-full-paired \
  --json artifacts/benchmarks/head-optimization/cells.json \
  --markdown artifacts/benchmarks/head-optimization/cells.md
```
