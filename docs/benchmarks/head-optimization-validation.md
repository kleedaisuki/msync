# End-to-end optimization validation (2026-11-30)

This note records independent acceptance and known coverage gaps for the
HEAD optimization investigation. Numerical before/after performance evidence
belongs in the paired benchmark report, not this setup/acceptance record.

## Harness acceptance

The existing six-group runner passed against the near-HEAD Native AOT image
`artifacts/validation/directory-creation-cli/msync` with current `object` syntax:

```sh
python3 tests/Performance/run.py \
  --binary artifacts/validation/directory-creation-cli/msync \
  --samples 1 --warmups 0 --scale smoke --route all \
  --submissions 16 --window 8 --cpu 7 \
  --work .temp/matrix-health-20261130
```

All seven CLI cases, three local deployment profiles with first deployment and
redeployment, twelve application fixtures with source/object/bound routes,
seven interactive cases, both editor workflows, and fixed/growing colored-PTY
sessions completed their independent harness checks. The command began on
CPU 7 before measurement ownership was assigned; its parent/children were
moved to CPU 11 during the I/O group. Therefore this receipt establishes
functional acceptance only and must not be used as timing evidence.
The frozen corpus payloads remained unchanged.

Real OpenSSH acceptance also passed all three profiles, both deployment phases
and both upload/download directions (twelve observations):

```sh
taskset -c 11 python3 tests/Performance/sync_journey.py \
  --binary artifacts/validation/directory-creation-cli/msync \
  --samples 1 --warmups 0 \
  --profile source-tree --profile release-v1 --profile artifact-batch \
  --transport ssh-loopback --transport ssh-download --seed 17 \
  --work .temp/matrix-ssh-health-20261130
```

## Existing optional-control gap

Eight explicit diagnostic workloads passed all three smoke routes: B+ inventory,
heap scheduler, polygon queries, band classification, segment screening,
literal-segment parity, ordered calibration, and local manifest copy. The ninth,
`local-range-copy`, fails during compilation before any timing sample. Its
`ranges::transform(io::read_lines(...), fn(row: String) { ./input / row })`
operation is not admitted by HPIR selection. The diagnostic is `E0400`, with
`workload.msync:4:13` and the complete three-line operation excerpt.

The failure was reproduced with the clean exact-HEAD baseline, not just the
near-HEAD acceptance image:

```sh
cd .temp/matrix-diagnostics-health-20261130/local-range-copy/smoke/17
taskset -c 11 /home/moesegfault/msync/artifacts/benchmarks/head-optimization/baseline/msync \
  --no-config --no-telemetry compile -O2 workload.msync -o exact-head.mso
```

The concrete cause is HPIR selection of
`msync.builtin.ranges.transform.0 (PointerTyID, msync.function) -> PointerTyID`.
The frozen source, independent file oracle, and failed-route context remain
in `.temp/matrix-diagnostics-health-20261130/`. This existing optional-control
gap is not a default-suite failure and is not repaired by rewriting the input
or silently removing the control.

## Failure and recovery probes

The independent typed probe `.temp/perf-validation/failures.py` creates its
own fresh artifacts and destinations. Against the clean baseline it passed:

- A 401-byte valid format-8 portable image has four 21-byte `<main>`
  instructions starting at byte 115. Its truncated counterpart ends at byte
  125, inside the first instruction rather than at an arbitrary artifact tail.
  The CLI returns nonzero, retains the concrete table-length failure and
  artifact filename, and records failed `compiler.hpir.image.decode`,
  `artifact.read`, and `run` spans in a completed exporter session. A subsequent
  valid sibling execution prints `42` with zero exit status and empty stderr.
- A sorted 32-file small-file copy encounters an existing receiver-owned
  directory at `005.txt`. The first five files are published; later queued
  files are abandoned and their owned temporary stages are removed. A separate
  `.msync-unrelated` sentinel and the receiver-owned directory child survive.
  The CLI reports `E0300`, `copy.msync:1:1`, the transfer excerpt, target
  identity, and concrete `Is a directory` cause; `file.publish` and `run`
  are failures in a completed exporter session. Removing only the deliberate
  obstruction lets a subsequent command publish all 32 correct payloads.

Baseline receipt: `.temp/perf-failures-baseline/result.json`.
The baseline artifact CLI diagnostic uses the established plain `error:`
format rather than a numbered diagnostic code. This observation is distinct
from the transfer path's stable `E0300` code.

The integrated Native AOT candidate at
`artifacts/benchmarks/head-optimization/candidate/msync` passed both probes on
CPU 11, retaining the same failure causes, source excerpts, prefix publication,
stage ownership, and recovery behavior. Candidate receipt:
`artifacts/benchmarks/head-optimization/failure-journeys/result.json`.
Additional direct SQLite checks
confirmed the optimized paths rather than only their final outputs:

- The failed artifact read records `artifact.path=truncated.mso` and stable
  `E0401`; decode, artifact-read and command outcomes are all failures. The valid sibling's
  separate diagnostics replay records one decoded instruction block, four
  instructions, 84 bytes, and exactly two cached-extent length queries.
  Recording completed without exporter errors.
- The failed transfer starts exactly four dedicated sync workers, reports
  capacity four, and records successful worker shutdown with count four.
  The successful 32-file recovery replay records exactly 32 successful
  `file.sync` and 32 successful `file.publish` spans, four worker starts and
  one successful worker stop. These are counts of real operations, not a
  durability relaxation or a worker count inferred from wall time.
- The optional `local-range-copy` control still produces the same baseline
  `E0400` HPIR selection cause and source excerpt on the integrated candidate.

The retained `failure-journeys/` includes the artifact and publication
SQLite databases for failed and recovered commands.

## Reporting semantics

`tests/Performance/summarize.py` follows the existing six-group suite receipts
or reads standalone group reports. It preserves workload, input shape, scale,
seed, execution route, transport, operation phase, and session age. CLI,
application, deployment, randomized editor observations and alternating
persistent protocol requests retain actual paired sample ratios. Whole
PTY sessions use explicitly unpaired p50 ratios. Optional controls remain
separate under the current catalog, including when reading older reports
that called them core.

A single-image report is a snapshot in the Current column, including the
corpus runner's internally named `baseline` image. Two-image metadata retains
Baseline/Current even when a failed route has only one arm. CPU measurements
appear only when the source receipt provides per-sample CPU values. Counts and
ranges describe matched cells without pooling unlike request latencies or
manufacturing a universal score. Duplicate same-arm cells are rejected rather
than merging independent experiments.

The reporter was checked using real single-image six-group/SSH receipts and
an existing seven-pair historical suite. The corpus paired median exactly
matched the original stored value; session windows retained their actual 64
observations and p50; the historical partial failure remained visible. Focused
Ruff and mypy checks passed. The clean exact-HEAD baseline snapshot
`.temp/perf-full-baseline/` reports 80 wall-latency cells, all as a single Current
arm, with complete loaded receipts.
