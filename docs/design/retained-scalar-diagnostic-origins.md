# Diagnostic origins for retained scalar Text conversions

A function index and HPIR instruction offset identify a location in one
program image. They do not identify a source location after a retained scalar
completion crosses into a later REPL submission with a different function
table. Resolving those old coordinates against the later image can blame the
consumer or access a function index that no longer exists.

The session interns a small immutable `HpirDiagnosticOrigin` containing only
`SourceSpan?`, function name, and instruction. A positive integer identifies
that record for the session object's lifetime. No program, timeline, sink,
guest address or source-text buffer is retained by this table. Equal records
reuse their token. The heap's capture wrapper first checks for a session;
standalone execution returns token zero before inspecting source metadata or
constructing an interning observation.

`TextParseNumber` and `TextParseBool` already have an unused scalar Header.Job
field. It carries the origin token only for these two external Text projections.
Their 40-byte layouts, dependency roots, operation IDs and artifact format stay
unchanged. Host/process jobs and math operations retain their existing uses of
that field. The resolver snapshots the token before a host wait can pump other
guest work; Text blocking and dependency retention use the Text child pointer,
not this token.

At actual demand, the Text context resolves the session origin and invokes the
ordinary canonical Number/Bool parser. The exception and parser span use the
original source range. `parse.origin.function` and `parse.origin.instruction`
name the producer, while the ordinary `function.name` and `instruction` remain
those of the executing consumer. An unknown original source stays unknown
rather than silently acquiring the consumer's source. Token zero preserves the
standalone producer-index behavior. Capturing an origin does not parse Text,
wait for input, or change pending/ready state.

The sink-neutral `hpir.session.diagnostic_origin` phase records producer
context, actual `origin.cache` hit/insert, token and table size. Parser details
retain target, input UTF-16 work, canonical parse path and failure outcome.
E0300, invalid-value text and Number/Bool-specific hints remain canonical.

## Focused acceptance

`tests/HpirPipeline/HpirSessionOriginChecks.cs` executes two different real
CompilerSession programs at O0/O2. The first retains
`io.read_stdin() as Number/Bool` and a later output while input is genuinely
pending. Host handoff completes without parsing the scalar. A later `parsed`
submission observes invalid or EOF-empty Text: both exception and parser
telemetry retain the exact first-program conversion range, distinguish its
producer from the actual consumer, and allow a subsequent valid submission.
`read_stdin` is nonnullable; direct `read_line() as Number` is correctly rejected
by the existing frontend's nullable conversion contract.

`HpirSessionOriginTableChecks` additionally covers canonical Null errors and
hints, removal of the old producer function index from the later program,
unknown original source, positive-token deduplication and cache telemetry, and
the standalone no-op. The independent physical/x64 Bool projection, retained
Input lifecycle, registry address reuse and scalar dependency tests pass in
the same isolated host. Receipts and exact assembly hashes are under
`artifacts/benchmarks/cache-continuation/input/retained-origin-*`; build setup
and logs are in `.temp/session-origins/`. This acceptance is diagnostic and
semantic evidence, not an end-to-end speedup claim.
