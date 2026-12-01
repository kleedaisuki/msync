# Redirected UTF-8 input: buffered lines without per-row Tasks

## Workload and mechanism

The frozen standard/seed-17 `live-policy-dispatch` image reads 28,000 short
numeric lines from redirected stdin. Its route was already
`RedirectedTextInput` → `IAsyncLineInput` → `StandardTextInput` direct execution;
it did **not** dispatch each line to the thread pool. The repeated allocation
was inside the exact .NET 10.0.14 `StreamReader`: its
[`ReadLineAsync(CancellationToken)`](https://github.com/dotnet/runtime/blob/v10.0.14/src/libraries/System.Private.CoreLib/src/System/IO/StreamReader.cs#L802)
wraps `ReadLineAsyncInternal`, an `async Task<string?>`, even when the entire
nonempty line is already decoded. The product-owned replacement eliminates
that per-row Task, not asynchronous pipe reads or input serialization.

`Utf8TextInput` uses public `Stream.ReadAsync` and the strict UTF-8 `Decoder`.
It retains the existing 8 KiB byte buffer and one decoded-character buffer.
A complete buffered line returns a synchronously completed `ValueTask<string?>`;
only refill or CR lookahead may wait. Refills do not read ahead until an
arbitrary large character request is full: a complete LF-terminated line can
finish while the writer keeps the pipe open. CR at a buffer boundary retains
the established lookahead for a possible LF. UTF-8's optional initial BOM is
stripped across partial byte reads; other encodings are not auto-detected.

The CLI keeps one lazy reader for both REPL commands and guest program input.
`ReadToEndAsync` starts from the same unconsumed decoded characters, preserving
line endings. `StandardTextInput` still owns the same per-reader turn and keeps
it until an underlying read finishes, including when cancellation returns to
the caller earlier. Arbitrary host readers and actual terminal input retain
all previous dispatch behavior. No CoreLib private fields, reflection,
replacement Unicode tables, whole-input buffering, or wire changes are used.

## Controlled Native AOT probe

A small Native AOT host executes the exact frozen `.mexe` using
`HpirExecutor.RunAdaptive`, actual redirected stdin pipes, and the fixture's
independent `expected.utf8` oracle. One executable selects either an exact
(non-subclassed) `StreamReader` wrapped by `IAsyncLineInput`, or the final
`Utf8TextInput`. Both lanes use the same Runtime/Core assemblies and artifacts.
The host records execution CPU/wall and precise total managed allocated bytes;
it excludes artifact loading from those measurements. Recording is off.
Thirty-one alternating pairs run on CPU 4 after a warmup per lane/case.

| Frozen workload | StreamReader bytes p50 | Owned decoder bytes p50 | Allocation change | Paired CPU median | Paired wall median |
| --- | ---: | ---: | ---: | ---: | ---: |
| live-policy-dispatch | 4,262,152 | 2,247,072 | −47.28% | −7.84% | −8.82% |
| bounded-sensor-pipeline | 2,375,712 | 1,292,192 | −45.61% | −14.00% | −14.85% |
| numeric-record-stream (two header lines) | 86,392 | 86,352 | −0.05% | −0.58% | +0.61% |

These are **causal probe** results, not full CLI latency claims. Concurrent
Native AOT publication and other agents' profiles caused substantial timing
spread: policy paired CPU IQR was approximately −35% to +21%. Allocations are
stable and match the removal of approximately 72 bytes per ordinary input
line. The two-line numeric workload is a nonhit control, not a purported
numerical algorithm speedup. Actual integrated CLI timings belong in the
parent continuation report.

Same-host Callgrind, with exact output, independently reduces total simulated
instructions from 105,173,228 to 102,773,617 (−2.28%). `ReadOwned` inclusive work
goes from 24,781,102 to 22,256,468 (−10.19%). These are simulated instruction
counts, not hardware retired instructions or fractions of wall time.

The first disposable probe incorrectly subclassed StreamReader. CoreLib
intentionally falls back to `TextReader` for subclasses, introducing thread-pool
work absent from the actual CLI. Those measurements were discarded; the
retained comparison uses a wrapper around an exact StreamReader instance.

Raw final pairs, image hashes, comparison driver and acceptance output are in
`artifacts/benchmarks/cache-continuation/input/`. The isolated host/source and
build logs are under `.temp/input-runtime/`. The SDK was 10.0.403 with Native
AOT runtime 10.0.14. Reproduce the pinned comparison with
`python3 .temp/input-runtime/compare-product.py` after publishing
`.temp/input-runtime/product-probe/Probe.csproj` to the product-native directory.

## Semantics and observability

`tests/HpirRuntime/Utf8TextInputChecks.cs` compares exact public StreamReader
results for empty and long lines, LF/CRLF/lone CR, Unicode/combining and split
four-byte scalars, with and without BOM and byte chunks 1/2/3/7/8191/8192.
Malformed, truncated, overlong and surrogate UTF-8 plus a UTF-16 BOM retain
strict decoding failure. Shared command/runtime/read-to-end consumption is
checked. Actual asynchronous named pipes verify complete-line readiness before
EOF, CR lookahead, partial-scalar suspension, cancellation and successful next
read without a retained turn.

Each observed runtime read records `input.decoder`, buffered/refill path,
initial buffered state, refill count and pending refills, bytes and UTF-16 units
decoded, cross-buffer line fragments, CR-boundary lookahead, and initial BOM
bytes/partial-prefix refills. The existing read span preserves error/cancellation
outcomes and ownership. With recording disabled, no observation object is
allocated. Byte/unit work is attached to the line that caused the refill, not
misreported as the current line's length.

## Completed-owner dispatch refinement

The instruction profile also exposed repeated `ReadOwned` async state-machine
startup on already-successful `ValueTask` results. The final implementation
consumes a completed result directly, **before** releasing the reader turn.
Only pending or faulted results enter the focused `AwaitOwned` helper, whose
`finally` retains the established release-on-completion behavior. This is not
a change to the outer timeline/AsyncLocal scope or cancellation admission.

With the same decoder and frozen policy artifact, a second Native AOT snapshot
changes only that completed-owner dispatch. Total Callgrind instructions fall
from 102,773,617 to 98,856,033 (−3.81%; −6.01% versus the original StreamReader
probe). Fifteen alternating actual-pipe pairs give policy CPU paired median
−7.66%, wall −8.32%. Sensor +1.86% and numeric +1.01% are mixed/noisy controls,
not asserted speedups. The fast-owner raw receipt explicitly maps its historical
`stream`/`owned` lane labels to async-owner/inline-owner: **both** use the new
owned UTF-8 decoder. That comparison must not be confused with the first
StreamReader-versus-decoder experiment.

Additional source-backed `IValueTaskSource` checks assert that `GetResult` runs
while the reader turn is still held. Synchronous reader exceptions and already
faulted ValueTasks both retain the specific IOException and allow the next read
without a duplicated or retained turn. All earlier decoder and real-pipe
cancellation checks pass with the final owner implementation.

## Actual product acceptance

The integrated R6 Native AOT CLI passes the existing
`stdlib_stdio_journey.py` redirected journey: no-input planning, source/object/
bound and file-redirected input, BOM and mixed newline/Unicode records,
line-to-ReadToEnd preservation, shared redirected REPL/runtime consumption,
source-on-stdin EOF, and open-pipe prompt/pending-scope handoff. A malformed
UTF-8 source journey retains byte-identical R4 stdout/stderr: one `before`
prefix, `E0300`, original source line 2 and excerpt, and the concrete
`DecoderFallbackException` byte cause. Detailed recording attributes the owned
UTF-8 refill and failed decode to `input.read_line`.

At the R4/R6 decoder-refinement epoch, the existing `--tty` prompt fixture
failed on both images before reading:
`let value? = io.prompt(...)` hits the pre-existing `E0400` unfinished
text-completion physical-carrier boundary. A direct demanded-read PTY journey
avoids that unrelated unsupported declaration and passes actual terminal
Unicode input, blocked-read Ctrl-C, and successful subsequent submissions.
Actual terminal input still uses its unchanged terminal-owned adapter.

The exact final R7 image `f008b9f7e47c…` receives a fresh narrow actual-CLI
spot check after the completed-owner change: a pipe stays open until the
once-only `before` prefix is observed, then malformed UTF-8 produces the exact
prior `E0300` source excerpt/cause. A fresh valid source succeeds. A redirected
REPL sees the runtime decoding failure at `<repl:1>`, then the **same session**
accepts a later valid submission, outputs `RECOVERED`, and exits successfully.
See `input/final-cli-spot.json` and the retained stderr in the receipt directory.

## Named prompt carrier continuation

The later carrier continuation restores that exact named prompt rather than
substituting a direct demanded read. Predecessor Native image
`817585917d8c` passes the existing `--tty` fixture plus actual named Unicode/Tab
regex use, EOF, Ctrl-C and same-session recovery. Its failed-byte pipe journey
also preserves the earlier `<repl:1>` definition excerpt and original `E0300`.
This predecessor is not the final storage-compatibility image: the subsequent
scalar/Scope/capture closure is tracked independently in
[session input carriers](../design/session-input-carriers.md).

Combined Native `7d635955e2ba` subsequently passes that exact existing `--tty`
fixture and the complete named-input storage closure: Unicode/Tab regex use,
EOF, Ctrl-C, earlier-source byte failure, later-submission Number/Bool parse
source/hints, same-session recovery, four Scope alias cases and eight exact
f008 compatibility differentials. Receipts are retained under
`artifacts/benchmarks/latency-continuation/session-input-compatibility/`.

## Completed buffered-line dispatch on the current Native runtime

The later `c3080c857b92…` default dominant-policy profile still spends 106.04M
recording-off instruction reads on its 28,000 lines. `StandardTextInput.ReadLine`
and `Utf8TextInput.ReadLineAsync` account for 4.23M/3.44M exclusive instructions
in their outer async state machines. The reader already returns a completed
ValueTask for buffered lines; the unnecessary work is constructing those outer
state machines and a captured pooled-reader closure on the direct path.

The selected two-file change keeps the same semaphore and turn lifetime:

- A complete buffered UTF-16 line is returned without constructing an async
  state machine. A CR at the buffer boundary retains its old LF lookahead;
  refill, fragmented lines and decoder errors use the existing asynchronous
  loop. Strict decoding, initial BOM handling, Unicode units and buffered
  ReadToEnd state are unchanged.
- Successful admission and a completed reader result are consumed directly.
  Pending admission/read results enter small await helpers. The existing
  `RuntimeTimeline.Attach` lease restores the caller's parent while a pending
  helper retains the read scope in its captured context. Pending reads do not
  leak their span into unrelated subsequent work.
- Only a non-inline arbitrary reader enters the separate pooled-read method.
  Keeping its captured lambda in that method prevents C# from allocating a
  display class for every direct read. This is not a new reader policy or a
  shortcut around synchronization.

The unchanged exact old/new decoder/pipe/source-backed-ValueTask checks pass.
An additional real named-pipe check queues a second reader, cancels only that
admission, and verifies that the first turn remains held, its line is delivered,
the next buffered line remains ordered and the caller's parent span is restored.
An ordinary StringReader control also retains pooled dispatch and ReadToEnd.

### Work, allocation and actual invocation results

Isolated Native executable `5eae927e7636…`, SDK10.0.403/runtime10.0.14, CPU14,
same detached bound programs and independent exact oracles versus `c308…`:

- Dominant-policy whole-process recording-off instructions are
  106,035,614 → 92,533,246 (**−12.73%**).
- A separately measured 28,000-line synchronous MemoryStream host allocates
  2,243,768 → 1,123,728 managed bytes (**−49.9%**). This isolates removal of
  the 40-byte display class per line; it is not peak RSS or a CLI latency claim.
- The first completed-state-machine variant, still containing that closure,
  is retained separately at 96,469,062 instructions. It is not the selected
  source or the final instruction result.

The independent 36-block A/A/B invocation cohort keeps unlike cases separate:

| Actual bound input | Paired CPU / wall | Same-image A/A CPU / wall | Interpretation |
|---|---:|---:|---|
| Dominant policy, 28,000 lines | −2.26% / +0.49% | +0.89% / +1.55% | Short invocation remains near parity; do not reuse the initial −12% screen as a repeatable latency result. |
| Reference policy, 28,000 lines | −8.62% / −2.11% | −0.88% / +0.65% | CPU improvement; smaller wall effect. |
| Standard sensor | −10.26% / −9.73% | +12.73% / +12.39% | Direction positive, but short A/A is variable. |
| Numeric record stream, two header lines | −2.38% / −2.28% | +6.54% / +6.78% | Nonhit/noisy control, not a numerical optimization. |
| Dominant policy, 224,000 actual lines | **−14.43% / −14.94%** | −1.18% / −1.54% | 33/36 CPU and wall pairs faster. |

The long control uses the **same bound program**, eight repetitions of its
original input stream, and an independently evaluated integer policy/checksum
oracle; the original 28,000 oracle is checked before constructing it. It is
not a repeated in-process timing or a subtraction of startup.

The latest integrated executable `df61a2839cd3…` receives a separate 36 balanced
AB/BA control against pre-input `a7915486…` on that exact 224,000-line artifact:
CPU p50 212.923 → 170.222 ms (**−17.01%** paired), wall 225.946 → 179.754 ms
(**−16.44%**), 35/36 pairs faster. Keep this final-image cohort separate from
the isolated comparison above.

### Exact failing, pending and terminal journeys

The isolated and latest integrated Native executables both pass the complete
existing `stdlib_stdio_journey.py --tty`: redirected/source/portable/bound
input, real PTY Unicode/Tab handoff, blocked Ctrl-C and subsequent recovery.
An independently driven open-pipe REPL differential uses the same cwd for both
images and preserves byte-identical stdout and stderr. It observes PREFIX
before sending malformed UTF-8; the concrete DecoderFallback E0300 remains
owned by the earlier `<repl:1>:1:16` read expression, then the same session
returns 42. Split two-/four-byte Unicode, CR held until LF, program EOF and
clean command EOF all pass. Parent-link and read-work counters are unchanged;
unrelated writes never inherit a pending read as their parent.

The exact two-file source/manifest, all distinct sample cohorts, instruction
profiles, fully typed drivers, input/oracle bytes and independent raw PTY/
open-pipe/failure records are under
`artifacts/benchmarks/runtime-residual-20261201/input/`. The integrated records
are in `integrated-acceptance/`, not overwrites of the isolated receipts. The
[independent review](../../artifacts/reviews/completed-input-20261201.md)
records actual native image identities and source hashes.
