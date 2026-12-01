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
