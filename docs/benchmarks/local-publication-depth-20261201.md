# Local publication overlap after scoped flush ownership

## Residual artifact-batch investigation on c308 (2026-12-01)

The newer whole CLI is
`c3080c857b922e7e97aad6269a69118a6937ef57d3ad6e41bda55f717027ced4`.
The unchanged default artifact-batch generator (seed 17) has 103 files,
including the sorted 4/6/11/24 MiB assets. A fresh actual source transfer
records exactly 103 `fsync`, 822 `pwrite64`, and 929 `pread64` calls. Under
strace their thread-summed times are 58.85, 42.40 and 15.36 ms respectively;
these are not exclusive wall shares. The recording-disabled Callgrind
journey performs 19.812M instructions: `CopyBuffered` is 0.674M inclusive,
while BCL relative-segment normalization alone is 1.394M self. The trace
and profile identify real operation work, not an expensive allocation or
proof path that could explain the entire bulk-copy interval.

Three fresh discriminants did **not** justify another production change:

1. **One pending large-file flush, overlapped with the next producer copy.**
   A distinct Native AOT component pair calls the actual
   `TransferFiles.CopyNodeAsync`. The candidate retains the same 64 KiB
   producer buffer, eight-file small queue and four workers. Unlike the
   earlier blanket 64 MiB/eight-pending experiment, it permits only one
   submitted large sync and drains that prefix before submitting the next
   large stage. Seventeen balanced before/after pairs retain every content,
   file/directory mode, nanosecond mtime, empty directory, receiver sentinel
   and owned-stage cleanup check. Artifact-batch body wall improves 6.19%
   on first deployment and 4.63% on redeployment, but source-tree changes
   are **+11.81%/+10.89%**, and release redeployment is +6.03%. Its CPU
   changes are mixed/increased. This is a rejected component policy,
   not an integrated CLI speedup.
2. **Larger payload reads/writes through the existing public option.**
   Thirteen randomized four-arm pairs use the same exact CLI at 64 KiB,
   identical 64 KiB A/A, 256 KiB and 1 MiB. Artifact-batch first/redeploy
   wall changes are +0.13%/+7.97% for 256 KiB and +7.24%/+11.09% for
   1 MiB; A/A is +7.31%/−3.14%. The 256 KiB child CPU changes
   −1.77%/−3.35% without an end-to-end benefit. Keep the 64 KiB default;
   more buffered memory and fewer syscalls do not establish lower latency.
3. **Kernel completion ownership rather than four user workers.**
   `io_uring_setup(4)` genuinely succeeds on this host. A Linux x64
   owner-level probe dirties 377 files before timing, then compares exactly
   one `fsync` per file using four Python workers against an io_uring queue
   with at most four outstanding `IORING_OP_FSYNC` requests (flags zero).
   Seventeen pairs include setup/teardown, verify payloads and nanosecond
   mtimes, and discriminate the negative `EBADF` CQE. Median wall changes
   144.08→162.13 ms (**+15.98% paired**); caller-process CPU is +7.29%.
   This is not a native liburing/product implementation or a producer-copy
   overlap test. It gives no evidence to add ring mapping, completion and
   descriptor-lifetime machinery to this product path now.

The queue and persistence contract remain unchanged. No file sync, file
sharing, source observation, atomic publication or diagnostic is removed.
This continues the production lesson in the
[ext4 documentation](https://www.kernel.org/doc/html/latest/admin-guide/ext4.html):
file-count and bytes distributions affect outcomes. The ring mechanism
follows the [original io_uring design](https://kernel.dk/io_uring.pdf) and
the [upstream fsync contract](https://man7.org/linux/man-pages/man3/io_uring_prep_fsync.3.html),
but platform availability alone is not performance evidence. The buffered
path already disables FileStream's own buffering using size one, as described
by [the .NET API](https://learn.microsoft.com/en-us/dotnet/api/system.io.filestreamoptions.buffersize?view=net-10.0).

Raw samples, exact component images and source graph, syscall/profile data,
and fully typed reproducers are in
`artifacts/benchmarks/publication-hot-20261201/`. The first buffer controller
run failed during a synthetic zero-allocation summary; no numeric claim uses
those discarded observations. The successful thirteen-pair cohort has real
wall/CPU samples and independent effects checks. Unlike this section's
three controls, the earlier depth-eight change below was accepted.

## Result and boundary

The remaining local source-tree bottleneck is **waiting for durable staged files**,
not byte copying or compiler work. The previous scoped-worker fix established
four immediately usable flush workers. With that executor held fixed, permitting
eight pending small files instead of four gives the producer more overlap with
those same workers. It does not increase concurrent flush workers or remove a
flush. Only this bounded-depth change is integrated from the experiments below.

An isolated Native AOT host calling the actual `TransferFiles.CopyNodeAsync`
improves the standard 377-file source-tree copy body by median paired **15.05% on
first deploy and 14.31% on redeploy**, winning ten of eleven pairs in each phase.
Mixed-release and bulk-artifact results are effectively neutral. These are
component measurements, **not an integrated CLI or universal I/O speedup claim**.
The integrated Native AOT CLI comparison below confirms source-tree and short
copy-tree improvements, with mixed/near-neutral release and bulk cells.

Production changes are limited to
[`TransferFiles.Publication.cs`](../../src/Msync.Runtime/Transfers/TransferFiles.Publication.cs):

- `MaximumPendingFiles`: 4 → 8.
- An explicit `MaximumWorkers = 4` separates execution concurrency from the
  staging budget; worker creation and its capacity metric use this limit.
- Linux regular-file eligibility remains at most 64 KiB. The maximum outstanding
  staged payload for unchanged eligible sources is therefore 512 KiB rather than 256 KiB; the producer's shared
  64 KiB copy buffer is unchanged. At most four additional private output file
  handles can be retained. Worker count and maximum active flushes remain four.

Ordered atomic replacement, one file fsync, exact native metadata before fsync,
directory/link barriers, cancellation, and owned-stage cleanup remain unchanged.
No content/mtime-based copy skipping, global pool settings, filesystem-wide sync,
`fdatasync` substitution, native kernel-copy backend, or metadata deferral is added.

## Fresh attribution

The exact starting CLI is
`artifacts/benchmarks/cache-continuation/candidate-final/msync`, SHA-256
`f008b9f7e47ca9e7f62836ee0a9b7437dfb429f9dbe188fdacebcd0af67b1f31`.
The standard source-tree fixture, seed 17, contains 377 files and 5,803,407 payload
bytes. A recording through the real `./release-tree -> ./target/;` journey gives:

| Actual phase | Count | Interval-union ms |
| --- | ---: | ---: |
| Run | 1 | 380.768 |
| Compile | 1 | 13.055 |
| HPIR instruction selection | 1 | 8.853 |
| Transfer effect | 1 | 346.247 |
| File sync | 377 | 277.533 |
| Ordered publication wait | 375 | 233.461 |
| Atomic file publication | 377 | 31.348 |
| Worker start | 4 | 1.723 |

The file-sync interval union covers 80.2% of the transfer interval. The overlapping
sync-span sum is 665.785 ms and must not be added to wait/publication times.
These observer-heavy timings identify ownership; they are not latency samples.

A separate `strace -f -c` observes exactly 377 fsyncs, 425 `utimensat`, 425 `chmod`,
754 `fadvise64`, 1,510 `flock`, and 377 `fstatfs` calls, plus substantial task-wait
yield/futex work. A one-file `strace -k` and native address resolution place
`fstatfs` in the BCL `SafeFileHandle.CanLockTheFile` open/initialization path,
not the flush. Bypassing established file-sharing semantics is not an appropriate
way to remove that call. Kernel PMU access is unavailable on this host
(`perf_event_paranoid=3`); operation intervals, syscall stacks and paired real
copy journeys provide the available causal evidence.

The earlier [flush-ownership investigation](io-flush-ownership-20261130.md)
connects the observed executor behavior with .NET production guidance, I/O task
research and ext4 commit batching. Its earlier depth-16 experiment used ordinary
pool execution and was limited by pool ramp-up. The present depth experiment
holds the corrected four-worker executor fixed, so it answers a different
question: how much producer work can overlap an already available executor?

## Comparable Native AOT component journeys

Linux x64/ext4, kernel `6.12.113+deb13-amd64`, logical CPU 5, SDK 10.0.403.
Frozen Runtime/Core source snapshots are identical except for each named
counterfactual. Each small Native AOT host awaits the actual
`TransferFiles.CopyNodeAsync`; its printed stopwatch excludes process startup.
CPU samples include the child process's total user+system time. Fixture setup
and verification are outside timing. Telemetry is off. There is one untimed
warmup followed by alternating process pairs using the unchanged standard
generator and revision at seed 17.

Every observation verifies exact file sets, content hashes, Unix file modes,
native nanosecond mtimes, empty directories, receiver-owned redeploy state, and
**all directory modes and nanosecond mtimes**. The baseline component image SHA
is `f4a546694d9b4a47d9b7637493387798d2820d413f236becde93a398828a26e7`;
the depth-eight image SHA is
`ddbfc445bed21b95b784acc5d96e74551d928f02ef51ce0016a2211160fb61b0`.

| Fixture / phase, 11 pairs | Baseline body p50 ms | Depth-eight body p50 ms | Median paired wall change | Median paired process CPU change |
| --- | ---: | ---: | ---: | ---: |
| Source tree / first | 212.558 | 184.406 | −15.05% | −0.24% |
| Source tree / redeploy | 217.901 | 184.096 | −14.31% | −6.26% |
| Release-v1 / first | 62.244 | 61.925 | −0.15% | +1.57% |
| Release-v1 / redeploy | 60.854 | 63.236 | +4.61% | +1.32% |
| Artifact batch / first | 129.241 | 128.324 | −3.07% | −5.21% |
| Artifact batch / redeploy | 142.601 | 143.185 | −0.31% | −3.75% |

Because release redeploy initially moved upward, a separate 23-pair release-only
cohort was run rather than ignoring that cell. Its first/redeploy paired wall
changes are −2.68%/−1.33%, CPU −4.74%/−3.95%. Across all 34 release pairs,
paired wall medians are −1.98%/+1.62%, CPU −0.86%/−1.57%. This supports
**no material release effect**, not a consistent release improvement. Source
tree remains the workload with clear evidence of a benefit. Pairwise-ratio
medians and ratios between independent p50s are different statistics.

The short `runtime-other` copy-tree row has a different fixture: 256 files of
4 KiB, grouped 32 per directory. A separate eleven-pair component cohort
reproduces that exact layout and calls the official `journeys.reset_sample`
and `journeys.verify`, so every receiver file is deliberately corrupted before
the measured replacement, as in the actual CLI bench. Two successive resets
give baseline/candidate body p50s 116.255/103.741 ms and 117.333/105.354 ms;
paired changes are **−9.60% and −9.59%**, with seven and ten wins out of eleven.
Process CPU changes are +1.77% and −5.07%. File/directory metadata and payload
oracles pass. This connects the overlap improvement to that bench's actual
distribution; it still excludes compiler/startup and is not a full CLI result.

## Alternatives examined, not integrated

All variants below preserve the existing fsync and atomic publication operations
and pass the same metadata/content oracles. Their complete frozen sources and
raw samples remain in the receipts, not in product code.

| Private variant | Evidence | Decision |
| --- | --- | --- |
| Dispatch four fsync tasks only once all four stages are ready | Seven pairs: source wall +7.95% first/+43.42% redeploy; release and artifact mixed | Reject: loses useful producer/flush overlap |
| Apply modes/nsmtimes through the open descriptor and omit sequential hints for queued small files | Eleven source/release pairs: source CPU −3.75/−3.01%, wall −0.57/+2.37%; release CPU +0.47/+0.92%, wall +4.71/−0.20% | Reject: insufficient benefit for extra native metadata plumbing |
| Increase eligible file size from 64 KiB to 64 MiB with the same four slots | Seven pairs: release first wall −13.31%, but source/release redeploy +3.38/+4.24%; artifact CPU +3.95/+4.61% | Reject: inconsistent benefit and much larger staged-payload exposure |
| Explicit blocking Task wait handle instead of the default completion wait | Eleven source/release pairs: CPU changes −8.74/−4.03/−1.76/−11.06%; wall −4.10/+2.69/−5.51/−7.33% | Reject: mixed source wall and additional per-task wait-handle lifetime machinery |

## Integrated Native AOT CLI

The root's `candidate-crosscuts/msync` image, SHA-256
`4a7c38e0418e27cf096afe8948038def6045628ac6f660a33cbd287a3c55fc9b`,
contains the queue change plus the other integrated compiler/runtime changes.
The reference remains the exact f008 image above. No flat Path-cohort queue
optimization is present in either image. Telemetry is off for all timings,
logical CPU 5 is inherited by the fixture and CLI, and setup/verification are
outside each measured invocation.

The actual 256 × 4 KiB CLI copy-tree source/object journeys use one warmup and
eleven alternating pairs, deliberately corrupting every destination before
each sample. Source p50 is 135.889 → 126.148 ms and object p50 128.338 →
122.171 ms. Median paired changes are **−7.17% source / −6.83% object**;
the object ratio between independent p50s is −4.81%, a different statistic.
All exact byte, native file mode and nanosecond mtime checks pass.

The standard `--group io --io-transport local --seed 17 --samples 7 --warmups 1`
cohort covers all three profiles and both deployment phases:

| Actual CLI fixture / phase | Reference p50 ms | Crosscuts p50 ms | Median paired change |
| --- | ---: | ---: | ---: |
| Source tree / first | 216.771 | 204.271 | −8.44% |
| Source tree / redeploy | 236.923 | 200.313 | −24.38% |
| Release-v1 / first | 72.812 | 75.384 | +3.53% |
| Release-v1 / redeploy | 74.042 | 74.682 | −1.99% |
| Artifact batch / first | 161.040 | 143.309 | −2.49% |
| Artifact batch / redeploy | 161.468 | 156.084 | −4.29% |

This is the integrated product effect, not isolated attribution to the five-line
queue change. The matched component evidence explains why more overlap is
useful on source/short-tree distributions; release first-deploy remains a mixed
cell and is reported as measured rather than hidden in an aggregate.

The same native image passes the real publication obstruction/recovery:
E0300 at `copy.msync:1:1`, concrete directory cause, prefix five only, owned
stage cleanup, unchanged receiver sentinel, retry 32, completed exporter and
capacity-eight/four-worker metrics. A separate **acceptance-only**, one-round
SSH source-tree download checks first and redeploy: all 377/378 files pass
content/mode/nanosecond-mtime/sentinel oracles and each finite transfer uses
exactly one client, authentication and session. Its elapsed times are not a
paired speed claim.

Native receipts are retained separately in
[`local-publication-native/`](../../artifacts/benchmarks/latency-continuation/local-publication-native/),
including image identities, all timing samples, native failure SQLite and
source-tree download channel counts.

## Failure, lifetime and telemetry acceptance

An actual managed CLI overlay of the depth-eight Runtime executes the existing
32-file publication obstruction/recovery journey. A receiver-owned directory at
`005.txt` causes `E0300` at `copy.msync:1:1` with the exact target and concrete
`Is a directory` cause. Exactly five earlier files publish; every later file is
absent. Owned stages are removed, an unrelated `.msync-unrelated` entry and
receiver data remain, the exporter completes, and retry after removing the
obstruction copies all 32 files. Actual diagnostic metrics show publication
capacity eight and exactly four worker starts and a four-worker successful join.
This is managed CLI failure acceptance, not the integrated native image receipt.

The focused real-copy journey
[`PublicationQueueChecks.cs`](../../tests/Msync.Transfer.Tests/PublicationQueueChecks.cs),
selected with `--publication-queue`, independently exercises 32 files with
Unicode names, 64 KiB and 65,537-byte eligibility boundaries, one-nanosecond
timestamp distinctions and distinct modes. It checks ordered failure at member
17, retry, exact file/directory metadata, receiver ownership, actual depth eight,
exactly four worker starts/join on both outcomes, and exactly 32 successful
sync/publication pairs on recovery. It passes. The existing actual wait scopes
report `queue.depth`/`queue.capacity`; worker start scopes separately report
`workers.capacity=4`. Per-file owners, concrete failures and recording-off
behavior are retained without adding a diagnostic-only hot path.

The independently measured SSH timestamp-header change and its native
failure/recovery control are documented separately in
[SSH archive timestamp inheritance](ssh-pax-timestamps-20261201.md). That note
explicitly records the **baseline-identical empty remote-stage cleanup
limitation**, rather than conflating local owned-stage acceptance with SSH abort
behavior.

## Receipts and reproduction

[`artifacts/benchmarks/latency-continuation/local-counterfactuals/`](../../artifacts/benchmarks/latency-continuation/local-counterfactuals/)
contains raw pairs with image SHA identities, the baseline SQLite recording,
interval-union summary, syscall count/stack receipts, the managed failure/retry
recording, focused journey source/log, and compressed frozen source/project
snapshots of every component variant. These frozen snapshots are evidence, not
product dependencies. `manifest.json` identifies the adopted variant.

Extract `component-sources.tar.gz` under `.temp/io-next/`, then build each small
host with the project SDK and isolated outputs:

```sh
.temp/hpir/sdk/dotnet publish .temp/io-next/probe-depth8/Probe.csproj \
  -c Release -r linux-x64 --artifacts-path "$PWD/.temp/io-next/build-depth8" \
  -o "$PWD/.temp/io-next/native-depth8" -m:2 -nr:false -p:UseSharedCompilation=false
# Build probe-base the same way, substituting base for depth8.
taskset -c 5 python3 .temp/io-next/measure.py \
  --baseline .temp/io-next/native-base/Msync.Transfer.Tests \
  --candidate .temp/io-next/native-depth8/Msync.Transfer.Tests \
  --output .temp/io-next/depth8-paired.json --pairs 11
```

The receipt's `measure.py` is copied into `.temp/io-next/` for the shown commands;
the script resolves the repository from that location. Integrated Native AOT
build/timing and download acceptance are retained in the separate native
receipt directory above; no component result is relabeled as their outcome.
