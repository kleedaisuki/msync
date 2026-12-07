# A finite remote selection is a filename list, not a shell command

The measured journey is a Linux CLI downloading the matches of a flat regular
expression from a configured OpenSSH peer into an existing local directory.
The peer already knows the source directory. The old path sent the directory
prefix in every absolute pathname, expanded every UTF-8 byte into five octal
characters, decoded each name in a shell command substitution, rebuilt the
entire positional argument vector for successive names, then repeated the
working-directory arguments for tar.

The archive producer now gets a single working directory and an ordered
stream of raw relative names ending in NUL. GNU tar consumes them with
[`--null -T -`](https://www.gnu.org/software/tar/manual/tar.html#nul).
Writing names and reading archive data are separate live operations on one
SSH process; a full pipe in one direction does not prevent progress in the
other. The tar/PAX payload, timestamps, per-file publication, durability and
installation order remain in effect. Neither peer requires an extra program,
scratch manifest or source cache. Same-peer installation and WSL's post-tar
acknowledgment retain their line-framed owner; ordinary paths use a literal
tag and paths containing LF use octal.

## Matched AOT observations

The clean 0.9.9 .NET 11 Linux x64 build was `8bb3bea01f19…`. The first
integrated candidate was `e43040389ed4…`. Sizes and durations are for the
same files on this host. Five alternating pairs, CPU 3, warm page cache,
telemetry disabled. Both images always used a fresh SSH connection, public-key
authentication and exec session. The source/JIT caches were disabled. Before
each regular-file CLI sample the harness replaced all destination contents
with wrong data; after the run it verified bytes, mode, nanosecond mtime,
filename set and receiver-only sentinel. The source files are small: this is
a selection and per-entry overhead case, not a bandwidth benchmark.

| Selected regular files | Name message bytes, control → candidate | Remote producer p50 ms | Full CLI p50 ms |
| --- | ---: | ---: | ---: |
| 6 | 2,251 → 93 | 15.15 → 7.98 (1.90×) | 167.61 → 158.90 (1.05×) |
| 256 | 97,501 → 4,343 | 634.74 → 14.94 (42.50×) | 1,111.50 → 556.75 (2.00×) |

A separate untimed `strace -f` of the captured 256-name producer shows
**513 → 1 `clone` system calls**, removing exactly two shell children per
selected member. `vfork` (2) and `execve` (9 attempts) remained the same.
A distinct 1,024-name symlink-farm distribution preserves every link target,
link mode and nanosecond link mtime, replacing intentionally stale links.
In three alternating pairs the end-to-end CLI went from **6,559.74 to
363.65 ms (18.04×)**; the producer went from 6,009.64 to 32.37 ms
(185.66×). Links require identity and publication work but do not incur the
regular-file payload flush. This shape separates the selection bottleneck
from the small-regular-file storage path.

The producer measurement replays the **actual script and exact input bytes
captured from each executable** under `/bin/sh`, including discovery and
tar creation, and verifies all archived payloads. Its timer excludes SSH,
client compilation, installation and the oracle. Captures used an untimed
`tee`; all timed CLI samples restored the ordinary native SSH launcher.
The end-to-end speedup includes authentication, receiver writes/syncs and
the host's execution variability. It does not measure ordinary whole-tree
uploads, incremental selection, or interactions over a WAN.

## Final native image

Revision B (`343b650ed876…`) also preserves native sender stderr when an
archive read fails, settling both sides and reporting their individual
causes. The same-toolchain control and final candidate reproduced these
separate latency boundaries in fresh alternating pairs:

| Selected shape | Pairs | Producer p50 ms (speedup) | Full CLI p50 ms (speedup) |
| --- | ---: | ---: | ---: |
| 6 regular files | 5 | 16.98 → 8.33 (2.04×) | 163.64 → 151.89 (1.08×) |
| 256 regular files | 5 | 551.67 → 15.25 (36.19×) | 1,154.34 → 597.51 (1.93×) |
| 1,024 symbolic links | 3 | 10,707.72 → 42.35 (252.82×) | 8,339.69 → 600.96 (13.88×) |
| 2,048 symbolic links | 3 | 15,576.25 → 36.93 (421.83×) | 16,118.53 → 651.66 (24.73×) |

For the 2,048-link size doubling the baseline sent 780,253 name bytes;
the candidate sent 34,807. All three raw CLI pairs exceeded 22×. This is
a real, synthetic high-cardinality symlink deployment, not a population
frequency estimate or a claim that small files receive the same speedup.

The final native [fault receipt](../../artifacts/benchmarks/remote-selection-20261207/revision-b/journey-receipt.json)
has an error run and an owning `transport.selection.retire_failure` span
containing the SSH endpoint, exit 127, and the missing producer executable,
alongside the broken pipe and short archive observed by its two streams.
The local publication conflict exposes the destination, source statement,
E0300 and a failed `file.publish` span; the receiver-owned directory survives,
and removing the obstruction permits a checked retry.

### Ordinary local tree as an independent control

The same final binary also ran the standard local `source-tree`, seed 17,
with diagnostics on CPU 6. First deploy selected, synchronized and published
377 regular files. Redeploy edited/added 17 files, selected 378, and recorded
**378 file syncs and 378 publications**. The union of sync intervals on
redeploy was 292.47 ms and the union of publication waits was 227.82 ms,
overlapping inside 377.47 ms of file-copy span coverage. These are one-run
diagnostic intervals, not a second speedup comparison; never add them.
Exact bytes, modes, ns mtimes, empty directory and receiver-owned sentinel
were checked with the standard oracle. This makes the distinction concrete:
removing selector protocol work does not change ordinary whole-tree
deployment into a changed-files operation.
[Raw counts and SQLite](../../artifacts/benchmarks/remote-selection-20261207/revision-b/local-source-tree/).

## Reproduction and fault control

```sh
python3 tests/Performance/RemoteSelection/paired.py \
  --control CONTROL --candidate CANDIDATE --cpu 3 --count 256 --pairs 5 \
  --output artifacts/benchmarks/remote-selection-20261207/n256
python3 tests/Performance/RemoteSelection/paired.py \
  --control CONTROL --candidate CANDIDATE --cpu 3 --links --count 2048 --pairs 3 \
  --output artifacts/benchmarks/remote-selection-20261207/revision-b/links2048
python3 tests/IO/remote_selection_manifest.py CANDIDATE
```

[Harness](../../tests/Performance/RemoteSelection/paired.py) and
[actual channel/failure journeys](../../tests/IO/remote_selection_manifest.py).
Raw captures and per-pair numbers:
[`artifacts/benchmarks/remote-selection-20261207/`](../../artifacts/benchmarks/remote-selection-20261207/).
The fault journey includes literal LF, CR, UTF-8, percent escapes, initial
dash, shell control-like names, selected directories, symlink identity,
two-peer relay, zero matches and a name stream larger than a pipe. It
forces a real remote executable lookup failure while names are in flight
and a real local rename conflict; diagnostic assertions cover source
identity, E0300, concrete causes in SQLite, cleanup and retry. The comparison
between the producer and CLI is an example of a local 20× result that
does not transfer directly to whole-operation latency.
