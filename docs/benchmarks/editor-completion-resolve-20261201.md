# Completion resolve: retain the parsed input and select the winning contexts

## Boundary and construction

The exact integrated reference is Linux x64 Native AOT
`c3080c857b922e7e97aad6269a69118a6937ef57d3ad6e41bda55f717027ced4`.
The retained candidate is
`98fd40110dbcbbfe355e868d89f2e986695bbd5e8925890a37fdd4544ca4a5b6`.
Only four production files differ; their exact inputs and SHA-256 receipts are
under `artifacts/benchmarks/editor-resolve-20261201/source/` and `source.sha256`.
The executable is retained in `selection/msync` in that evidence directory.
Neither the runtime, semantic observation producer, optimizer nor host startup
bridge is changed by this experiment.

Two independently measured changes remove work rather than introduce caches:

1. `ResolveCompletion` previously turned the already parsed request element into
   a UTF-16 string with `GetRawText`, then parsed it again to obtain an editable
   object. It now creates the object from `parameters.Clone()`. The clone owns
   its document independently of the input PDU; unknown client properties and
   their nested values remain intact. The original conversion remains only for
   malformed non-object parameters, preserving their established exception
   messages and JSON-RPC `-32602` outcome.
2. `EditorSemanticIndex.ContextsAt` previously materialized every containing
   visibility, scanned for the smallest owner, scanned for the latest point,
   allocated a selected array and potentially filtered/allocated it again for
   concrete observations. A single scan now retains only the current winning
   cohort: smallest containing owner, latest point within that owner, concrete
   observations preferred only within that pair. Equal winners retain their
   original order. End inclusion, source offset and incomplete-source behavior
   are unchanged. `At`, `ConceptsAt` and `Resolve` share this existing private
   query; their public APIs and generation ownership remain unchanged.

The .NET implementation directly supports the first boundary:
[`JsonObject.Create`](https://github.com/dotnet/runtime/blob/v10.0.0/src/libraries/System.Text.Json/src/System/Text/Json/Nodes/JsonObject.cs)
stores the supplied element without cloning it, so supplying an independently
owned clone is intentional. This is reuse of the platform's parsed structure,
not an alternate parser. Research on
[structural JSON parsing](https://arxiv.org/abs/1902.08318) also distinguishes
structural indexing from later value materialization; here both the validated
bytes and structure already exist, making a second parser unnecessary. That
research does not predict these small-request RTT results; the measurements
below establish them.

## Native measurement

All timings use actual framed stdio JSON-RPC, telemetry disabled, .NET SDK
10.0.403 / Native AOT 10.0.14. Measurement is pinned to CPU 1. Builds use other
CPUs and the shared Roslyn server was moved to CPUs 4–5 before measurement.
`measure.py` runs 48 balanced randomized three-arm blocks: reference, identical
reference A/A, candidate. Every arm initializes a fresh server, resolves a
standard-library function, waits for the fixture's real diagnostics, requests
completion, then resolves the selected item once and 31 more times. Both the
realistic typed project and 400-binding flat document are measured. Every
completion, resolved object and initialization response is compared exactly
across arms. Reported changes are medians of paired ratios, not ratios of p50s.

| c308 → retained candidate | Reference / candidate RTT p50 ms | Paired change | A/A change | Faster blocks |
| --- | ---: | ---: | ---: | ---: |
| Realistic first ordinary resolve | 0.314 / 0.266 | −10.08% | −2.79% | 37/48 |
| Realistic repeated resolve | 0.161 / 0.144 | −8.11% | +1.63% | 35/48 |
| Flat400 first resolve | 0.544 / 0.419 | −23.69% | +5.06% | 42/48 |
| Flat400 repeated resolve | 0.286 / 0.173 | −38.90% | +3.74% | 47/48 |

The clone-only image `cc26d75d0387…` is retained in `clone/` rather than silently
replaced. Its 48-block repeated gains are modest (realistic −3.77% against
−1.28% A/A, flat −3.99% against −2.20% A/A); an independent complete 31-pair role
shows approximately neutral selected resolve. Therefore the JSON change alone
is not presented as a major editor optimization.

The selector has an independent 24-block counterfactual against that immutable
clone-only executable: flat repeated resolve improves **39.01%**, against
−0.72% A/A, winning 23/24 blocks; first flat resolve improves 13.54%. The small
realistic fixture is approximately neutral in this additional cohort. The
strongest isolated claim is elimination of repeated scope-selection work in
the larger document, not a universal improvement in every request.

Independent complete editor roles (31 pairs, `selection-editor31.json`) show
realistic selected resolve −14.28%, flat selected resolve −8.09%, and typed hover
−0.71%. One flat completion-after-edit-burst cell initially reports +8.24%; a
separate 48-pair rerun reports −3.91%, with whole burst −2.31%, so that increase
does not reproduce. Tiny repeated-token cells vary between runs; no token
optimization is attributed to this change. Initialization is not changed here:
the fixed capabilities template is parsed once per server, not once per request.

## Attribution with matched diagnostics

The new owning `lsp.completion.resolve` span is a child of the actual request.
It records document URI/generation/source size and source offset, owned-element
copy, semantic/builtin lookup, foreign/stale/not-found/documented outcomes,
copy/lookup/render durations, documentation length and current-thread allocation.
Errors are recorded at this producer with the original exception before the
unchanged JSON-RPC error path. Recording-off does not take phase timestamps,
format attributes, count per-loop work or allocate observation state.

The original c308 trace has no producer span; its inclusive request/transport
medians must not be subtracted to manufacture an exclusive semantic cost.
Instead both clone-only and selector candidates have identical instrumentation:

| Repeated ordinary resolve, same diagnostics | Clone-only | Selector |
| --- | ---: | ---: |
| Realistic semantic lookup | 33.3 µs | 20.4 µs |
| Realistic owning allocation | 6,560 B | 5,936 B |
| Flat400 semantic lookup | 141.1 µs | 50.3 µs |
| Flat400 owning allocation | 12,216 B | 5,288 B |

These are observed producer samples, not recording-off RTTs or exclusive CPU
profiles. The owning allocation includes instrumentation itself in both arms.
The flat copy is 0.6/0.5 µs and render 4.2/3.0 µs: repeated semantic lookup, not
another outbound codec, is the useful optimization target in this fixture.
The selector does not emit current request counters into the old analysis
owner's captured trace or add public counter APIs merely for measurement.

## Contracts and reproduction

- `ContextSelectionChecks` compares the original selection expression with the
  candidate by **object identity and order** at every UTF-16 offset in real
  aliases, objects, generics, incomplete/error recovery, standard-library,
  astral/CR/LF and 400-binding sources. Synthetic contexts exercise owner/point
  precedence, concrete ties, zero-length and included ends, and empty input.
  All 8,259 comparisons pass; the test uses frozen candidate assemblies.
- `contracts.py` verifies actual native resolved output, nested unknown client
  metadata, Unicode, documentation replacement, foreign data, missing labels,
  stale generations, close/reopen, fresh recovery and the original malformed
  generation/offset/non-object error codes and messages. Producer parent,
  outcomes and four error observations are checked in SQLite.
- `lsp_lexical_projection.py` compares the retained native executable directly
  with original `3abf3d05a88b…`, and with c308 after adding the maintained resolve
  telemetry contract. Unicode ranges, shielded incomplete literals, revision
  reuse and recovery pass unchanged.
- `lsp_analysis_journey.py` exercises pending requests, cancellation, edits,
  close/shutdown, error recovery and successive semantic refreshes natively.

Example commands, with `BASE` the c308 executable and `NEW` the retained image:

```sh
taskset -c 1 python3 artifacts/benchmarks/editor-resolve-20261201/measure.py \
  --baseline "$BASE" --candidate "$NEW" --blocks 48 \
  --work .temp/resolve-cohort --output .temp/resolve-cohort.json
taskset -c 1 python3 artifacts/benchmarks/editor-resolve-20261201/contracts.py \
  --baseline "$BASE" --candidate "$NEW" \
  --work .temp/resolve-contracts --output .temp/resolve-contracts.json
```

The evidence directory retains all arm hashes, observations and SQLite traces,
the clone-only and selector images, both Native publication logs, complete role
reruns and compatibility receipts. Python infrastructure passes Ruff and strict
mypy. No additional cache, document history or mutable query index is retained.

## Completion on one receiver in a populated file (2026-12-07)

A member request selects a receiver from a revision, but used to run a second
query to describe *every* visible binding, recursively rendering its fields.
The client only reads the receiver's members for a normal lexical member
request. The producer now retains a revision-local, synchronized lazy lexical
list for such contexts. Callers that subsequently ask for bindings still see
the same contents. This is query selection, not a cache shared between offsets
or generations. It matches the distinction between changed inputs and demanded
outputs in [Adapton](https://matthewhammer.org/adapton/).

The probe ends a document with `setting_0::` after 256 or 400 object-binding
declarations, each with a Boolean and a numeric field. Its LSP requests check the
two labels and compare every returned JSON field between executables; comparison
orders items by label because the reference's response order varies across
fresh processes. Each of 13 randomized paired blocks starts fresh servers.
The warm statistic compares within-block median request round trips. Open
through the first response includes parsing, analysis and LSP overhead.

| Measurement | Control | Candidate | Median paired speedup |
|---|---:|---:|---:|
| 256 roots: warm LSP round trip | 1.889 ms | 0.154 ms | 12.31× |
| 256 roots: open to first result | 57.52 ms | 50.98 ms | 1.03× |
| 400 roots: warm LSP round trip | 3.132 ms | 0.207 ms | 17.20× |
| 400 roots: open to first result | 121.83 ms | 118.62 ms | 1.03× |

Linux x64 .NET 11 Native AOT: control `8bb3bea01f19…`, preliminary integrated
candidate `0d419698848f…`, CPU 5, telemetry and config off; other build work
was active. The 256 and 400 root tests used 12 and 16 repeated queries per
session respectively. They measure a member access shape, not population
frequency or ordinary global completion performance.

A separate managed component used exactly the same 256 bindings, a single
unchanged analyzed revision, .NET 11 tiering disabled, CPU 4 and 51 repeated
context queries after three warm-ups. Median query elapsed time fell from
1.0641 to 0.0024 ms, and thread-local allocated bytes from 582,352 to 3,408.
Only the component omits JSON-RPC and the frontend. The much smaller wire
gain and first-response gain illustrate their distinct denominators.

The final worktree also requests summaries, rather than descendant trees,
for the LSP's plain lexical completion items. The full public editor context,
terminal descriptions, receiver member queries, paths and constraint handling
continue to supply their existing contracts. Single-visibility queries consume
their existing binding and value IDs directly, bypassing a multi-specialization
intersection. A colored terminal prepares its flattened semantic bindings for the first
visible keystroke. A colorless terminal uses context-driven completion on Tab
and leaves the display projection dormant unless explicitly needed. A new accepted submission
or reconciliation starts a new display scope. Colored typing and the complete
paste→render→submit journey are separate controls from Enter→prompt.

Reproduce the wire pairs with
`tests/Performance/HirEditor/receiver_completion.py --baseline CONTROL --candidate CANDIDATE --rows 256 --output REPORT`.
For the component, run the frozen-assembly HirEditor executable as
`msync-hir-editor 256 51 --receiver`. Raw artifacts and hashes are under
`artifacts/benchmarks/editor-receiver-20261207/`.

### Integrated comparison and terminal attribution

The integrated `e43040389ed4…` image and the same clean Native AOT control
ran nine more randomized pairs per document size (16 requests per process).
For 16 roots the ordinary warm member round trip measured 0.360 → 0.174 ms
(1.89× paired). For 400 roots the same request measured 6.224 → 0.178 ms
(37.48× paired); open to first result was 1.00× paired. The 400-root
control times in this cohort are higher than in the initial screen. Do not
pool these cohorts or extrapolate 37.48× to open, typing or all completions.
Negotiated/unnegotiated completion responses, same-label receiver isolation,
stale revision handling and source-effect isolation all passed the actual
LSP response journey on this image.

Three matched sessions per presentation mode each passed 96 consecutive
numbered results in a growing REPL. Each measurement includes the paste,
visible rendering, Enter, result and next prompt. Uncolored sessions measured
1.28× (median within-pair wall ratio over session medians); colored sessions
on this image measured 0.95×. The latter exposed a shift from prompt creation
onto the next visible keystroke (0.27× render-only). The final source restores
eager binding description for colored highlighting, while the uncolored
prompt only requests these bindings when it actually uses them. In a separate
two-command PTY trace with color disabled, descriptions/flatten passes
changed from three each to zero; all three submissions, including the shell
prelude, still executed. Counts are actual trace events rather than estimated
work. The corrected qualified-completion test independently passes both
images, using the current connection-first operator grammar, a real retained
Connection alias, and the file-scope `$pwd` Connection (the interactive
prelude's `pwd` binding is a function).

### Final revision B

Matched Native AOT image `343b650ed876…` was evaluated against the same
`8bb3bea01f19…` control on CPU 11. Each randomized block added a fresh
identical control process. With 400 roots the median paired warm
JSON-RPC speedup was **21.84×** (A/A 0.998×; 13 blocks, 16 repeats per
process; arm p50s 2.868 and 0.152 ms). Open through first result was 0.96×.
With 16 roots the warm ratio was **2.23×** (A/A 1.058×; nine blocks,
12 repeats; 0.331 and 0.151 ms); open through first result was 1.10×.
Every reply's labels, descriptions, kinds and insertion edits matched the
control. See `revision-b-{16,400}-aa.json`. These ratios include the
language server and JSON-RPC, rather than only the isolated semantic query.

On CPU 7, three paired 96-submission growing PTY sessions per presentation
mode reached every expected integer with the same setup and source. Median
paired paste-to-verified-result-and-next-prompt speedup was **1.47×** for
NO_COLOR (1.35, 1.55, 1.47) and **1.02×** for default colored mode (0.99,
1.02, 1.04). Colored paste-to-visible-render alone was 1.01×. Unlike the
intermediate image, the added first-keystroke cost did not reproduce. These
are interactive fixtures, not a 20× result for the full editor or REPL.
Use `recheck-*.json` for render/submit samples; `revision-b-lsp.json` and
`revision-b-qualified-terminal.json` capture the separate functional gates.
