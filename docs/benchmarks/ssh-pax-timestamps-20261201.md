# SSH archive timestamp inheritance, 2026-12-01

## Result

The upload writer formerly emitted one 1,024-byte global PAX `mtime` record
per filesystem entry. Standard global PAX attributes persist until another
global record replaces them; adjacent entries with exactly equal native
`(seconds, nanoseconds)` need no replacement record. A finite state object
owned by the upload's `TarWriter` now carries that timestamp through selected
roots and recursive descendants. No timestamp rounding, member skipping,
file synchronization, receiver publication, or SSH channel changes are involved.
The state advances only after a successful metadata write.

This removes a real repeated archive operation, but **does not establish a
large whole-SSH latency improvement**. The unchanged receiver's per-leaf
publication still dominates redeploy; the end-to-end measurements below are
mixed. The optimized image also contains other integrated changes, so its
small timing differences cannot be attributed solely to timestamp reuse.

Production ownership is in
[`NativeHostIO.Protocol.cs`](../../src/Msync.Runtime/NativeModel/NativeHostIO.Protocol.cs)
and the per-writer state in
[`NativeHostIO.Remote.cs`](../../src/Msync.Runtime/NativeModel/NativeHostIO.Remote.cs).
The receiver installation script is unchanged.

## Independent archive and metadata evidence

[Receipts and compressed raw archives](../../artifacts/benchmarks/latency-continuation/ssh-pax/)
were captured from real loopback OpenSSH uploads of the standard
`sync_journey.py` fixtures, seed 17. `capture.py` substitutes a diagnostic-only
SSH wrapper that retains stdin and then passes it unmodified to `/usr/bin/ssh`.
It deliberately buffers stdin: these captures are correctness/wire evidence,
**not latency samples**. The candidate capture uses a managed CLI with the
changed Runtime/Core assembly overlay; the baseline is the exact Native AOT
`f008b9f7e47ca9e7f62836ee0a9b7437dfb429f9dbe188fdacebcd0af67b1f31`.

| Fixture / phase | Entry global headers, before → after | Archive bytes, before → after | Duplicate adjacent globals after |
| --- | ---: | ---: | ---: |
| Source tree / first | 425 → 86 | 6,501,376 → 6,154,240 | 0 |
| Source tree / redeploy | 426 → 117 | 6,503,424 → 6,187,008 | 0 |
| Release-v1 / first | 117 → 31 | 5,185,024 → 5,096,960 | 0 |
| Release-v1 / redeploy | 118 → 34 | 5,187,072 → 5,101,056 | 0 |

The raw block decoder counts `g` headers independently of telemetry. Every
upload verifies filename sets, content hashes, Unix file modes, native file
mtimes, empty directories, and a receiver-owned sentinel on redeploy.
Diagnostics additionally show exactly 86 `transport.archive.mtime` phases
and 339 `archive.mtime.global_reused` decisions for source first-deploy;
there are still all 425 entry scopes.

The focused real GNU-tar journey in
[`ArchiveTimestampChecks.cs`](../../tests/Msync.Transfer.Tests/ArchiveTimestampChecks.cs)
constructs ten nodes with repeated timestamps, a one-nanosecond transition and
reset, a long Unicode name, executable and non-executable modes, an empty file,
and a dangling link with newline/percent characters. Five global headers match
an independent pre-walk transition count. GNU `tar -xpf -` restores exact
native timestamps, modes, link targets and payloads. A second writer emits its
own first timestamp. A canceled token on a reused timestamp is checked before
opening an unreadable member; the entry's existing owning scope records the
cancellation. This preserves the pre-open cancellation observation previously
provided by `TarWriter.WriteEntryAsync`.

Reproduce the focused check with the project SDK and `--archive-timestamps`;
its managed build uses a separate `--artifacts-path` so it does not race the
integrated CLI publish. `transport.archive.mtime` records the actual metadata
write, timestamp and header bytes; per-entry metrics record reuse/update
choices. Existing entry scopes retain source and archive-member context and
concrete failures. The recording-disabled path has only a native timestamp
comparison and finite state access after the cancellation check.

## Native end-to-end paired measurement

The baseline above was compared with integrated Native AOT SHA-256
`6ba068bec4ecc0b0ba24d2496d0c3dba2c26dd1eaa3fe5152ae7c23640a060bd`,
`artifacts/benchmarks/latency-continuation/candidate-final/msync`.
The image precedes only the explicit cancellation-check restoration; it
contains the timestamp inheritance mechanism. Both CLI and loopback fixture
inherit CPU 10 affinity. Parent local disk cohorts were paused. There is one
untimed warmup and seven alternating-order pairs per profile; telemetry is
off, fixture generation and all correctness verification are outside timing.

```sh
taskset -c 10 python3 tests/Performance/sync_journey.py \
  --binary artifacts/benchmarks/latency-continuation/candidate-final/msync \
  --baseline artifacts/benchmarks/cache-continuation/candidate-final/msync \
  --transport ssh-loopback --profile source-tree --profile release-v1 \
  --seed 17 --warmups 1 --samples 7 --work .temp/ssh-install-perf/native-paired
```

| Fixture / phase | Baseline p50 ms | Integrated p50 ms | Median of paired changes |
| --- | ---: | ---: | ---: |
| Source tree / first | 257.277 | 254.739 | −1.42% |
| Source tree / redeploy | 1,114.055 | 1,102.247 | −4.04% |
| Release-v1 / first | 217.103 | 217.665 | −3.34% |
| Release-v1 / redeploy | 458.413 | 437.881 | +1.25% |

Medians of paired percentage changes and percentage changes between medians
are different statistics, hence the apparently reversed release rows.
All 56 measured invocations pass the independent file/content/mode/mtime/
sentinel oracles and use exactly one client, one authentication and one
session. Full samples and binary receipts are in `native-paired.json`.

## Native failure and recovery control

The followup Native AOT image (`candidate-followup/msync`, SHA-256
`93b6aca0a705ee7dacdc1d0b60eb8326e04b5bbb90a58df90d19d1cf8a648ac4`)
contains the cancellation restoration. `failure_recovery.py` compares it with
the exact f008 baseline through a real authenticated SSH session: a 4.25 MiB
first file forces actual stream consumption, then a second same-timestamp
file has mode 000, followed by a third file. The target starts with an
unrelated receiver-owned `.msync-unrelated` sentinel.

Both images report `E0300` at `deploy.msync:1:32` with the exact denied source
path and concrete `Permission denied` cause. The followup's failing owning
archive-entry span has `archive.mtime.global_reused=1`, status `error`; the
session exporter completes without error and the `run` outcome is `error`.
Both use one client/authentication/session. Recovery after `chmod 0640`
succeeds with exact payloads, native nanosecond mtimes and modes; the sentinel
is unchanged.

This control also establishes an existing cleanup limitation rather than
silently claiming a stronger guarantee: **both baseline and followup publish
the completed first-file prefix and retain an empty private stage after the
producer error/SSH abort**. The private stage remains on successful retry
because retries correctly do not remove unrelated scratch directories.
`TarWriter` disposal can finish the partial archive before the local SSH
abort, allowing the receiver to enter publication. No new producer commit
protocol or remote cleanup behavior was introduced in this performance
change. Native failure/recovery JSON receipts, stderr and SQLite traces are
retained alongside the archive receipts. Fixing that pre-existing lifecycle
requires its own explicit protocol/abort contract, not an assumption that
all source failures occur before remote publication.

## Boundaries and rejected follow-ups

- Batching GNU `mv` leaves into `mv -t` is not equivalent to the existing
  sequential `mv -fT`: multi-source GNU `mv` continues after an individual
  failure. It would change the published prefix and failure behavior.
  Renaming missing subdirectories can also change receiver SGID/default-ACL
  inheritance. Neither is shipped.
- A private BCL-only probe used the real 377-file fixture and nonseekable
  TarWriter output to compare the current 64 KiB input FileStream buffer with
  `bufferSize=1`. Nine alternating warm pairs reduced component median time
  13.2614 → 12.2919 ms (paired −6.99%) and thread allocation
  734,864 → 619,952 bytes. The entire component difference is approximately
  one millisecond, no native end-to-end gain has been shown, and **production
  buffering is unchanged**. This probe is not part of the shipped result.
- Installation atomicity and source/receiver failure handling remain the
  priority constraint; wire-header reduction does not justify changing them.

The mechanism follows standard global PAX inheritance documented by
[.NET's tar introduction](https://devblogs.microsoft.com/dotnet/announcing-dotnet-7-preview-6/),
[the global-entry API](https://learn.microsoft.com/en-us/dotnet/api/system.formats.tar.paxglobalextendedattributestarentry?view=net-10.0)
and [GNU tar](https://www.gnu.org/software/tar/manual/tar.html).
The broader bottleneck remains the one observed in
[the existing I/O attribution](0.9.2-io-attribution.md): remote publication is
metadata/process work rather than a transport-throughput problem.
