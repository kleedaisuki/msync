# Scoped Linux file-flush execution ownership

2026-11-30 · Investigation starting at `5494aa8b392f4ad908e4aff559f2cd56b787b776`.
This note records the causal I/O investigation for the full-suite optimization,
not a replacement for the integrated CLI before/after receipt.

## Workload and attribution

The existing `tests/Performance/sync_journey.py` generators cover a source tree
(377 files at seed 17), mixed release (100), and artifact batch (103). A transfer
stages each file privately, applies metadata, issues one file `fsync`, and
publishes with an ordered atomic rename. Small regular Linux files already have
a four-stage queue; directory/link effects drain that queue. These contracts,
the 64KiB eligibility boundary, and the per-file flush count remain unchanged.

An initial diagnostics recording on the available v0.9.5 Native AOT image gave
1,241ms inclusive transfer time. Interval unions, rather than overlapping span
sums, gave 1,229ms `file.copy`, 936ms `file.sync`, 884ms publication wait, and
163ms publication. The 1,708ms sum of sync spans is **not** exclusive transfer
cost. Observer-heavy recordings locate work; they are not latency samples.
A separate near-HEAD syscall probe observed exactly 377 successful file syncs.
Linux perf events are unavailable on this host (`perf_event_paranoid=3`), so
SQLite operation intervals and `strace -f -ttt -T -e fsync` supply the causal
observations.

A larger stage queue was not a reliable fix. In a separate depth 16 trace, the
first 24 syncs ran on one worker, and maximum observed sync overlap was 2. The
ordinary depth 4 trace eventually reached 4 concurrent syncs, but its first 30
syncs ran on one worker. This is executor ramp-up, not evidence that four
pending files are an insufficient resource budget. The scoped-worker prototype
reached four distinct flush workers immediately after the two direct large-file
syncs. All three syscall recordings contain377 successful file syncs.

This mechanism agrees with the [.NET managed-pool guidance](https://learn.microsoft.com/en-us/dotnet/standard/threading/the-managed-thread-pool)
about long blocking operations and the documented [pool starvation/injection
behavior](https://microsoft.github.io/vs-threading/docs/threadpool_starvation.html).
[Research on transforming I/O-bound threads into tasks](https://fsl.cs.illinois.edu/publications/okur-erdogan-dig-2014-ecoop.pdf)
also identifies starvation as a semantic/performance concern, rather than
assuming a task automatically has an execution thread. Concurrent syncs can
share storage work under [ext4's commit batching](https://www.kernel.org/doc/html/latest/admin-guide/ext4.html);
this is a mechanism to measure, not permission to remove persistence calls.

## Change

`TransferFiles.Publication.cs` gives the existing per-transfer publication queue
a scoped `BlockingCollection<Task>` consumer owner. It lazily starts at most four
background threads, runs each flush task synchronously on one of those workers,
and reuses them until that directory transfer/archive installation completes.
It changes no process-wide thread-pool settings and introduces no custom task
scheduler. Thread execution does not inherit the producer's execution context;
the task and existing explicit per-file attachment retain causal observations.

Only flush execution overlaps. The producer still owns source reading/staging;
the publication queue still observes flush results and publishes in order.
Disposal abandons/waits all remaining private stages before completing the
consumer queue and joining every owned worker. A worker-start failure records
the actual cause under the originating file operation, then carries its
exception chain through the existing I/O failure/transfer diagnostic path.

New diagnostics scopes record actual `file.sync.worker.start` and
`file.sync.workers.stop` work, worker index/count/capacity, and publication queue
capacity. Existing per-file bytes, source/destination paths, sync timing,
publication timing, errors, and source ancestors remain intact. Recording-off
execution allocates no telemetry scopes or metric dictionaries.

## Discriminating probe

SDK 10.0.403 Native AOT, Linux x64/ext4 KVM, logical CPU 5. Two small Native AOT
hosts call the actual `TransferFiles.CopyNodeAsync`; compiler work and process
startup are excluded. The baseline Runtime/Core were frozen from the commit
above. One warmup and five alternating process pairs per workload/phase ran the
unchanged generator at seed 17. Setup and verification are outside timing.
Every observation checked exact filenames, payload hashes, Unix modes, file
nanosecond mtimes, empty directory, and receiver-owned state on redeploy.

The prototype starts four reusable workers at first submission; the integrated
version additionally creates them lazily across the first four submissions.
The integrated CLI must therefore remain the delivery comparison.

| Actual copy body | Baseline p50 ms | Scoped4 prototype p50 ms | Median paired change |
| --- | ---: | ---: | ---: |
| Source tree, first | 467.0 | 292.4 | −31.5% |
| Source tree, redeploy | 606.5 | 301.0 | −43.6% |
| Mixed release, first | 233.9 | 134.9 | −49.3% |
| Mixed release, redeploy | 204.4 | 147.6 | −42.1% |

These are mechanism-selection observations under ongoing host development, not
whole-CLI or bulk-transfer claims. The existing independent failure-prefix and
retry journey and the integrated full-suite paired run own acceptance.

## Rejected alternatives

- **Depth4→16:** seven alternating pairs gave source-tree paired reductions of
  15–18%, but mixed release was inconclusive and artifact cells were 5–10%
  slower. Depth8→16 was likewise inconsistent. The production limit stays 4;
  more descriptors/stages do not fix pool execution ownership.
- **Kernel copy:** a cheap 24 MiB Linux `os.copy_file_range` vs 64 KiB read/write
  probe, nine alternating pairs with explicit fsync and SHA256 checks, did not
  support a new native copy path (paired total time +23.7% in that window).
  No kernel-copy fast path was added. The [Linux copy_file_range contract](https://man7.org/linux/man-pages/man2/copy_file_range.2.html)
  would also require explicit short-copy/EOF handling, cancellable chunking,
  fallback policy and accurate stream-position ownership; complexity without
  measured benefit is not justified.

## Receipts

`artifacts/benchmarks/head-optimization/io-probes/` contains raw paired samples,
image SHA256 identities, kernel-copy observations, full fsync traces, a decoded
concurrency/count summary, and source snapshots of the probe and prototype.
The snapshots preserve their original `.temp/io-perf` execution context; they
are evidence, not product dependencies. Integrated whole-CLI evidence is owned
by the full-suite optimization report and its frozen payloads.
