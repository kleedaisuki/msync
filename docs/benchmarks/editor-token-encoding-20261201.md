# Generation-owned semantic token encoding

## Remaining work in the existing protocol

The checked Linux x64 Native AOT reference is `d6a308e7ba9b…`. The editor
already caches the projected semantic tokens per document generation and uses
one protocol-thread UTF-8 output workspace. Repeated full-token replies still
wrap a cached `JsonElement` in a fresh `JsonArray`. The pinned
[System.Text.Json JsonArray writer](https://github.com/dotnet/runtime/blob/v10.0.14/src/libraries/System.Text.Json/src/System/Text/Json/Nodes/JsonArray.cs)
passes this unmaterialized array to `JsonElement.WriteTo`, which walks and
rewrites the numeric JSON value on each reply. A cached element avoids
recomputing token roles and JSON DOM nodes; it does not make the serialized
value an opaque byte copy.

A separate real 4,000-declaration LSP trace on that reference returns a
167,001-byte number array. Repeated `lsp.semantic_tokens` spans reuse the
projection in 4–14 microseconds, while whole reply serialization takes
2.4–4.4 milliseconds in this diagnostic trace. Pipe writes overlap the Python
client's full JSON decoding and can block for longer. These are recorded phase
attributions, not recording-disabled response latency. Raw database:
`artifacts/benchmarks/editor-raw-tokens-20261201/baseline-attribution.sqlite`.

## Representation and ownership

`ProtocolTokenData` owns one canonical UTF-8 byte array produced by the normal
source-generated `System.Text.Json` integer-array serializer. A document
revision retains that immutable outbound value instead of a parsed JSON
document. Each response wraps it in an independent `JsonValue`, so the mutable
reply DOM retains its existing single-parent rules without copying the data.
Its converter uses the platform's supported
[`WriteRawValue`](https://learn.microsoft.com/en-us/dotnet/api/system.text.json.utf8jsonwriter.writerawvalue?view=net-10.0)
path. Input validation is omitted only for these already writer-produced
integer arrays: source text and inbound JSON are not admitted to this type.
This removes a repeated numeric traversal, not the existing LSP transport.

The full-only client retains just encoded bytes, as before it retained the
encoded document; a delta-capable client still retains current integers and
one prior integer snapshot for its existing prefix/suffix edit algorithm.
Changed deltas use the same canonical outbound representation for their
inserted integer slice. Result IDs, generation ownership, close/reopen,
UTF-16 token ranges, order, and protocol shapes do not change. No new
cross-generation query cache or request lifecycle state is introduced.

The existing semantic-token span records actual encoding build/reuse and
encoded byte count, plus actual delta inserted/removed work. The transport
continues to record exact framed body bytes and serialization allocation.

## Exact Native AOT comparison

The candidate is `bd1c2709b84e364159b3218374f6abddc427332f24815dbef697288880296235`,
produced from the immutable packed-startup source plus exactly three LSP files.
Their hashes and copied source are in `telemetry-and-source.json` and `source/`.
The .NET 10.0.403 / Native AOT 10.0.14 baseline is `d6a308e7ba9b…`.
Linux x64, one CPU (2), telemetry off, actual framed stdio requests and complete
client JSON decoding. Each of 24 randomly ordered balanced three-arm blocks
starts fresh independent baseline, identical-baseline repeat (A/A), and candidate
sessions. All sessions analyze the same document before token timing; the first
full result is measured separately, then 20 identical full requests. Each reply
checks exact token count, complete values and Content-Length; all three arms
have identical values and encoded lengths. The repeated statistic is the median
of each session's 20 requests, compared per block.

| Declarations | First token after analysis, paired RTT | Repeated full token RTT p50 ms | Repeated paired change | Repeated A/A | Faster blocks |
|---|---:|---:|---:|---:|---:|
| 128 | −16.94% | 0.424 → 0.329 | −23.82% | +0.03% | 22/24 |
| 400 | −30.27% | 1.123 → 0.823 | −26.83% | −0.94% | 22/24 |
| 4,000 | −37.03% | 11.351 → 8.011 | −27.61% | −1.80% | 23/24 |

The 4,000-row first-result A/A shift is −10.04%; it is not credited to the
candidate. The raw sample order and every individual request remain in
`comparison.json`. These timings do not include opening/analysis, except for any
ordinary scheduling left between the synchronization hover and first token.
They are not a claim about all editor requests or remote network latency.

A separate six-response 4,000-row diagnostic trace verifies identical framed
byte counts and observes repeated serialization median **2.689 → 0.052 ms**.
The first response's serialization allocation is 516,240 → 171,128 bytes;
both warm serializations allocate zero. This includes the reusable transport
buffer's first capacity growth, not total analysis allocation or peak memory.
The database receipts distinguish generation-owned `encoding=build/reuse` and
carry the same response-parent request IDs. Both sessions report complete with
no exporter error. These observer timings are mechanism evidence and are not
mixed with the telemetry-off latency table.

## Whole editor and compatibility controls

Eleven randomized matched real editor journeys (CPU 1) give flat400 first
semantic tokens **−26.68%** and repeated semantic tokens **−18.99%**. Realistic
small-project repeated tokens improve **−11.00%**; first tokens are +4.50%.
Completion payloads are byte-identical in size and all applied/resolve results
match their independent expected bindings. The original source-effect,
shadow/receiver, invalid-document, and close/reopen isolation checks pass.
Other editor timings are noisy and are not credited to token encoding. In
particular first initialize appeared +13.94% in that suite and +27.32% in a
separate 24-block three-arm control. A balanced independent 64-block AB/BA
fresh-process repeat reports −3.57% initialize, −1.42% Popen-to-ready,
−2.09% complete child CPU and −1.35% launch-to-reap wall. Thus the large
initialize increase does not reproduce. These separate cohorts are preserved,
not pooled or reclassified as token-path speedups.

The 24-block warm completion-resolve control is +5.27%, versus +4.74% A/A;
it does not establish a resolve-path regression or gain. Source parsing,
completion resolution and hover implementations are unchanged.

Focused real user journeys pass:

- UTF-16 lexical projection for astral text and CR/LF boundaries, unfinished
  literals, E0104 excerpts, completion shielding and same-session recovery;
  baseline and candidate observable results are compared exactly.
- Negotiated semantic delta reconstruction after edits, unchanged result,
  skipped generations, unknown result ID, close/reopen and restored version 1;
  exact integers and actual trace body lengths are checked at 16/400 rows.
- Realistic source completion, documentation negotiation/resolve, shared-label
  receivers, source effects absent, shadow isolation and stale resolution.
- Pending hover cancellation, edited/closed documents, shutdown with analysis
  pending, invalid document response and successive semantic refresh.

The maintained lexical journey now requires positive encoded-byte work and both
build/reuse observations. The new outbound value has no inbound reader; only
writer-produced integer arrays enter it. All existing user-facing failure
routes keep their source identities and diagnostics.

Reproduce the Native timing with:

```sh
taskset -c 2 python3 artifacts/benchmarks/editor-raw-tokens-20261201/measure.py \
  --baseline BASELINE --candidate CANDIDATE --blocks 24 --repeats 20 \
  --work .temp/editor-token-repeat --output artifacts/editor-token-repeat.json
```
