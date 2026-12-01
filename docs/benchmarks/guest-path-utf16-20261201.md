# Guest UTF-16 lexical Path projection

2026-12-01 · Linux x64 Native AOT / .NET 10.0.403. This work addresses the
remaining Unicode path-manifest cost identified in
[current bottlenecks](current-bottlenecks-44068d73.md), without changing the
Path ABI or endpoint/resource contracts.

## Native-family follow-up: pure Path capture

The fresh [eleven-value-family screen](guest-jit-acceptance.md#current-6ba-native-family-screen)
on Native AOT `6ba068bec4ec…` found Path construction to be its largest remaining
host boundary. The unchanged 32,768-iteration bound fixture executes six
`path.FromText` calls, two joins and two component projections per iteration.
It records 326,789 machine entries; this is a measured property of this fixture,
not an assertion that Path dominates every application.

`FromText` and `FromLiteral` now publish the existing complete 48-byte record
directly in default x64 code. Raw Text, bound directory and home pointers come
from the existing literal bank; no new cache, string representation or allocator
is introduced. Source operands and anchor pointers are read before any aliased
output is modified. `HpirLiteralBank.DirectoryIndex` owns the anchor-bank layout.
When a program imports a working-directory change, `FromText` remains with the
canonical directory-authority owner, mirroring the executor's existing authority
activation rule. `FromLiteral` always retains its distinct bound-origin meaning.
Join and allocation-bearing component operations remain unchanged.

| Exact same 32,768-iteration image | 6ba control | Capture selection |
| --- | ---: | ---: |
| Logical instructions | 6,439,009 | 6,439,009 |
| Machine entries | 326,789 | 131,375 |
| Successful inline captures | 0 | 195,414 |
| Guest heap objects | 131,084 | 131,084 |
| Collections | 23 | 23 |
| Component projections / host joins | 65,536 / 65,536 | 65,536 / 65,536 |

All 352 source-attributed instruction/edge/call/import flow rows match exactly.
This removes a dispatch boundary, not allocations: `FromText` already produced a
plain value without allocating. `path.capture_sites` and
`path.authority_fallback_sites` record actual emitter decisions; existing runtime
native sites report the successful inline calls and original source context.

Two isolated Runtime source snapshots differ only in this selection and its
telemetry; both CLI lanes load the same Core DLL and execute the same bound bytes.
Nine alternating CPU-9 managed process pairs, one warmup per lane, recording off,
default `auto`, independently check scalar-count output for both Unicode and
ASCII path alternatives:

| Iterations | Control child CPU p50 | Candidate child CPU p50 | Paired CPU change |
| --- | ---: | ---: | ---: |
| 8,192 | 391.59 ms | 358.59 ms | −7.15% |
| 32,768 | 534.04 ms | 478.34 ms | −12.52% |
| 100,000 | 942.81 ms | 726.69 ms | −24.53% |

These are managed causal comparisons, not Native AOT release timing.

The exact integrated Native AOT follow-up compares `6ba068bec4ec…` with
`4a7c38e0418e27cf096afe8948038def6045628ac6f660a33cbd287a3c55fc9b`.
Eleven alternating CPU-9 process pairs, one warmup per lane, recording off and
the same bound artifact/oracle give:

| Iterations | Control child CPU p50 | Candidate child CPU p50 | Paired CPU change |
| --- | ---: | ---: | ---: |
| 8,192 | 48.10 ms | 32.94 ms | −33.28% |
| 32,768 | 115.18 ms | 89.76 ms | −23.71% |
| 100,000 | 308.51 ms | 215.46 ms | −29.71% |
| 1,000,000 | 2818.49 ms | 1853.36 ms | −32.64% |

The final native profile independently reproduces all 352 logical flow rows,
the 131,375 machine entries, 131,084 heap objects and 23 collections above.
The image includes other team changes; the managed same-source counterfactual
isolates capture selection rather than attributing every integrated change to it.

The actual 65,000-line application manifest is a separate, less construction-heavy
control: it performs one capture and three component projections per input line.
The same native pair, frozen standard input, independent six-line output oracle,
and eleven alternating pairs give:

| Manifest distribution | Control CPU p50 | Candidate CPU p50 | Paired CPU change |
| --- | ---: | ---: | ---: |
| Reference | 179.55 ms | 177.37 ms | −0.12% |
| Unicode-heavy | 197.82 ms | 184.99 ms | −3.88% |

The reference distribution is flat, not a significant improvement. Its separate
profile confirms 63,121 successful inline captures among 65,000 calls and machine
entries 386,841 → 323,720; allocation-bearing component publication and text work
remain. The construction-loop speedup is therefore not presented as a universal
Path/application speedup. The broad controls include ordinary process startup,
input delivery and complete guest execution; their profile timings are not used
as latency samples.

Raw coverage, profiles, source-independent oracles, paired samples and hashes
are retained under `artifacts/benchmarks/native-object-coverage-20261201/`.

Focused acceptance initializes every output byte with poison, aliases the input
String slot with the output record, includes a Type cell before the anchor bank,
and checks complete record fields, nonempty shared anchors and exact selected /
authority-fallback counts. Full Path source/portable/bound journeys pass O0–O3,
including actual transfer failures and source diagnostics. Forced-x64 directory
authority checks pass standalone, detached execution, cooperative child changes,
and real REPL submissions with old Path values, failed directory changes and
subsequent recovery.
The final native CLI also selects capture before a genuine invalid Path-to-Number
conversion. Exit status 1, `E0300`, original source range 37..61 and complete stderr
match the control byte for byte; the same bound program subsequently prints 42
on valid input.

## Representation and ownership

A guest Path remains the existing 48-byte record: endpoint kind/qualification,
Raw Text, captured directory/home, optional native spelling, and endpoint
address. HPIR wire 8 is unchanged. Filename/stem/extension and lexical predicates
now parse the original guest UTF-16 spans directly. They no longer stringify
Raw/spelling/endpoint into managed `NativePath` inputs, create managed component
strings, then copy those results back into the guest.

`NativePathView` contains only a borrowed character span and lexical grammar
state. The host `NativePath` helper uses that same root/component parser rather
than maintaining a second implementation. The endpoint policy remains outside
the parser: local paths use Windows grammar only on Windows; SSH/WSL remain
POSIX even on a Windows host. Raw spelling, Unicode code units, trailing
separators, dotfiles, drive-relative roots and UNC roots retain their established
meaning. No pathname existence checks, normalization, authentication or quotas
were added to lexical operations.

A projected Path retains its endpoint and captured directory/home. Only an
unqualified Windows local Path projects its optional native spelling, and that
spelling is omitted when equal to the projected Raw value. Explicitly empty
native components remain valid when they differ from nonempty Raw components.
Raw and native text still publish together in one guest allocation/safepoint.
Their source spans are protected by the producer's existing borrowed-root maps;
heap storage is nonmoving, and no partly initialized result reaches a caller.
Unchanged text reuses the existing guest pointer.

This is **zero managed string materialization for component projection**, not
zero guest allocation: results remain ordinary length-prefixed guest Text, so
String conversion, comparison, aliases, tracing and wire contracts are unchanged.
Canonicalization, directory authority changes, qualification and actual resource
operations retain their explicit context/host boundaries. Other lexical
transformations continue through their existing implementation.

The implementation uses the platform's [span-based character search](https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/builtin-types/string-operations),
not a locale-dependent parser or a second string representation. The established
[C++ decomposition contract](https://www.eel.is/c%2B%2Bdraft/fs.path.decompose)
remains the semantic reference, including empty filenames after a separator and
leading-dot filenames without an extension.

Alternative string structures such as [ropes](https://www.cs.tufts.edu/comp/150FP/archive/hans-boehm/ropes.pdf)
make different representation and sharing trade-offs. They address a broader
string workload than the redundant boundary copies measured here. Keeping a
borrowed view only while parsing, then publishing the existing flat guest
result, targets this cost without changing guest string consumers or ownership.

## Actual execution work

A separate integrated Native AOT instruction-level census replays the original
65,000-line standard-scale Unicode fixture at seed 17. It verifies the frozen
independent stdout and records:

| Actual work | Count |
| --- | ---: |
| Guest component projections | 195,000 |
| Projection input UTF-16 units | 7,376,745 |
| Projection result UTF-16 units | 2,477,202 |
| Host lexical operations | 0 |
| Published ordinary guest Text values | 195,000 |

Function census additionally retains predicate input/result counts, raw/native
spelling decisions, publication units and pointer reuse. Existing `vm.native`
sites preserve the actual operation, function and source identity/range. No
per-call telemetry dictionary or stopwatch is created when recording is off.

## Isolated Path counterfactual

Two current-runtime source snapshots differ only in four Path files restored to
`44068d73` for the control. Numerical, GC, input and machine-code work are matched.
Both execute the exact same bound artifact/stdin and independently verify stdout.
The probe uses eager x64 guest code in a managed .NET host with tiered compilation
disabled, CPU 5, five alternating process pairs, three warmups and nine measured
fresh invocations per process. Artifact decoding, process startup and fixture
setup are excluded; VM setup, actual execution and cleanup are included.

| Metric | Control | Direct guest projection |
| --- | ---: | ---: |
| Managed allocation / invocation | 68,692,048B | 39,479,880B |
| Allocation change | — | **−42.53%, removing 29,212,168B** |
| Process-median body wall p50 | 694.80ms | 629.13ms |
| Median paired wall change | — | −2.31% |

The allocation reduction is repeatable across all five pairs. Timing varied
materially across process windows; these managed observations establish the
representation/traffic mechanism, not a Native AOT production-speedup claim.

## Integrated Native AOT user latency

Previous image `artifacts/benchmarks/deep-optimization/candidate/msync` versus
`artifacts/benchmarks/mature-jit/candidate/msync`, the same frozen `.mexe`, stdin
and oracle. CPU 5, one warmup, eleven alternating pairs per explicitly matched
`MSYNC_JIT` policy. Every invocation requires zero exit status, empty stderr and
byte-exact stdout. Timer includes fresh CLI startup, load, execution and exit;
recording is disabled. CPU is child user+system time. Percentages are medians of
paired ratios, not ratios of the two absolute medians.

| Policy | Wall p50 ms, previous→integrated | Paired wall change | CPU p50 ms, previous→integrated | Paired CPU change |
| --- | ---: | ---: | ---: | ---: |
| `off` | 421.53→393.52 | −10.92% | 400.04→369.46 | −8.43% |
| `auto` | 275.61→223.64 | **−16.94%** | 264.61→213.37 | **−19.29%** |

These are integrated-image comparisons: other runtime changes also exist in the
candidate, so the complete native gain is not attributed solely to Path.
The off lane also improves without guest JIT execution; it does not isolate
Path from other integrated runtime/startup changes and is not a request to
disable native code in normal operation.

## User journeys and diagnostics

The current HPIR `path-test` passes O0–O3 through portable and bound encoding and
both physical engines. Expanded dynamic-input cases include local/SSH/WSL paths,
dotfiles, repeated/trailing separators, drive-relative/UNC spellings,
backslashes, supplementary/combining Unicode, embedded NUL lexical data and a
filename longer than 65,536 UTF-16 code units. They compare independent expected components and matching
predicates, preserve nullable/union behavior, and assert actual projection work.
Large-component cases exercise ordinary guest allocation pressure while earlier
results remain live. Existing transfer cases retain captured bound-directory behavior,
actual copy failures and precise source attribution.
An additional component-return journey changes directory after the guest call,
writes through the saved filename into the original bound directory, and
canonicalizes a projected `~` using its originally captured home anchor.

A real integrated CLI failure projects the stem of a qualified SSH Path and
then attempts an invalid Number cast. It exits 1 with stable `E0300`, names
`ssh://lexical-only.invalid @ not-number`, and highlights the exact source
conversion at line 3:1. After changing that same source conversion to String
output, the CLI exits 0, prints `not-number`, and records successful completion.
The failure/recovery traces retain `runtime` and `run` error→ok outcomes with
complete recording. The lexical call performs no SSH authentication or session.

## Receipts

`artifacts/benchmarks/mature-jit/path/` contains all native/managed samples,
image/artifact hashes, native census, failing/recovered source, stderr/excerpts,
telemetry outcomes, focused journey log and probe/implementation source snapshots.
The development probe snapshots retain their original `.temp/path-perf` context;
they are evidence, not product dependencies. Recorded children RSS high-water
marks are explicitly cumulative, not per-command memory measurements, and are
not used for a memory-performance claim.
