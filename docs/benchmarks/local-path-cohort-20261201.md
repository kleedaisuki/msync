# Local finite Path cohort reuse, 2026-12-01

## Conclusion and boundary

The baseline all-local nonreplacement `Range<Path>` route awaited a full
`CopyLocalPathAsync` for every member. A regular-file batch therefore repeats
producer scheduling, buffer rental and serial file synchronization, even
though directory traversal already has a bounded four-worker publication
queue. A private prototype reuses that existing machinery across contiguous
independent small regular members.

**Final corrected Native AOT component result:** the actual 135-file batch
from the default `local-range-copy` fixture falls from 203.87 to 102.78 ms on
first deployment and from 211.29 to 103.35 ms on redeployment. Median paired
changes are −49.49% and −51.07%. This is a direct call of the actual runtime
entry point; the integrated whole-CLI result below independently confirms the
large reduction on all standard routes. The prior R7
whole-CLI `local-range-copy` journey failed; there is no working R7 CLI
baseline to turn into a before/after latency claim. The component evidence
starts from the actual runtime entry point instead. The prototype
and all component builds stayed under `.temp/local-cohort`; the parent
subsequently integrated the exact corrected source hashes
`838f238b011b6c6f450f774832de6998e84cccff312e6680aebe2fba07be87f4`
(PathBatch) and `e3dd2692b1e1984a2667e8cbae23bba2c19b792b790e6f93546e768940893835`
(TransferFiles) for whole-CLI acceptance.

[Retained artifacts](../../artifacts/benchmarks/latency-continuation/local-path-cohort/)
include both native component executables, full paired receipts, exact two-file
patches, telemetry, independent checks and a source snapshot. Final candidate
SHA-256 is `33153881684a7d9e164ab3655791eb87c8d1b6eca0a4408b20dfe1aac0b88ab2`;
baseline is `66b2bb65c191de19b24739feedc9a67406c7a5d3d5e73797d7b8a36d7826e9bb`.
The earlier `native-paired.json` predates the required target-symlink barrier
and telemetry refinements; use **`native-paired-final.json`** for the result.

## State and operation model

The Linux-only all-local, nonreplacement branch owns one outer `Task.Run` and
one `SmallFileCohort`. The cohort owns one pooled producer buffer (64 KiB by default) and
the unchanged `PublicationQueue`: at most eight staged files and four scoped
file-sync workers. Each member still computes its original
`PhysicalTargetPath` in input order. It retains `TransferOverlap.SameNode`
and uses the existing `QueueCopy`, per-file metadata application, durable
flush, source-ordered publication and private-stage cleanup.

| Admission | Action |
| --- | --- |
| Independent regular file ≤ 64 KiB | Stage through existing queue |
| Same physical source/target node | Existing identity-preserving no-op |
| Source physically related to destination root | Drain **before reading/capturing** source, then original local-copy fallback |
| Destination entry is a symlink | Drain, then original local-copy fallback **before staging subsequent members** |
| Large file, link, directory or other node | Drain, then original local-copy fallback |
| Projection/capture/parent-creation failure | Drain prior prefix once, then propagate |
| Queue reserve/publication error | Propagate directly; disposal abandons later stages without another drain |

Replacement, mixed/remote endpoints and non-Linux behavior remain unchanged.
No upfront filesystem capture of all sources is permitted: a later source
may observe an earlier output, and a later source error must retain the
already-completed prefix.

### Why final realpath alone is insufficient

Independent review found a concrete ordering counterexample in the first
prototype. `out/gate` is a directory symlink to an external directory holding
`later`; `alias` is another symlink through `out/gate`. Sources are
`[input/gate, alias/later]`, where `input/gate` is regular. Serial copying
replaces `out/gate` before opening the second source, so that source fails
with ENOTDIR. Lexical plus final `realpath` relatedness loses the intermediate
traversal: the original prototype incorrectly staged both sources and
succeeded. The retained `symlink-repro.json` records actual baseline failure
versus the rejected prototype's success.

The narrow final target-link barrier preserves this behavior without
rejecting ordinary sources merely because they have symlinked ancestors.
The updated native and managed independent checks confirm first-member
publication, the correct later failure, absence of later output/stages and
preservation of the external directory.

## Comparable measurement

Two private snapshots have identical Core/Runtime sources except
`NativeHostIO.PathBatch.cs` and `TransferFiles.cs`. The small Native AOT host
calls `NativeHostIO.TransferPathBatchAsync` directly. Its unchanged-control
mode instead calls actual `NativeHostIO.TransferPathAsync` separately for
every selected source. It does not emulate copying with a new algorithm.

The fixture is the actual
[`_local_range_copy`](../../tests/Performance/Corpus/text_paths.py) generator:
size 144, seed 17, original shuffled manifest order, 135 selected regular
files, 127 ≤ 64 KiB and eight larger files, 6,588,849 payload bytes. First
deployment starts with its 33 prescribed stale outputs; redeployment starts
with all copied files plus an unrelated receiver sentinel. Each image gets
a freshly generated equivalent fixture, one untimed warmup and 13 alternating
pairs. Sources are warm-cache as a consequence of fixture creation. CPU
producer/worker affinity is logical CPU 5; other I/O cohorts were paused.

The host stopwatch covers actual transfer dispatch through completion,
including worker creation, flush, ordered publication and joining. The
separate Python subprocess timer includes component startup and argument
setup. Linux child user+kernel CPU includes owned threads, not unrelated
filesystem kernel-thread CPU. Verification and fixture work are excluded.

| Route / phase | Baseline transfer p50 ms | Candidate p50 ms | Median paired transfer change | Whole component wall | Child CPU |
| --- | ---: | ---: | ---: | ---: | ---: |
| Batch / first | 203.868 | 102.782 | −49.49% | −47.70% | −4.79% |
| Batch / redeploy | 211.292 | 103.348 | −51.07% | −49.75% | −10.38% |
| Individual control / first | 186.963 | 180.406 | −2.41% | −3.33% | −4.66% |
| Individual control / redeploy | 184.573 | 185.598 | +1.78% | +1.76% | +4.29% |

The unchanged individual effect has noise-scale changes rather than the
batch's approximately 50% reduction. This distinguishes the new cohort
path from an unrelated global file-copy improvement. The final candidate's
extra target-link classification retains the large measured improvement.
Medians of paired percentage changes differ from changes between medians.

**Trade-off:** cumulative managed allocation rises from 848,448 to 1,053,336
bytes first-deploy and from 1,044,480 to 1,302,656 bytes redeploy (paired
+24.78%/+24.71%). Additional physical-relatedness/target classification and
queued publication ownership add work; these measurements do not attribute
individual allocation sites. This is 204,888/258,176 additional bytes (200.1/252.1 KiB) of total
allocation for 135 files, not a larger live pending-file queue or per-file
payload buffer. No unbounded producer concurrency is introduced.
The inactive cohort buffer is retained across a legacy fallback; that operation
can temporarily rent its own producer buffer. The queue's live-file/worker bounds
remain fixed. Eligibility uses captured source length, not a new rejection of
files that grow during copying; unchanged-source fixture sizes are not a hard
quota on concurrently changing source files.

Reproduce from the source snapshot in a clean matching checkout:

```sh
# Extracts only .temp/local-cohort and .temp/local-cohort-checks paths.
tar -xzf artifacts/benchmarks/latency-continuation/local-path-cohort/component-source.tar.gz
for image in baseline candidate; do
  taskset -c 5 .temp/hpir/sdk/dotnet publish \
    .temp/local-cohort/$image/Probe/Probe.csproj -c Release -r linux-x64 \
    --artifacts-path .temp/local-cohort/build-$image \
    -o .temp/local-cohort/native-$image -m:1 -nr:false \
    -p:UseSharedCompilation=false
done
taskset -c 5 python3 artifacts/benchmarks/latency-continuation/local-path-cohort/measure.py \
  --baseline .temp/local-cohort/native-baseline/Msync.Transfer.Tests \
  --candidate .temp/local-cohort/native-candidate/Msync.Transfer.Tests \
  --pairs 13 --output .temp/local-cohort/reproduced.json
```

The exact SDK is `.temp/hpir/sdk/dotnet` 10.0.403. The supplied binaries also
allow replay without publishing. `component-source.tar.gz` includes the
updated independent checks; recompilation can change binary layout/hash
without changing the measured operation contract.

## Actual telemetry and behavioral controls

`file.cohort.local` records raw/physical destination, selected/admitted/
actually queued/same-node/fallback counts. Per-member `file.cohort.project`
records raw and physical source/destination and the input index.
`file.cohort.admission` records the decision, actual paths and source index.
All barrier errors mark that admission scope as failed without another
`Finish`. Existing staged-file scopes retain the actual copy/sync/publication
cause and lifetime, including later abandonment.

A checked diagnostic fixture records 135 projection phases, 127
`small_regular` admissions, eight `large_file` fallbacks, 135 successful
`file.sync` and 135 successful `file.publish` phases, four worker starts and
one worker stop. The explicit `target_link` barrier-error fixture confirms
that a preceding blocked publication marks the barrier admission `error`,
leaves the target symlink untouched and abandons later staged files. These
are untimed managed diagnostic receipts, separate from native off timings.

The parent's independent native journey passes exact payload/native-ns
mtime/modes, newline/percent/backslash/Unicode spellings, 64 KiB eligibility
and 65,537-byte fallback, receiver state, old hardlink inode preservation,
same-node identity, directory/link and physically related barriers, blocked
publication/source-denial prefix plus retry, private-stage cleanup, bounded
queue depth, four-worker ownership and the intermediate-symlink regression.
The parent owns whole-CLI source identity/excerpt/diagnostic acceptance after
integration; component checks do not substitute for that user journey.

## Integrated whole-CLI acceptance

The final frozen Native AOT image is
`artifacts/benchmarks/latency-continuation/candidate-unified/msync`, SHA-256
`817585917d8ce525c04ba306c8237efc56df7e675897853ba725a3b636acfe57`.
The stock Range corpus is compared with the first working crosscuts image
`4a7c38e0418e27cf096afe8948038def6045628ac6f660a33cbd287a3c55fc9b`,
not the older R7 image that could not execute this program. Both execute the
unchanged stock source. This integrated comparison also contains other
compiler/runtime changes; the matched component experiment isolates the I/O
mechanism, while these numbers measure the actual delivered product.

CPU 5, auto JIT, telemetry off, one warmup, seven alternating process pairs,
both default seeds 17/503, smoke and standard, all source/object/bound routes:

| Standard seed / route | Crosscuts p50 ms | Unified p50 ms | Median paired change |
| --- | ---: | ---: | ---: |
| 17 / bound | 268.909 | 124.884 | −51.07% |
| 17 / object | 199.337 | 113.466 | −45.77% |
| 17 / source | 258.433 | 144.889 | −44.03% |
| 503 / bound | 199.751 | 110.168 | −44.74% |
| 503 / object | 191.019 | 110.639 | −45.95% |
| 503 / source | 271.725 | 155.306 | −42.76% |

Every timed observation passes the independent stdout/file-set/content/absent
oracles. Additional native mode and nanosecond-mtime checks cover every output
in the final smoke and standard fixtures. Smoke contains just two manifest
members: its paired cells range −9.19% to +3.35%, rather than showing the
standard batch's large gain. No universal tiny-batch improvement is claimed.

The maintained real CLI journey
[`local_cohort_journey.py`](../../tests/Msync.EndToEnd/local_cohort_journey.py)
passes both the crosscuts control and unified image. It uses the unchanged
stock manifest program with 32 files and a 64 KiB/65,537-byte boundary:

- Blocked publication and source denial retain exactly the preceding five
  completed files, leave all later files absent, clean owned stages and keep
  the receiver-owned sentinel/obstruction. Retry restores all 32 exact payloads,
  modes and native nanosecond mtimes.
- Both failures report `E0300` at `cohort.msync:10:1`, retain the actual
  `selected -> ./out/;` excerpt and exact directory/access-denied cause.
  The owning `hpir.effect.path_batch` and run outcomes are `error`; exporters
  complete successfully. Unified metrics show 32 selected members and four
  owned worker starts/join.
- The intermediate-directory-link case publishes `gate` and then fails on
  the now-invalid `alias/later` source, matching crosscuts. No later output
  or owned stage survives. This directly validates the target-link barrier
  through guest Path production, native transfer and CLI diagnostic rendering.

Separate **untimed native** standard-fixture diagnostics confirm 135 file
syncs/publications on each image. Unified records 135 projection phases,
127 queued small files/eight large fallbacks and four owned workers. Crosscuts
has no flat-cohort worker phases and its 135 sync intervals are serial.
Observer-heavy SQLite timings are not substituted for the off-mode latencies
above; recording changes storage/CPU scheduling substantially.

### Default I/O endpoint and unchanged-route control

The same native image was also compared directly with original R7
`f008b9f7e47ca9e7f62836ee0a9b7437dfb429f9dbe188fdacebcd0af67b1f31`
using the standard local I/O group, seed 17, seven pairs/one warmup, CPU 5:

| Default I/O / phase | R7 p50 ms | Unified p50 ms | Median paired change |
| --- | ---: | ---: | ---: |
| Source tree / first | 236.255 | 213.391 | −7.81% |
| Source tree / redeploy | 246.976 | 197.909 | −20.30% |
| Release-v1 / first | 98.800 | 86.074 | −12.74% |
| Release-v1 / redeploy | 96.519 | 86.860 | +2.02% |
| Artifact batch / first | 160.717 | 161.621 | −0.54% |
| Artifact batch / redeploy | 186.983 | 176.307 | −1.97% |

These are real endpoint measurements, not products of ratios from separate
cohorts. Bulk and release redeploy remain mixed/near-neutral; not every I/O
cell has a significant improvement.

For transparency, the intermediate crosscuts → unified control is also
retained: source first/redeploy +6.53%/+6.84%, release −6.90%/+1.83%, artifact
−3.49%/−7.00%. An eleven-pair source-only repeat gives +5.29%/−1.54%; across
both source cohorts, medians are +5.91%/+4.65%, with eleven of eighteen pairs
slower in each phase. We do not erase these upward cells or claim their cause
is identified. The scalar tree route does not call the changed flat Path
cohort. Native diagnostics show the same 377 syncs/four workers and no Path
batch scopes on either image; a diagnostic tree control has compile
9.38 → 8.05 ms and sync interval union 416.98 → 305.63 ms, the opposite
storage direction from the off-mode comparison. Those observer-heavy samples
locate work but do not establish another default-route speedup or explain
the small mixed control movement.

All full-CLI samples, actual native source-owned failures/SQLite, metadata
receipts, image hashes and both favorable and unfavorable I/O controls are in
[`local-path-cohort-cli/`](../../artifacts/benchmarks/latency-continuation/local-path-cohort-cli/).
The raw SQLite recordings are compressed in `native-diagnostics.tar.gz`.

## Exception-order correction after the measured component

Independent whole-CLI review found another observable ordering detail after
the target-link correction: a later source traverses `bridge/later.txt`,
where `bridge` points through a destination `out/gate` that is initially
absent. Probing that source before the earlier queued regular `gate` is
published reports ENOENT. Serial execution first publishes the regular file,
then observes the invalid directory traversal instead. Draining and throwing
the saved early exception therefore preserves the prefix but reports a stale
filesystem cause.

The narrow exception-only correction catches IO/Unauthorized failures from
**pre-stage SameNode/metadata probing only, and only with a pending prefix**.
It records a nonterminal `prefix_reobserve` decision with the provisional
probe type/message and `cohort.probe_barrier=1`, finishes the prefix exactly
once, then returns to the original local-copy fallback to reobserve actual
state. `cohort.probe_barriers` counts these decisions. This is not a retry of
staging or publication: QueueCopy/Reserve/staging exceptions are outside the
catch, and parent-directory creation has its separate failure path. If the
prefix publication itself fails, its original owning error wins and later
stages are abandoned without another Finish.

[The separate correction snapshot and receipts](../../artifacts/benchmarks/latency-continuation/local-path-cohort/prefix-reobserve/)
preserve the earlier measured images/source receipts unchanged. Its isolated
managed build completes with zero warnings/errors and the updated independent
checks pass exact batch-vs-actual-serial exception Type/HResult/Message,
nonterminal probe telemetry, an earlier blocked publication retaining its
primary owner and preventing gate publication, and a formerly dangling leaf
that becomes valid after publication while retaining native link spelling.
Inspect `result.json`: the changed-traversal probe admission is `ok` while the
outer operation reports the real post-prefix failure; the blocked-prefix
barrier admission is `error` because the actual prefix publication failed.
Both clean all owned stages. The independent whole-Native-AOT candidate
`6ca88a36a0f1…` overlays only the three hashed transfer files on the native
Path-snapshot OOM control. The maintained real CLI journey now passes both
traversal barriers, the changed filesystem cause, the blocked-prefix primary
cause, the newly valid dangling source, source-denial/publication cleanup and
32-file retry with exact bytes, modes and nanosecond mtimes. Its source
manifest, CLI transcript and eight SQLite receipts are in
`artifacts/benchmarks/latency-continuation/unified-cohort/`. The latency
table above still identifies the original timed executable.

One discriminating replay confirms the corrected native image retains the
optimization: crosscuts `4a7c38e…` and corrected `6ca88a36a0f196347e2d7a95d7436a7808897f3db7577d55f3c8b3e434c2f272`
execute the **same baseline-produced bound artifact**
`d343cbab5392b1b868a2201082d5a57543c4a698a1a1120ff96b18239dd2e440`.
The stock standard seed-17 Range fixture, auto JIT, telemetry off, CPU 5,
one warmup and seven alternating pairs gives p50 **197.106 → 103.212 ms**,
median paired **−46.06%**, with seven of seven candidate wins. All independent
stdout/file-set/hash/absence oracles pass; all 135 final output modes and
native nanosecond mtimes match their sources. This comparison excludes
different compilers/artifacts and measures the actual corrected runtime/I/O
path, not just its managed probe. The exact artifact, raw timing/metadata and
image identities are retained as `same-artifact-native-*` and `replay-*`
inside the correction receipt directory linked above. No second broad matrix
or duplicate native failure run was substituted for this focused check.

## Engineering and research context

This reuses the already measured mechanism described in
[flush ownership](io-flush-ownership-20261130.md), rather than introducing a
second scheduler or weakening durability. Upstream
[ext4 `fsync.c`](https://kernel.googlesource.com/pub/scm/linux/kernel/git/torvalds/linux/+/0f23d56f17fdfc7db69d51f64c8b91bbab947aa9/fs/ext4/fsync.c)
shows that a file sync can include waiting for data writeback and a journal
transaction. [FastCommit (ATC 2024)](https://www.usenix.org/conference/atc24/presentation/shirwadkar)
explains the metadata/I/O amplification of application-driven fsync-heavy
workloads. These motivate investigating overlap rather than deleting syncs;
they do not prove this guest's exact journal/block behavior. Our causal
measurement is the actual cohort entry point plus unchanged individual
control, while telemetry verifies that every file still synchronizes and
publishes once.
