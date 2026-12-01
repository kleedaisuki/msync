# Single-match hover lookup

## Remaining request and attribution

The integrated Linux x64 Native AOT reference is `664b81158bde…`.
The realistic editor fixture calls hover on `choose`, a retained typed function
alias. A focused 31-pair root measurement against original `3abf3d05a88b…`
reported +8.51% response latency, approximately 23 microseconds. This is a
small actual request, not the large semantic-token stream optimized earlier.

A separate real SQLite trace of this reference records sixteen hover responses:
first request 277.1 microseconds, repeated request median 207.7 microseconds.
Repeated transport serialization is 14.1 microseconds and transport write
31.3 microseconds. Parent and child medians are inclusive, and the trace includes
observer overhead; subtracting them does not establish an exclusive compiler
attribution. Source and raw trace: `initial-attribution.sqlite` in the evidence
directory below.

## Rejected typed response codec

The first isolated candidate `91257f3ed123…` replaced the hover JSON DOM with an
immutable typed outbound value and a custom `Utf8JsonWriter` converter. It did
not add a cache or change the semantic query. Forty-eight randomized A/A + A/B
blocks show **+21.60% first-hover latency**, versus −2.09% identical-baseline A/A;
repeated hover is −3.03%, against −0.13% A/A. An independent 31-pair realistic
journey reproduces the first-hover increase (+21.58%). Its new owning producer
span observes 327 microseconds on the first request and 34.9 microseconds on
warm requests, but does not isolate custom-converter initialization. Those
observations do not establish which initialization instruction caused the
increase. The candidate is rejected, not shipped as a purported transport win.
The executable, exact source and traces remain under `codec/`, `codec-source/`,
`codec-*.sqlite`; its first comparison retains the original filenames.

## Retained construction

`EditorOccurrences.At` formerly called the general projection with a span
predicate. That projection built a span dictionary, applied semantic overrides,
copied the dictionary for presentation updates, sorted the results, allocated a
result array, and then `At` kept only the narrowest occurrence. The caller needs
one result rather than an ordered collection.

The retained path scans the same lexical candidates and filtered semantic
occurrences, selects that single result, and presents only it. It preserves:

- strict containment (`start <= offset < end`), including empty/out-of-range
  cases;
- semantic replacement of a lexical entry at the same span and last semantic
  value for an equal span;
- shortest span first, then lower start for an equal-length overlap, matching
  the previous sorted projection;
- exact concept signature, description, member, endpoint, Path and Text
  presentation for the selected occurrence.

The general full projection retains its lazy owner and output ordering. Its
now-unused filtering branch disappears; normal full enumeration and point
lookup each have one coherent algorithm. There is no new query cache, index,
epoch, history retention or public query API. Published analysis/revision
ownership and pending request cancellation are unchanged. The retained LSP
response remains the ordinary existing JSON DOM. Its
[hover shape](https://microsoft.github.io/language-server-protocol/specifications/lsp/3.17/specification/#hover),
markdown escaping and optional UTF-16 range remain unchanged.

The owning `lsp.hover` span records document URI/generation/source size, actual
source offset, selected span and count, semantic/keyword/none branch, lookup mode
and current-thread allocation. Failures are recorded at this producer with the
original exception before the existing request error path. This adds no loop
counters or formatting work when recording is disabled.

## Actual Native AOT results

Candidate: `e009768f1ee31c4ac15397d1704436cc8fe0fb53c10f43d16687260632219d2f`.
It is the same detached source as the exact reference with three LSP files and
one compiler editor file changed; `direct-overlay.sha256` and `source/` retain
those inputs. Both run .NET 10.0.403 / Native AOT 10.0.14 on Linux x64.

The first direct-lookup cohort overlapped a shared Roslyn server on the benchmark
CPUs. The identical-baseline first-hover A/A shift is −31.74%; those raw samples
are retained as `direct-comparison.json`, not used to establish a latency win.
The team moved that compiler server to its build CPU, then repeated the same
48 balanced randomized three-arm blocks on CPU 2. Every block opens fresh
independent baseline, identical-baseline A/A and candidate sessions, repeats the
standard-library completion warmup, opens the same realistic typed source,
checks diagnostics, then measures one first hover and 31 identical requests.
Every response is compared exactly across arms.

| Current reference → direct lookup | Baseline / candidate RTT p50 ms | Median paired change | Identical-image A/A | Faster blocks |
|---|---:|---:|---:|---:|
| First typed hover | 0.454 / 0.461 | −0.96% | −1.00% | 25/48 |
| Repeated typed hover | 0.173 / 0.159 | −6.03% | −1.22% | 30/48 |

This confirms a modest repeated-request benefit, not a first-hover win in that
cohort. A separate 31-pair complete realistic editor workflow on CPU 1 gives
**−6.85%** first typed hover versus this same reference; other workflow metrics
are within ±4.4%. A subsequent independent 48-pair workflow against original
`3abf3d05a88b…` reports typed hover **+0.47%**, instead of the prior +8.51%.
Thus the root's reproducible default-cell regression is recovered to parity;
it is not relabeled as a universal hover speedup.

That original-reference workflow initially reports a tiny repeated-token increase
(+8.83%, about eleven microseconds). A targeted 48-block A/A + A/B real-token
repeat, with the same preceding hover and independent token-value equality,
reports first full token +0.35% against +5.95% A/A, and repeated token **−3.79%**
against +1.95% A/A. The initial token increase does not reproduce. These
cohorts are retained separately; their percentages are not added or pooled.

A diagnostic direct-lookup run positively records the new owning span with
first/repeated producer duration 195/48 microseconds and 5,592 warm allocated
bytes, including ordinary JSON response construction. The old reference has no
matching producer span, so this is not a before/after allocation or exclusive
CPU claim. Separate transport serialization and real framed response bytes
remain available in `direct-baseline.sqlite` / `direct-candidate.sqlite`.

## Compatibility receipts

The public occurrence API is unchanged. The focused maintained producer fixture
compares the direct result against complete projected occurrences at every UTF-16
offset of real aliases, objects, concepts, partially written source, invalid
annotation recovery, standard-library calls and astral/CR/LF text. Synthetic
private syntax fixtures discriminate equal-length overlapping starts, nested
shortest spans, zero length and exact boundaries. A real semantic declaration
must override a fake equal-span lexical value. All 867 comparisons pass on both
old and new managed producers; this is a projection contract control, not a
substitute for the Native LSP measurements above.

Native end-to-end checks also pass:

- exact old/new lexical, token, semantic hover, keyword hover and missing-document
  responses; Unicode/CR/LF ranges and owning source-offset telemetry;
- realistic source/typed completion, documentation resolution, repeated tokens,
  shadow/receiver and close/reopen isolation, with source effects absent;
- superseded analysis, pending-hover cancellation, edits/closed documents,
  shutdown with analysis pending, invalid document handling and semantic refresh.

Evidence: `artifacts/benchmarks/editor-hover-20261201/`. Reproduce the dedicated
actual request control with `measure.py --baseline BASELINE --candidate CANDIDATE
--work .temp/hover-control --output artifacts/hover-control.json --blocks 48
--repeats 31` (pin one CPU). The maintained producer selector is
`tests/HirSemanticEditor --occurrence-selection` with its frozen assembly option;
the lexical protocol journey checks both output and new producer telemetry.
