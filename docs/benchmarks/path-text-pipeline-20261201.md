# Lazy line-to-Path cohorts

The existing optional `local-range-copy` corpus used to fail, before any
timing, with E0400 at `ranges.transform(io.read_lines(...), fn(row: String)
{ ... })`. The real callback returns the physical 48-byte Path record;
the file-backed text pipeline had assumed a one-word Number result. The
same optional program also requires materializing the filtered Paths and
transferring that snapshot as one cohort.

The producer now carries the selected callback's item type, and the
consumer uses the existing record result/parameter ABI. One cursor owns
file opening, lazy lines, callbacks, accepted-item limits and cleanup.
Materializing uses a single typed growable buffer with a real Path
layout; it keeps the current line allocation base, transient borrowed Path fields and
the snapshot alive only at their generated collection sites. A rejected
row is not buffered. In particular a zero limit never pulls a line.
Predicate call and demand are shared with the existing vector filter;
loss of readiness is not turned into eager I/O.

The new transfer import admits the completed snapshot through the same
effect owner and native cohort-copy implementation as the existing
guest-produced Path batch. A ready snapshot does not allocate a task
to pretend that delivery is pending. The existing guest delivery keeps
its causal telemetry link even if it is already complete at observation.
Projection converts each Path once, sharing the immutable directory and
home strings while their guest anchors remain unchanged within the
cohort. It retains endpoint, spelling, identity of the source range
and filesystem publication behavior. No format version or old import
ordinal changed.

The owning compiler span exposes selected plans/predicate sites, Path
pull sites, snapshot sites, opens/closes and synthetic root sites.
Runtime growth reports element width, new capacity and copied bytes;
the transfer bridge reports selected/copied Paths and materialized
anchor strings. The actual read, cursor cleanup and cohort transfer
continue to own source-specific errors.

The managed CLI overlay initially passed O0–O3 source, object and bound
routes, including 69 exact map/predicate calls to select 35 files, three
48-byte buffer growths (capacities 16/32/64), all output bytes, absent
source during detached execution, zero-demand behavior and read
failure/recovery. The maintained test is
`tests/Msync.EndToEnd/path_text_pipeline_journey.py`. It also checks
anchor materialization counts and reject-before-publish on conflicting
basenames.

Exact Linux x64 Native AOT `4a7c38e0418e…` passes that maintained
journey both with default automatic execution and with `MSYNC_JIT=off`.
The O2 controls also pass using the bundled LLVM backend. The lossless
standard source recording contains 8,973 records, a successful root,
five typed buffer growths, and 135 Paths projected with two anchor
materializations.
The original stock corpus passes smoke and standard sizes on all three
routes using its actual file/reset oracle; see the independent timings
in the [crosscut matrix](crosscut-performance-20261201.md).
An isolated typed-extent artifact also verifies the impossible-growth
diagnostic in the actual managed CLI: E0300, original source range,
48-byte element width, requested capacity and failed owning growth span
(`artifacts/benchmarks/latency-continuation/path-extent/`).

A separate Native AOT source journey exercises exhaustion at the host
projection, rather than at guest allocation. With the Linux managed heap
capped at 16 MiB, projecting 5,600 long Paths aborted the old candidate
in `CopyPathSnapshot`. The repaired binary reports E0300 and the actual
count/excerpt at the transfer, retains `System.OutOfMemoryException` in
the failed owning scope, and publishes nothing. Dry run skips projection,
and an ordinary exact-byte copy then succeeds with the same cap. See
`artifacts/benchmarks/latency-continuation/unified/path-snapshot-oom/`.

The stock `local-range-copy` fixture is a separate workload. It is
incorrect to report percent faster versus the prior product because
that product produced no successful timing observation. Its former
failure and unchanged source are documented in
[performance validation](head-optimization-validation.md#existing-optional-control-gap).
On this code path, [stream fusion](https://www.cs.tufts.edu/~nr/cs257/archive/duncan-coutts/stream-fusion.pdf)
motivates using one pull loop rather than intermediary lists. As in
[Rust's lazy Iterator adapters](https://doc.rust-lang.org/std/iter/),
construction itself does not demand data; unlike a generic pure
iterator, this implementation explicitly owns file reads, suspension,
transfer admission, and fallible cleanup.
