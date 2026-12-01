# Lexical semantic contexts for editing incomplete source

## Shared lexical and request ownership (v0.9)

The compiler lexer now emits `EditorLexemes`: exact UTF-16 spans for tokens,
comments and incomplete literals. REPL highlighting, literal/call hints, path
completion shielding and LSP semantic tokens consume this stream instead of
maintaining separate string/comment/regular-expression recognizers. Presentation
still owns colors, semantic-role overrides and contextual path editing; the lexer
does not guess filesystem or endpoint state. Literal completion remains explicit
at EOF, including doubled quotes and named regex groups.

Completion and artifact inspection share one pending-request table and completion
event. The protocol thread alone removes requests and publishes replies; workers
own their cancellation source until their terminal event (or a failed enqueue).
Cancellation removes publication rights immediately, so a late worker cannot
reply twice. Source completion additionally checks its original document
generation; artifact inspection retains its own error code and cancellation
message and never prepares or executes the artifact. There is no second feature-
specific lifecycle cache.

The first reduction batch removed 218 CLI code lines (cloc 6,060 to 5,842), before
accounting for the compiler's small shared lexical API. This is not the project's
30% acceptance result. The frozen CLI batch passes actual applied completion and
REPL results, negotiated LSP responses, HIR editor metadata, edit/cancel/close/
shutdown lifecycles, and source-free artifact inspection/recovery. Its receipt is
`artifacts/validation/cli-code-reduction-v090/acceptance-final.json`; the compile-coherent runtime
checkpoint used there is not a claim that the separate backend deletion is done.

## One partial result transfer

Editor drafts now consume the analyzer's existing `ProjectReturn` transfer through
`ProjectBoundResult`. The editor's `BoundExpression`, `BoundReturn`, branch join,
and separate draft Path/Connection/member interpreters are removed. The remaining
`BoundValue` map resolves lexical declaration identities and immutable initializers;
it does not implement another opcode evaluator. Final editor views still contain
immutable values/type tables/binding maps, never a live analyzer or context.

An observation query supplies lexical bindings but no executable-output capability.
Its exact field declaration origins, namespace roles, literal and Path/Connection
payloads belong to that query and bypass the type-summary cache. Ordinary return-
shape queries retain their existing cache and checker behavior. Cache keys omit
runtime literal contents: putting actual Path/String payloads into those entries
would reuse one caller's value for another. Unavailable type witnesses remain the
written symbolic type in partial observations; no artificial invocation, Any
replacement, exception swallowing, or source function publication is involved.
Branches use the canonical semantic join with exact declaration identities. The
same transfer also fixes the old draft fallback's lost fields after explicit
`return` from a factory.

The first wrapper-only experiment preserved a returned Number field's completion
but lost its definition, and was rejected. The finished transfer passes 21 bound-
result controls (including let-lambda/aliased/scoped factories), 17 origin/role,
8 declaration metadata, 38 revision and 46 negative-diagnostic contracts; an
independent existing driver also passes 8,411 source/detached-artifact O0/O2
execution checks. Real LSP completion/apply/REPL, HIR metadata and document
edit/cancel/close/shutdown journeys pass with unchanged frozen inputs/payloads.
The batch removes 73 code lines, including all new shared APIs, relative to the
pre-editor-transfer compiler (the earlier compiler -97 batch is not credited
again). Evidence and a reversible source diff are in
`artifacts/validation/editor-partial-transfer-v090/acceptance.json`.

A follow-up probe caught excessive work rather than accepting a regression:
Freeze no longer projects private foreign-body declarations that no published
visibility/import/reference needs. Retained definitions and builtin catalog
members are eagerly frozen into immutable values/source maps. Scope projection
reuses declaration flow facts; literals and reads share the canonical fact
constructors instead of allocating a projector and its dictionaries/delegates
per leaf. Only observation joins construct provenance payloads; cached fact
joins retain their former type-only behavior.

A managed causal probe uses identical dependency sources/options and the exact
pre-transfer compiler, one pinned CPU, disabled tiered compilation and four
balanced process pairs (11 post-warmup analyses per case). Median milliseconds:
uncalled draft 0.403 → 0.451, Containers 9.165 → 8.795, Path 0.131 → 0.167.
This eliminated the initial stable +16.8% Containers regression; the remaining
small cases differ by 36–48 microseconds. These are diagnostic frontend timings,
not native-AOT end-to-end acceptance, whole-backend acceptance, or the project's
30% reduction result.

## 0.8.6 document revision ownership

Each open document owns an analysis session. The protocol thread coalesces
pending versions and cancels superseded work; only the analysis worker mutates
the session. A result is immutable, and the generation check still governs
publication. Closing and reopening the same URI creates a new session, even if
the version restarts. Cancellation is checked in lexical/binding work and at
semantic observation boundaries, not just before publication.

The retained state has two deliberately different reuse boundaries:

* A cosmetic revision with identical complete statement bytes and token
  meanings reuses the inferred model and rebases its source ranges. Whitespace
  in a bare Path, source strings and documentation comments is not discarded.
  Source/definition views use the current document, including UTF-16 offsets.
* A semantic edit can keep one unchanged, independently analyzed lexical
  prefix. A suffix borrows its frozen facts and formal specializations in a
  transactional arena, and publishes only an immutable projection. It cannot
  change any earlier binding or contaminate the retained arena on cancellation.
  The admission is restricted to mutation-free source without named
  singleton/standard-module dependencies; a prefix that inspects the whole
  invocation graph, or a suffix requiring a new earlier-template instance,
  instead uses complete current-document analysis. The write/points-to analysis
  still sees the prefix's bound initializers during an admitted suffix.

### Reuse the opening analysis as an append checkpoint (2026-11-30)

The flat400 default editor journey opens 400 declarations, then appends a small
declaration burst. Its old first append rebuilt and reanalyzed all 400 unchanged
declarations to construct `EditorPrefix`, immediately after the opening analysis
had already done that work. A separate Native AOT diagnostics recording found
`editor.prefix.build` at 63.09 ms; its opening semantic analysis was 32.65 ms.
Those instrumented phase costs identify duplicated work, not telemetry-off
latency estimates.

An eligible full document analysis now retains its existing bound arena,
detached final facts and completed specialization cache as a document-owned
checkpoint seed. The first append can reuse it when every preceding statement
and all trivia before the lexical cut are unchanged. Only trailing trivia is
excluded from the cut; the joined public projection delegates positions at or
after that cut to the new suffix and rebases definition source text to the
current document. Other body edits retain the existing shorter-prefix rebuild.
Mutation, named singleton/native/standard dependencies, whole-invocation-graph
inspection, escaping returns/writes and a new earlier-template specialization
keep their existing rejection rules. Suffix HIR and specialization additions
remain transactional. No mutable arena or fact context escapes the document
worker through the public `EditorAnalysis` result.

This retains the latest eligible document arena in addition to the one accepted
lexical prefix, not an edit history or a global cache. `editor.prefix.capture`
records actual snapshot cost, retained node/location/template counts and
specific rejection causes. Build observations distinguish
`prefix.reused_revision` from `prefix.rebuilt_revision`; suffix observations
record statement counts and dependency/new-specialization rejection causes.

The managed causal LSP comparison keeps the current CLI and BCL identical and
replaces only `Msync.Compiler.dll` with frozen HEAD or current code. CPU 12,
`DOTNET_TieredCompilation=0`, seven seeded randomized pairs, fresh processes,
the unchanged 400-row/16-edit journey and exact token/completion payload checks:
whole-burst p50 708.83 -> 582.76 ms, median paired change -29.04%, six of seven
pairs faster. Cold open instead changed by +6.83% paired; cold JIT execution of
the new capture path is part of that control. This is attribution, not a Native
AOT claim or an additional vote in the complete-suite score. Raw observations
and frozen compiler hashes:
`artifacts/benchmarks/head-optimization/editor-prefix/managed-ablation.json`.
The seven-pair realistic standard-library cold-completion control changed by
-0.16% paired (3321.52 -> 3214.65 ms p50); it does not enter the admitted
checkpoint route. Reproduce the component ablation by staging identical managed
CLI directories, replacing only the baseline `Msync.Compiler.dll` from frozen
HEAD, and running `tests/Performance/editor_latency.py --baseline BEFORE
--candidate AFTER --case flat400 --case realistic --samples 7 --seed 127`
with `DOTNET_TieredCompilation=0` and CPU 12 affinity. The current compiler arm also includes the
concurrent callable-domain cache change, so the complete native matrix remains
the acceptance evidence for the combined product.

The real LSP failure journey appends a Bool-annotated binding of a Number field
after a retained Object declaration and CRLF/comment trivia. Version 2 publishes
E0203 at the current URI, line 2, characters 4-10, preserving the Bool/Number
cause. Version 3 clears diagnostics and recovers a Number hover. The lossless
SQLite session retains E0203 and `prefix.reused_revision=1`:
`artifacts/benchmarks/head-optimization/editor-prefix/lsp-failure-recovery.sqlite`,
with checked source/response receipt alongside it as `lsp-failure-recovery.json`.
Focused revision properties also
compare source roles, types, EOF completion, navigation, diagnostics and recovery
against fresh full analysis across empty/LF/CRLF/comment trailing trivia.

This is a source-order checkpoint, not a rule that every function body is
independent. [rust-analyzer's architecture](https://rust-analyzer.github.io/book/contributing/architecture.html)
shows why separating global dependencies from body work matters;
[Roslyn's incremental parser](https://github.com/dotnet/roslyn/blob/main/docs/compilers/Design/Incremental%20Parser.md)
keeps text changes and source mapping explicit. Here absolute source spans and
mutable storage/call domains make it important to prove the reuse boundary
instead of carrying old caller facts into a different semantic generation.

Editor analysis no longer compacts executable HIR merely to freeze source/type
tables. Hover projects the requested occurrence, and tokens use role-only
projection and the parsed Number spans. An uncalled body still exposes the
bound lexical references and named-Scope self roles. For full and incremental
analysis alike, specialization reserves only declarations belonging to its
template; a closed scalar return annotation does not require fingerprinting a
captured Scope to discover the return type.

`tests/Performance/HirEditor/revisions.py` sends real LSP range edits to 400
independently specialized functions and checks the alternating inferred
Number/String field types on each hover. On the matched managed Release pair
(Compiler SHA256 `17352fc6...` versus `3ee975a3...`,
`DOTNET_TieredCompilation=0`), the two consecutive-body-edit medians after
checkpoint creation were 234.34 → 111.13 ms and 219.96 → 112.95 ms.
Cosmetic edits were 263.12 → 89.24 ms and 212.61 → 117.22 ms. The first body
edit instead increased from 317.43 to 370.71 ms and 307.35 to 433.96 ms:
constructing the initial checkpoint and invoking its new managed paths is
not free. Keep that phase separate from repeated local edits.
Both orders and all samples remain in `.temp/editor-086/body-paired.json`.
The first baseline arm can overlap the last four seconds of an existing skill
journey; the reverse order is the clean descriptive control. These are not
Native AOT tail estimates or CI thresholds.

### Demand library semantics without hiding declarations

Full editor binding of each imported module made an unrelated library export
part of a collection specialization's captured graph. Adding Range algorithms
and collection families raised the seeded Set's managed inference allocation
from 326 MB to 424 MB, even though the script never called those exports.
Restoring only the Set constructor did not remove the regression. Swapping the
Range and container export surfaces restored the old work profile; sampled
stacks located the extra work in capture enrichment and formal key schemas,
not in editor rendering. Reusing the existing closed-source dependency plan
reduced the same candidate inference to 137 MB for Set and from 12.61 MB to
4.57 MB for List. The exact pre-fix Native images, dependency ablations, and
checked LSP edit samples are under
`artifacts/candidates/ergonomics-086/e7fef4e/editor-performance/`.

An editor revision now binds a direct standard export and its source
dependencies, just as closed compilation does. A namespace used as a value,
an incomplete receiver, or an unresolved export still binds the full module
for real access and recovery suggestions. Session bindings stay complete for
future submissions. A direct projected receiver gets omitted completion labels
from the same immutable embedded declaration catalog; selected typed members,
aliases, diagnostics and definition targets remain owned by actual binding.
The declaration catalog adds only metadata at a completion request, never
caller facts, a second inference, or an executable Scope. The focused
`--standard-demand` and real `hir_editor_journey.py` checks verify both the
smaller analysis and full-surface completion, lazy docs and navigation.

### Reuse the specialization, not the invocation

A completed specialization already separates a formal result and write summary
from the locations and values of a particular invocation. An unchanged lexical
prefix retains these entries in the same HIR arena; the REPL does likewise
across accepted submissions. A general document rebuild cannot move the current
entries verbatim: their template, type, function, location and source IDs belong
to the owning arena. Keeping every arena would retain the caller facts and
obsolete source along with the useful code.

The next reusable unit across general body edits is a relocatable specialization
or a smaller editor-only summary. Its validity depends on the bound declaration
and transitive semantic inputs it read: resolved captures and callees, concept
and native contracts, canonical argument and capture shapes, and alias/effect
requirements. Unchanged spelling or the fixed storage type alone is not proof.
For example, changing an unrelated literal need not rebuild a typed Set method;
changing a captured function to a different compatible callable can change the
method's result or effects. Rebase source locations and project the summary onto
this invocation's alias groups, storage and flow facts. Do not retain live cells,
the previous branch's null proof, or an endpoint listing. A hit must be cheaper
than rebuilding: proof via shared dependency identities is preferable to walking
the same complete capture graph merely to look up a cached copy.

Treat invalidation and eviction separately. A changed dependency makes an entry
ineligible immediately; an unchanged but rarely used entry may still be evicted
for memory. Start with a document-owned hot working set rather than an unbounded
revision history or a disk cache. Retain a specialization when expected reuse
times the avoided inference cost beats dependency checks, relocation and memory
pressure; inexpensive one-off bodies can be recomputed. Measure cold analysis,
consecutive unrelated edits, edits to actual dependencies and a repeated
Number/String toggle separately. Record cache hit and verification costs, P95/P99
on sufficiently many checked edits, and retained memory after edits and close.
Use the seeded Set/List controls as well as independent generic declarations.

[Rust's red-green query algorithm](https://rustc-dev-guide.rust-lang.org/queries/incremental-compilation-in-detail.html)
gives the relevant dependency and early-cutoff model, but stable fingerprinting
also has a cost. [Adapton](https://matthewhammer.org/adapton/) distinguishes
demanded computations from their observers; that separation motivates retaining
formal inference without retaining hover/diagnostic source projections.

### What to borrow from clangd

[clangd's scheduler](https://clang.llvm.org/extra/doxygen/TUScheduler_8cpp_source.html)
separates the per-file main AST, preamble and symbol index. A preamble can
survive main-file edits if its bounds, compile command, file dependencies and
required modules still match
([compatibility check](https://clang.llvm.org/extra/doxygen/Preamble_8cpp_source.html)).
The scheduler can rebuild an evicted main AST on demand; it coalesces
potentially superseded updates without delaying a requested read just to
debounce it. The [symbol index](https://clangd.llvm.org/design/indexing) stores
preamble and main-file contributions separately, not as another copy of the
complete AST. Some completion requests allow stale preamble information;
that is not a license to return stale inferred types or diagnostics.

For msync the stable dependency boundary need not be a contiguous file
prefix: the bundled standard sources are independently versioned, and closed
declarations can be addressed by bound identity rather than source offset.
Keep three owners: a shared immutable source/export catalog, a document-owned
cache of dependency-valid formal summaries, and a replaceable revision
projection for hover, tokens, navigation and diagnostics. A catalog entry
can suggest an export without asserting that a concrete invocation type
checks. Use the exact revision for those assertions. Start by reusing stable
standard dependencies, then extend to user templates where a small
dependency stamp is proven sufficient; do not import clangd's serialization
or global indexing machinery just to support local source edits.

## Typed HIR migration contract (0.8.1)

The Typed HIR migration separates editor analysis from executable lowering.
The language server already consumes `EditorAnalysis`, not bytecode `Module`;
its protocol does not need to expose backend slots or change for this boundary.
The producer supplies these views from a read-only semantic generation:

* Occurrences retain their source-owned range, type, signature, semantic role,
  member shape and known Path/Connection provenance.
* `At(offset)` selects lexical declaration boundaries and receivers, including
  incomplete generic bodies. Unknown parameters remain bindings rather than
  reverting to unbound Paths. Context tables retain scope identities rather
  than eagerly expanding every completion list.
* Definition locations pair the correct source document with each range.
  Standard declarations navigate to the same embedded source bytes through
  versioned `msync-stdlib` documents.
* Diagnostics and error nodes preserve useful neighboring declarations.
  Queries cannot mutate specialization/storage domains or emit bytecode to
  discover a signature. Builtin and standard metadata come from semantic
  catalogs, not executable module construction.
* A document's text, version and server generation own one analysis result.
  Background completion of an older generation cannot overwrite a newer one;
  close/reopen creates a new identity even when the LSP version restarts at one.

Selected physical Path completion remains a separate effectful operation.
Analyzing source, producing semantic tokens, hovering, navigating or formatting
must not enumerate remote directories, authenticate, execute a Process or
perform a transfer.

`tests/Msync.EndToEnd/hir_editor_journey.py` exercises these protocol views using
the real language server. Its published-0.8.0 baseline passed generic instance
types, uncalled/incomplete contexts, latest-generation selection, nullable flow,
error recovery, UTF-16 definition ranges, standard source navigation, exact
qualified edits, close/reopen and absence of source effects. The baseline image
is `10d27794ccf2dd4c5638fd6d77d3510de5b6f1dd61ac0e0557382e3cf36c32ad`.
The same journey consumes the coherent new compiler; final Native acceptance
uses its published image. The semantic-only API boundary is owned by the compiler rather than inferred
from the protocol test's absence of effects.

The coherent Typed HIR managed snapshot passed the same eleven protocol checks,
and the unchanged `StandardConceptTooling` host passed all 47 contracts against
that snapshot's Compiler/Core/HIR assemblies. This includes native aliases with
source parameter names, variadic tails, nullable concept field completion,
inline associated-type definitions and qualified standard concept composition.
The accepted Compiler image was
`824b4b9b8a779bbc3d3a40db76dffe1f5d02b9e361ca3ab76fac574d26da6a83`.
These are managed integration results; final Native and installed extension
acceptance remain separate workflows.

The final affected managed source-workflow slice retained the committed
assertions and advanced only failing groups after causal fixes:

| Workflow | Accepted producer | Coverage |
| --- | --- | --- |
| `hir_editor_journey.py` | frozen17 | Eleven real LSP generation, type, source and no-execution checks |
| `nullable_scope_journey.py --lsp-only` | frozen18 | Six original source checks and three document versions, including exact returned-Scope field definitions |
| `standard_concepts_tooling_journey.py` | frozen19 | Real protocol, persistent REPL, progressive skill pages and Unix PTY qualified-type completion |

The nullable-member fix preserves the returned field's declaration identity
through concrete call arguments. Standard namespace and native query roles
come from semantic observations. A failed concept-policy argument points to the
actual argument expression (`scope` at character 52 in the EqualitySet fixture),
not the entire call; its related declaration remains in embedded standard source.
The final standard-tooling Compiler image was
`fa761090f8c015a9c1be2159e7e91cf06065ec5e4302d1f8f1be9547d2e402dd`.
Per-producer receipts and raw workflow reports are under `.temp/hir-final-ux`;
these managed checks do not substitute for the release lane's Native and
installed-extension workflows.

Frozen-assembly test hosts must resolve explicit HintPaths before candidate
assemblies discovered under their project directory. SDK default candidate
search can select an older DLL in a previous local build directory even when
the new HintPath and artifacts path are correct. For such isolated hosts, use
`AssemblySearchPaths={HintPathFromItem};{RawFileName}` and compare the resolved
Compiler hash with the snapshot receipt before interpreting a failure. An
apphost hash alone does not identify its managed dependency generation.

### Incremental observation projection and query ownership

A visibility point shares the binder's immutable lexical name-to-location map.
The observer separately maintains persistent projected location facts and capture
remappings. Opt-in `SemanticFacts` notifications record changed locations and
object regions; unchanged bindings are not walked at every statement boundary.
A region-to-root dependency index refreshes nested Scope aliases after writes,
while earlier source points retain their previous projected value IDs. Normal
headless analysis leaves the notification callback unset and allocates no
observation state. Freezing detaches callbacks and publishes only immutable maps,
IDs and presentation metadata, never a semantic context or inference dictionary.

Completion and item resolution can run concurrently over one document result.
`EditorSemanticIndex` therefore creates one query-local `SemanticValuePresenter`
per `At`, `Resolve` or occurrence projection. Its caches and recursion sets are
reused within that request, not shared between worker and protocol threads.

The matched managed probe in `tests/Performance/HirEditor` analyzes a partial,
uncalled generic function after ordinary Path bindings, then requests its lexical
context and known receiver member. Both images ran on .NET 10.0.14 with
`DOTNET_TieredCompilation=0`, three warmups and nine warm samples. Explicit frozen
HintPaths and the loaded Compiler hashes identify the actual inputs: baseline
`637bd09` used `cc80ad51f6bbc983e7133f0765c75bd9f15d26aa174bc3de4cd89b7fde835122`;
the Typed HIR candidate used
`46868919dc98d58f95b7d5b2c144ea25f643df57d8cc055f24deac27e47c35e6`.
Source hashes and visible binding counts matched, and no build/run/publish job
was active when the paired measurement began.

| Preceding bindings | 0.8.0 warm median | Typed HIR warm median | 0.8.0 allocated bytes | Typed HIR allocated bytes |
| ---: | ---: | ---: | ---: | ---: |
| 0 | 0.3614 ms | 0.3052 ms | 70,096 | 73,112 |
| 80 | 4.0297 ms | 2.0765 ms | 880,248 | 1,324,464 |
| 400 | 19.5824 ms | 23.2747 ms | 4,192,336 | 6,205,856 |

Before this change, the same candidate workload at 400 bindings allocated
13,373,072 bytes and had a 139.8788 ms exploratory median. That initial run
included concurrent builds, so its time is not a controlled end-to-end speedup
claim. Replacing the eager binding/point cross product materially reduced both
work and allocation. In the quiet paired run, allocation grew 4.69 times for
five times as many bindings, rather than quadratically. The remaining candidate
400-binding median is 3.69 ms higher and allocates about 2 MB more than 0.8.0;
the raw timing distributions overlap widely. This probe includes the new
semantic pipeline's metadata as well as presentation snapshots, so it does not
attribute all remaining allocation to the editor. Native LSP latency remains a
separate measurement. Raw samples live in
`.temp/hir-editor-component/comparison4.json` and `comparison5.json`.

The changed representation passed the original eleven real-LSP checks and all
47 existing standard-concept tooling contracts. Eighteen direct editor checks
include incomplete generic bodies, nested Scope aliases before/after mutation,
shadowed lexical identities and concurrent completion/resolution. The linked
immutable projection checks remain at 42, including release of HIR body arenas.

Indexed resources are a separate dependency family from object regions. A Buffer
write intentionally updates `SemanticContext.Indexed`, not every alias's Range
value or every containing Scope row. Observation therefore subscribes to indexed
fact changes and follows the singleton `IndexedRegion` or joined `IndexedAliases`
through fields, elements and captures. It refreshes only dependent roots. The
current element is read from each live resource description; an old embedded
`SemanticValue.Element` is not a fallback when resource identities are present.

### Declaration provenance and skipped pure-query operands

A Scope field's declaration origin is not its mutable storage location.
`SemanticScope.FieldDefinitions` is an optional immutable map from field names
to source-owned declaration ranges. Scope construction caches that map once per
bound construction descriptor and shares it between instances. Formal input
abstraction and dynamic value projection can clear private `Locations` without
losing navigation; actual argument substitution replaces the whole Scope
metadata, including its own origins. Same-shape instances never add source
origins to code identity or restore a callee-private cell alias. Structural joins
union the finite origins of common fields. The editor prefers these ranges and
uses the older location-derived origin only when no separate facet is present.

Pure metadata queries may resolve their native callee without analyzing that
callee expression as executable input. Their highlighting and hover therefore
also use the binder's real standard-module/member sidecars. `BoundStandardUse`
retains the parsed `std` name's exact span independently from the selected module
span; no source-text name guessing is needed. Module export descriptors and
native declaration identities provide missing query-operand observations
without inference re-entry, bytecode emission or execution. Program-owned
standard modules retain named-Scope presentation; `fn` and `scope` remain syntax
keywords.

A focused strict-frozen host passed 17 origin/role checks against Compiler
`659ab7fda953ab8bd2adfe4b6aea3df7eef9617a4382862f420a7640af2abaac`.
They include the user's direct/rebuilt nullable constructor example, distinct
actual field origins through one reused same-shape identity function, and
standard root/module/native-query roles with useful signatures and source
documentation. The original nullable workflow additionally passed all six
source checks and its three real language-server cases.

### Declared constraints in callable hover

Runtime kinds are not a complete callable signature: both a bare `Scope` and
`$std::concepts::Equality` have the Scope runtime kind, but only the latter
expresses the required policy operations. `SemanticTypeTables` therefore keeps
compact concept display names and associated `typename` binder names beside
its existing type/signature tables. The shared display formatter preserves
concept identity, nullable admission, true unions and nested Range elements.
Standard concept names are qualified using their actual bound module ownership;
local concepts retain their lexical names. No HIR expression/body arena is kept
for this presentation metadata.

Source callable help is projected from its owning bound declaration and actual
parameter constraints. Declaration origins are indexed once with the existing
initializer scan; template documentation is cached within that analysis.
Constraint help includes the concept's own source documentation and required
members rather than replacing it with a generic Function explanation. Native
aliases use the same type-name rules while retaining their declaration's
parameter names, result and documentation. This path never analyzes a tested
operation, emits bytecode or executes a query to obtain hover text.

The actual failed VS Code source fixture remained unchanged at 1,015 UTF-8 bytes
with SHA256
`ffac7323348ab1f3875b02c24ee044652cbeffd10e0b0ebc0528244afe091a3d`.
Against managed Compiler
`cebc3525bc12635af4be873a842319bc1c2a87f4f18e9e5cd8ac2201ccbbdc68`,
the real LSP hover at its `with_equality(` now contains
`equality: $std::concepts::Equality`, the equivalence-relation documentation and
`equal: fn(left: typename Self, right: Self) -> Bool`. The focused direct host
passed eight checks covering that policy constraint, owning-field documentation,
nullable/local concept names, nullable associated types inside Range signatures
and native aliases. Its loaded Compiler hash matched the frozen receipt. The
fixture witness is `.temp/hir-equality-hover24/report.json`; installed extension
acceptance remains a separate workflow.

Semantic joins retain their real finite facets rather than a historical binary
`first`/`second` graph. The observer reads the joined Scope fields, Range element,
callable candidates, indexed resources and their captures directly. Dependency
tracking likewise follows only those reachable facts. Multiple callable
signatures are projected from the finite `Callables` set into presentation-only
`SemanticValueView.Alternatives`; those UI variants do not retain semantic join
history. Native variants keep their own source parameter names and result types.

Actual type alternatives remain in `HirType.Alternatives`. When no explicit
merged Scope fields are present, the presenter intersects the finite type rows
and retains each common field's alternative type keys, including nested rows.
Null alternatives do not remove a nullable Scope's capabilities, while a
Function-or-Scope union does not gain Scope-only fields. Recursive presentation
still terminates by type/value identity rather than by discarding variants or
imposing a depth limit.

After semantic history removal, managed Compiler
`bb4456050510f8d81411f5c925bb5cf7c4cddd0aaff732b2cf9f1d07b0ecdfc0`
passed 35 source-editor checks: the previous 29 plus distinct source/native
callable signatures and nullable callable narrowing. The strict frozen host's
loaded Compiler hash matched the producer receipt. The linked projection checks
passed 45 assertions, adding nested true-union common fields, nullable Scope
capabilities and rejection of Scope-only fields on a Function-or-Scope union.

The projected `CurrentType` is read-only presentation metadata. It can express a
fresh Range element or the union of several resource elements without interning
a type into a sealed HIR module or re-entering semantic analysis. Stable HIR type
IDs and fixed storage constraints are unchanged. Membership snapshots have no
live indexed identity, so they retain their original element metadata, and old
source points keep their earlier immutable projected IDs.

The published 0.8.0 Native baseline displays `Range<Number>` for a Buffer and its
ordinary alias after the first Number write, and `Range<Never>` for an earlier
empty membership snapshot. Its nested Scope hover incorrectly retained
`Range<Never>` for the same live Buffer; the new dependency projection corrects
that stale member too. A focused actual baseline report is kept under
`.temp/hir-editor-indexed-baseline/report.json`. Against managed Compiler
`1dcbaba83cf2b92fd144a8c813c224f2a2f87784f44efcf490a7c30a658ba5c2`,
the direct editor checks now pass 29 assertions: the previous 18 plus live
carrier inference, aliases, nested Scopes, old source points, snapshots, joined
resource identities and a Buffer returned from a source function. The strict
frozen host's loaded Compiler hash matched that image.

This is the implementation contract for completing names and members inside
functions and Scopes in 0.8. It extends the original top-level prefix recovery;
the focused acceptance results belong beside the implementation as they land.
Endpoint query ownership remains in
[the remote completion contract](editor-remote-completion-v080.md).

## One syntax model, two admissions

Ordinary compilation accepts complete syntax and reports the existing precise
error otherwise. Editor parsing retains the same node shapes around incomplete
input: a missing expression or selector has an explicit zero-width missing node,
and a missing delimiter is recorded at its grammatical owner. The original text
and diagnostic remain unchanged. Recovery does not append guessed source text,
split on semicolons in Strings, or turn an unfinished function into an unrelated
top-level prefix.

The editor parse result also retains regex token spans from that same lexer
stream, including an unfinished regex's original lexical diagnostic span.
Semantic coloring consumes these ranges directly; regex content such as `fn`,
`scope` or `?` must not be reclassified as surrounding language syntax. Strings,
comments and ordinary comparison operators do not produce regex ranges.

In particular, `fn f(arg) { let local = scope { x: ./ }; local::` retains the
function, parameter, completed local binding, member receiver, and missing member.
The strict compiler still rejects that text. The editor has enough structure to
show `local`'s actual `x` member without executing the function.

This follows the useful part of
[Roslyn's immutable syntax model](https://learn.microsoft.com/en-us/dotnet/csharp/roslyn-sdk/work-with-syntax):
missing and skipped tokens represent incomplete input instead of discarding its
surrounding syntax. [Tree-sitter's upstream design](https://tree-sitter.github.io/tree-sitter/)
also makes useful results during syntax errors a primary editor workload. Neither
source requires adopting another grammar or parser runtime for msync.

## Contexts belong to lexical owners and declaration boundaries

The semantic snapshot answers `At(caret)` with two distinct things:

- Visible lexical bindings, including parameters, captures, local declarations,
  recursive function identity, and earlier Scope members.
- The inferred receiver of a member or endpoint selection at that exact syntax
  location. This may be a Scope, a Connection, a Process, or unknown.

An internal context entry stores a lexical owner span, a declaration boundary
offset, a shared immutable lexical name-to-location map and an independent
projected-fact snapshot. The innermost owner
containing the caret wins; within it, the last applicable declaration boundary
wins. Before a binding's initializer, the old binding is still visible. After
the declaration, its replacement shadows that name. Leaving a block restores
the outer root. Future declarations and sibling function locals are not visible.

Keep roots, not expanded completion lists, in this table. Materialize and render
the selected environment only when queried, sharing descriptions within the
query-local presenter. Eagerly rendering every visible binding at every
statement makes an ordinary sequence of declarations quadratic.

`HirTemplate.Captures` is deliberately insufficient for completion: runtime closure
capture stores only names already used by the body. An editor-only declaration
environment root also retains outer names the user has not typed yet. This does
not enlarge runtime closures or alter their captured slots.

Selection inference records the actual receiver at `::`, including a missing or
partially written member. `factory()::nested::` therefore uses the inferred
returned Scope and its nested value, not a textual search for the last matching
identifier. Remote completion obtains a known Connection from this same result;
an ambiguous endpoint is not replaced with an older same-named binding.

## Uncalled and generic functions

Already instantiated generic functions reuse the real argument and result
information from ordinary specialization. Multiple real contexts at the same
source point combine their alternatives: a reliable member is available in
every applicable Scope shape, and endpoint identity is present only when those
contexts agree.

An uncalled body still exposes its parameters, declaration environment, and
complete local declarations. Explicit parameter annotations provide actual
constraints. An unconstrained generic parameter is an unknown **binding**, not
an unbound Path. It shadows an outer binding of the same name even before its
eventual call determines its type.

The binder has already recorded generic bodies, type variables, constraints and
lexical declarations. The observer projects those bound facts without inventing
a call, checking a speculative body or emitting bytecode. Unknown-dependent
results stay unknown; unrelated known declarations remain useful. If a binding
initializer cannot be inferred yet, its pattern still owns the names it declares,
so recovery cannot leak older same-named values.

No artificial unknown arguments enter the real generic-specialization cache or
appear as actual call signatures. Partial editor generations publish semantic
views only; they never become executable `.mso` or `.mexe` programs.

## Focused user journeys

The discriminating cases are completion in an unfinished named or anonymous
function; an annotated parameter and a called generic Scope parameter; an unused
outer binding; a local shadow and later restoration; nested Scope members;
constructor-returned Scope chains; and incomplete selector, argument list,
initializer, or closing delimiter. Tests apply the resulting source edits and
check ordinary compilation where the completed program is valid. Diagnostics,
hover, member completion, and endpoint selection must agree on the same source
generation and lexical context.

### Nullable constructor results retain their actual member shape

`fn -> Scope { scope { item: path } }` retains its inferred member metadata;
the return annotation checks the value, not an erasure of its shape. A parameter
annotated `Scope` likewise keeps the actual argument's members during generic
specialization. An `if` without `else` joins that shape with Null, and
`if not object?` narrows it back to Scope because postfix `?` means is-null.
The Null predecessor must not contribute an empty conflicting shape. This was
the cause of the reported `object::item` failure in older server binaries, not
the return/parameter annotations or the parentheses in
the former `where::(object::item)` syntax. Its current spelling is
`object::item @ where`: the inner selection remains lexical; `where` is the
physical Connection.

`nullable_scope_journey.py` keeps both reported source variants verbatim for
CLI checks and actual LSP diagnostics, hover, completion and definition. It
changes an uninstantiated generic declaration into the direct-return and rebuilt
Scope variants in one document, checking that field origins follow the current
variant. Controlled execution substitutes an owned temporary Path and local
Connection, then checks both exists edges at O0/O2/O3 through source, `.mso` and
`.mexe`; it never executes the user's home-directory or WSL transfer.

The VS Code client launches `msync.serverPath` (default `msync` resolved from
PATH), rather than embedding another compiler implementation. Installing an
updated VSIX alone does not replace a separately installed old server; acceptance
must use the intended Native executable and restart the language server.

## Static path values

Typed descriptors retain a concrete-or-unknown `KnownPath` or `KnownText` fact
for literals, aliases and Scope fields. These facts describe values, not
filesystem observations. Pure joins and physical qualification reuse
`PathSemantics`; no source is executed and no cwd, home directory, environment
variable or search-path lookup is frozen by inference. Contextual endpoint
projections therefore remain unknown when their result depends on execution.

Implicit Path/String conversions update both the inferred type and the literal
fact. A branch join or a polymorphic source occurrence retains a value only when
all alternatives agree. Type-shared generic parameters forget scalar and Range
item literal facts, so the first invocation cannot choose a later invocation's
completion directory. Scope identities retain their declared member types, but
mutable member values require reaching-write facts: an alias store or relevant
callee write invalidates old literal/path facts. A persistent lexical snapshot
must not acquire later mutations by sharing a mutable inference payload. See
[mutable state and effects](mutable-state-and-effects-v080.md).

Materializing derived Path values is editor-only; ordinary compilation does not
allocate extra joined path strings for presentation. Facts are not serialized
into artifacts or included in specialization keys. A slash selection records its
typed left receiver, allowing completion after a known path-producing function
without a second expression evaluator. Accepted REPL values require their actual
captured path context rather than projecting an old binding through a new cwd.

`tests/Msync.Compiler.Tests --static-paths` covers literal and nested member
aliases, pure joins and qualification, annotated and explicit returns, ambiguous
branches, generic isolation, incomplete slash receivers and byte-for-byte
artifact stability around editor analysis.

## Research connection

[Pelsmaeker et al., Language-parametric static semantic code completion
(OOPSLA 2022)](https://doi.org/10.1145/3527329) derives completion proposals
from syntax and static semantics, including scope-graph name resolution. Its
relevant engineering principle here is to reuse the language's binding and
typing rules instead of maintaining a second name-guessing implementation.
msync uses its existing persistent environments and compiler operations rather
than adopting the paper's general Statix/SDF3 framework. The paper's formal
soundness and completeness results do not automatically transfer to this
implementation; the concrete contracts above and real editing journeys are
the acceptance criteria.

## Physical path-flow ownership

A physical qualifier applies to the value produced by its left operand, not
merely to adjacent source text. Grouping can place a slash receiver inside that
operand: `(folder/) @ remote` still completes against the remote endpoint. Quoted
and whitespace-separated leaf values likewise retain their physical owner even
when the caret is separated from the trailing `@ remote` expression.

The collector records path-leaf and slash-expression identities during the real
inference invocation. On qualification unwind it follows only transparent value
flow: path joins, nested physical qualification, block tails, conditional result
branches and match-arm values. It does not enter calls, callable bodies,
conditions, discriminants, discarded statements or lexical Scope member-name
lookup. Physical ownership is attached to these value-flow leaves, not to a wide
outer source span that could make a call argument authenticate to the wrong host.

Invocation checkpoints keep independent generic contexts separate; outer known
qualifiers replace inner known endpoint ownership only within that invocation.
At the caret, `HasPhysicalOwner` distinguishes ordinary local values from an
opaque physical operand, and `PhysicalEndpoint` is present only when all
applicable concrete contexts agree. Unknown/contextual inner projections cannot
be turned back into a literal directory by an outer known endpoint: `$env` and
other contextual projections may change the actual path spelling. Known path
receivers reuse Core `PathSemantics.Qualify`, including its cwd/home/projection
ownership rules. Ordinary compilation records none of this editor-only state.

`tests/Msync.Compiler.Tests --qualified-contexts` covers grouped/quoted values,
aliases, nested local/SSH/WSL qualification, result branches, non-value-flow
boundaries, lexical member lookup, opaque and polymorphic owners, and unchanged
relocatable artifact bytes. The real SSH journey uses distinct local and remote
cwd entries so a successful query to the wrong filesystem cannot pass.

## Finite editor specialization

Malformed or incomplete syntax can create an unknown-dependent recursive
specialization chain with new inferred argument shapes. Editor inference tracks
active FunctionExpr identities from the finite parsed document. An already
reserved specialization key is always reused first, preserving ordinary
same-key recursion; only a new specialization re-entering an active source
function returns its declared result type or an opaque unknown result. There is
no arbitrary depth limit, and normal source compilation maintains no active
editor set. Editor call frames reuse the full declaration environment for
visible names, while executable capture slots retain their original ownership.

`tests/Msync.EndToEnd/lsp_probe_recovery.py` opens the actual malformed keyword
parameter case in a separate LSP process, checks its diagnostic and unrelated
Scope hover, then applies a valid change and checks a Bool hover in the same
surviving process. This tests user editing recovery, not only a caught exception
inside a unit-test process.

## Semantic definitions and structural outlines

Navigation uses declaration identity from the same recovered syntax tree and
lexical environments as inference. An editor Binding retains its own declaration
location, separate from its value's initializer. A later alias therefore points
to the alias declaration, while a captured name still points to the declaration
that the function captured before a later shadow. Parameter slots retain the
parameter's name span. Scope field origins belong to the field key rather than
the function or Path used to initialize it; joined Scope shapes retain all
applicable field locations instead of guessing one declaration.

Editor reference locations are recorded when actual name and member resolution
succeeds. Unbound atoms remain Paths and do not acquire links to later same-named
variables. Native standard-library declarations keep their versioned
`msync-stdlib` source locations. Origin objects and Scope origin maps are created
only for editor analysis; normal runtime IR and artifact encoding are unchanged.

Document symbols are collected from parser nodes, not a declaration-shaped
regular expression. Strings and comments cannot manufacture outline entries.
Each named declaration has its full node range and a separate name selection
range; nested parameters, local bindings and Scope fields belong to its children.
The server emits this hierarchy for capable clients and flattens the same tree
into SymbolInformation locations for older clients. Absent optional details are
omitted. Pending definition/outline requests follow the same current-generation
analysis lifecycle as hover, without reparsing on the protocol reader loop.

The actual stdio acceptance runner is
`tests/Msync.EndToEnd/navigation_journey.py`: parameter/global shadowing, lawful
`.codex` names, old captures, aliases, Scope fields, future unbound Paths, Unicode
coordinates, virtual standard-library definitions and complete/incomplete
outlines in both protocol capability modes. Compiler `--navigation` checks the
same origin and structural range model independently of JSON conversion.

## Closed constraints and endpoint selection

Named `concept` declarations live in a separate lexical type environment, not
in the runtime binding table. Editor snapshots retain that immutable environment
alongside ordinary bindings. Only a type-completion position merges its concept
names into the completion list; a concept must not appear as an executable
variable. The same declaration identity resolves annotation navigation. Concept
outlines include associated types, field requirements and callable signatures.
Uncalled constrained functions project their bound requirement descriptors, so
field completion remains useful before the first concrete call without probing
a speculative invocation.

Cast targets in `value as Type` are type positions. `Number` observations are
numeric rather than Path observations; the editor never executes conversion or
constraint checking effects. `$std` and its named module scopes, including
unloaded module placeholders, retain named-Scope highlighting instead of
changing colour after their first load.

`path @ endpoint` associates the selected endpoint with value-flow leaves on
its left. Unlike the former prefix qualifier, it does not require a preceding
member-receiver selection. Path-join receivers and branch result paths inherit
the physical endpoint; the endpoint expression remains an ordinary lexical
completion position. This metadata is editor-only and does not authenticate.

`tests/Msync.Compiler.Tests --upgrade-editor` exercises concept highlighting,
type completion, declaration navigation and outlines, constrained generic member
completion, cast target completion, named standard modules and SSH-owned path
completion in one recovered-analysis workflow.

Persistent REPL display metadata uses `CompilerSession.DescribeConcepts()`
separately from `DescribeBindings()`. A `SemanticMember.IsConstraint` marker lets
the prompt retain concept highlighting and hints without offering those names
as executable values or treating them as bound filesystem operands.

Parameter identity is distinct from the identity of its argument value.
`SemanticBindingView.IsParameter` preserves variable presentation for a Scope parameter even
when its actual argument is a named Scope. The editor records parameter origins
and reference spans without copying or weakening the inferred Scope shape.
Origin matching uses source and logical declaration IDs, not just a filename
and offset: accepted REPL submissions share a filename but can reuse the same
offsets for unrelated declarations. Function-valued parameters
retain function presentation. Associated type names are offered only in the
owning concept's type positions; they are not executable bindings.

The complete focused editor workflow passed against managed snapshot 4 on
November 9, 2026, with zero build warnings. The selected lexical/member lookup
check additionally matched all 16 exposed values after the parameter-role
change. These checks use shared product DLLs and compile only the test project;
actual protocol and native host journeys remain separate delivery evidence.

## Local editor observability

The VS Code extension owns machine-scoped consent and client-side measurement
in [its observability adapter](../../editors/vscode/observability/editor-telemetry.cjs).
The default is off. With explicit user opt-in, the extension starts the same
language server with an absolute SQLite path on the extension host; default
storage is its `globalStorageUri`. The editor host never discovers CLI TOML
telemetry settings. A remote extension host writes on that host, not on the
desktop. This is local developer recording, not VS Code product telemetry or
an upload. [VS Code's configuration scopes](https://code.visualstudio.com/api/references/contribution-points#contributes.configuration)
explain why workspace configuration cannot opt in, and [extension storage](https://code.visualstudio.com/api/extension-capabilities/common-capabilities#data-storage)
defines the default storage lifetime. The [VS Code telemetry guide](https://code.visualstudio.com/api/extension-guides/telemetry)
governs sending telemetry to external services; the extension has no such
sender.

The language-server host opens the existing CLI telemetry session.
[The LSP observation adapter](../../src/Msync.Cli/LanguageServer/Diagnostics/LanguageServerObservation.cs)
owns request correlation in the server event loop and closes each request
observation at its actual framed reply, including delayed, stale, failed and
cancelled replies. The codec and language services do not know about SQLite.
Compiler timings cross the existing sink-independent `CompilationTrace`
contract; editor parsing, source-map reuse, prefix work, full semantic analysis
and projection keep their own meaningful boundaries. Workers record no source
text, artifact payload, completion text or credentials. Selected document
URIs retain useful path identity without URI query or fragment.

| Record | Clock and ownership | Interpretation |
| --- | --- | --- |
| `language-server` | Native process session | Startup metrics and session lifetime, not individual editor latency |
| `lsp.request` | Server receipt, dispatch and actual reply | `lsp.queue_ns`, `lsp.dispatch_to_reply_ns`, and their inclusive `lsp.receive_to_reply_ns`; EOF can cancel a request without a reply |
| `lsp.analysis` and `editor.*` phase spans | Worker, children of the selected revision's notification / analysis | Queue and analysis intervals can overlap a waiting LSP request; do not sum parent and child durations |
| `editor.client.*` | VS Code monotonic clock | Startup handshake or round trip for hover, completion, standard-library source and artifact inspection; notification receipt is a server timestamp, **not** the original client end time |

Client observations use the existing [LSP/JSON-RPC transport](https://microsoft.github.io/language-server-protocol/specifications/lsp/3.18/specification/)
with an allowlisted notification: operation, elapsed nanoseconds and outcome.
They are not a second database writer or a second network transport. Both the
server's SQLite and the extension's command output stay separate from framed
LSP stdout. Client round-trip and server intervals overlap and may come from
different clocks; never subtract their absolute timestamps.

The focused tests are `tests/Telemetry/editor_protocol.py` against the Native
CLI (framing, explicit consent, errors, and payload admission) and the VS Code
`MSYNC_TEST_TELEMETRY_ONLY=1` extension-host suite (real edit/hover/completion,
artifact and library queries, local SQLite, workspace setting isolation, and
return to disabled without changing existing data).

## Revision-owned semantic token deltas

Coloring distinguishes semantic projection cost from moving its result. A
client that advertises `textDocument.semanticTokens.requests.full.delta` can
reuse one previously returned integer token stream for an open document.
A result ID is the server's document generation, not the client version:
close/reopen never aliases an earlier result, even when client version 1
returns. Rapid edits carry forward the last materialized token snapshot,
not a chain of discarded analysis generations. Requests still wait for
the selected generation's analysis or are canceled/superseded through the
existing pending-insight path.

The server compares the relative integer encoding, not the source text or
absolute token positions. It keeps the common prefix and suffix and sends
one contiguous replacement (or no edits if identical). The
[LSP semantic token contract](https://microsoft.github.io/language-server-protocol/specifications/lsp/3.18/specification/#textDocument_semanticTokens)
allows edits in that integer stream;
[VS Code's provider API](https://code.visualstudio.com/api/language-extensions/semantic-highlight-guide)
uses the preceding result for the full-document edit request. Missing or
unrecognized IDs and changes that would save too little return the complete
token stream. This linear comparison deliberately does not compute a
general [shortest edit script](https://neil.fraser.name/writing/diff/myers.pdf):
an isolated typing edit needs one replacement, and scattered changes can
fall back to full data rather than make the request pay for an elaborate
diff. Full-only clients retain their existing capability and
cached response shape. Token kinds, UTF-16 ranges, and multiline handling
are unchanged. One previous compact array and the current array are enough;
an older encoded JSON document and historical analysis are not retained
for a delta.

Within one encoding, merge lexical matches and parsed Number spans into
the emitted stream without first retaining a second token list. Select the
narrowest semantic role at each start in one pass, retaining first-wins
behavior for equal ranges. This is not incremental token computation:
an uncached revision still builds the complete current projection.

The opt-in SQLite trace records the exact JSON body byte count at reply,
alongside queue and dispatch-to-reply intervals. The latter is a server
wall interval (and may include waiting for a revision); it is neither
client round-trip time nor exclusive computation. The checked LSP
benchmark applies every actual delta to the previous full stream and
compares exact integers, including no-change replies, skipped versions,
unknown IDs, and reopen. A real VS Code host confirms that the built-in
semantic highlighter negotiates and sends a delta after a range edit; the
extension need not maintain a second cache or implement a private request.

```sh
python3 tests/Msync.EndToEnd/lsp_semantic_delta.py \
  --baseline /absolute/path/to/stock/msync --candidate /absolute/path/to/new/msync \
  --work .temp/semantic-delta-compare --cpu 11 --pairs 4 --edits 6
```

Use the same executable on both sides to isolate negotiation and reply
format: the full arm advertises no delta capability, and the delta arm
does. The timed arms have telemetry off. Separate SQLite runs check that
the recorded body byte count equals the actual Content-Length, without
folding instrumented timings into the primary comparison.

On Linux Native AOT, the matched stock (`bf99379a5108`) / candidate
(`4af0110c4d50`) comparison alternated four process pairs on logical
CPU 11. Each process performed six checked range edits and an unchanged
request after each edit. Medians are over 24 responses per arm; time is
client request to decoded LSP reply, not visual repaint:

| Document and request | Full body → delta body | Full RTT → delta RTT |
| --- | ---: | ---: |
| 4,000 lines, changed Number token | 167,044 → 103 B | 230.20 → 213.56 ms |
| 4,000 lines, unchanged snapshot | ~167,045 → ~62 B | 13.40 → 0.39 ms |
| 16 lines, changed Number token | 700 → 101 B | 0.94 → 0.91 ms |
| 16 lines, unchanged snapshot | ~701 → ~62 B | 0.28 → 0.27 ms |

The large unchanged control improved in all four paired process medians.
The first request after an edit waits for semantic analysis and had mixed
pair results, so its full median difference is not attributed to reply
format. The short latency control was mixed and approximately flat. Keep
the next server effort on semantic work if edit-to-highlight latency is
the target, not on reducing the already-small delta envelope. Raw samples,
separate server intervals and SQLite files live under
`.temp/editor-next/final-paired/`.

The same-candidate three-pair control separates protocol from the
implementation change: on 4,000 lines the unchanged request was 12.88 ms
with full responses versus 0.42 ms with deltas; changed requests were
230.67 versus 224.87 ms. In the real VS Code 1.144 Native AOT host,
the 1,000-line document recorded a 41,113-byte full reply and a 61-byte
delta. That host also verified that opting out stopped database writes.
The server's cancel/edit/close/shutdown and refresh lifecycle controls
pass independently. Receipts: `.temp/editor-next/same-image/`,
`.temp/editor-next/final-host/telemetry-results.json`, and
`.temp/editor-next/lsp-lifecycle.log`.

## Interactive analysis demand across documents

A single editor compiler worker preserves mutable session ownership, but one
global FIFO used to block an interactive query behind unrelated document
analysis. The worker now selects a pending revision demanded by hover,
completion, or definition before ordinary background revisions. Highlighting
and outline requests can still wait for that same revision; they do not make
unrelated background work non-interruptible. The event loop queues only the
latest revision per URI and asks for an exact server generation, never a
document's recycled client version.

If a demanded revision is ready while unrelated background work is running,
cooperative cancellation can displace that background attempt once. The
retry follows already queued demands and precedes later ones. It cannot be
displaced again, and editing or closing that URI can still supersede it.
Only one worker touches the session; the cancelled attempt cannot publish,
and a surviving retry must pass the ordinary current-generation gate.
Running work already demanded by an interactive request is not interrupted.
This applies [clangd's distinction between request latency and unrelated
analysis](https://clangd.llvm.org/design/threads) without introducing one
compiler thread per open document or returning a stale result.

The real LSP comparison opened a new background document, requested its
semantic tokens, applied an actual range edit to a warm short document,
and requested hover. Every iteration verified the edited declaration's type,
the background token stream length, and a background hover. Matched Linux
Native AOT runs on CPU 9, three alternating process pairs with five iterations
each, had the following median wall times. The right column includes both
documents, not just latency until the foreground reply.

| Background size | Edited-document hover RTT, before → after | Both documents checked, before → after |
| --- | ---: | ---: |
| 16 lines | 1.406 → 1.442 ms | 1.923 → 1.865 ms |
| 4,000 lines | 282.868 → 6.620 ms | 284.602 → 274.506 ms |

Telemetry was off for timed pairs. In a separate baseline attribution run,
the small document's analysis took 0.25–2.37 ms while its queue waited
206–528 ms behind the other document. Separate traced candidate checks
observe cancelled attempts and successful retries for the exact same
background generations. The result changes which document waits; it does
not speed up a large document's own compiler analysis or guarantee a VS Code
repaint latency.

```sh
python3 tests/Msync.EndToEnd/lsp_analysis_demand.py \
  --baseline /absolute/path/to/stock/msync --candidate /absolute/path/to/new/msync \
  --work .temp/editor-demand/compare --cpu 9
```

The [paired samples and lifecycle receipts](../../artifacts/benchmarks/editor-demand-v086/)
are retained with the performance artifacts; disposable traces remain under
`.temp/editor-demand/paired/`. The joint Native AOT build also passed the
[foreground/background completion structure](../../artifacts/benchmarks/scope-storage-consumers-v086/combined/lsp-structure.json).
Use the checked [LSP lifecycle journey](../../tests/Msync.EndToEnd/lsp_analysis_journey.py)
for generation/cancellation and refresh controls independently.

## Protocol and prompt projection costs (2026-11-30)

The protocol event loop owns one reusable UTF-8 output workspace and writer.
Completion alternatives share an immutable serialized edit range, wrapped in
independent lazy `JsonObject` nodes; changing one item's JSON tree cannot mutate
another item's range. `Content-Length` is formatted directly into a stack buffer.
The wire shape, UTF-16 coordinates, cancellation and document-generation rules
remain unchanged.

Prompt descriptions do not need source-use/visibility indexes. Their observation
builder therefore selects root projection without constructing those indexes.
Initializer and template-origin indexes are created on demand, over the node
count captured at builder construction: later analyzer-generated nodes must not
replace a bound declaration's original initializer. Field presentation projects
one concrete field source directly; only real joins construct intersections and
field-name dictionaries. This removes work rather than deferring it to typing or
completion. Frozen editor results and all mutable session facts keep their
existing owners.

A warmed Native AOT growing-session attribution instrumented one ordinary
submission (number 33) with Callgrind, after 32 uninstrumented submissions.
Of 13.35 million executed instructions, prompt descriptions consumed 3.60 million
(27.0% inclusive). Observation projection and presentation accounted for
1.75/1.81 million; the old general field intersection path alone used 0.92 million.
These are instruction counts from one control observation, not wall-time shares
or a measured session speedup. The raw profile and inclusive function inventory
are retained under `.temp/editor-perf/repl-callgrind/`.

The real LSP response comparison used the standard 400-binding document, with
initial analysis outside the repeated-request clock. Nine randomized fresh-session
pairs each checked one first response and 20 identical timed repetitions per
feature, pinned to CPU 10, with telemetry disabled. Both producer binaries were
Linux x64 Native AOT from SDK 10.0.403. The control image SHA256 was
`9a6503ae651c7f75eb9a56d78c5845242a1941fa5ff1348625b34875860da88f`;
the integrated candidate was
`31ce956601fa0fb5f84d6848fab33ce44fec52ae167fb1abd6089ff7bafdc4d1`.

| Repeated checked response | Control / candidate median RTT | Median paired change | Faster pairs |
| --- | ---: | ---: | ---: |
| Ordinary completion | 9.342 / 6.941 ms | -21.45% | 9/9 |
| Full semantic tokens | 1.525 / 1.287 ms | -20.78% | 6/9 |

This compares combined presentation/protocol response construction, including
client decoding; it does not isolate transport changes or replace the full
edit-burst/session benchmarks. Token timings remain noisy. Raw samples, binary
identities and the reproducible typed probe are retained in
`artifacts/benchmarks/head-optimization/editor-host/`.

Separate final-image acceptance passed actual colored PTY editing, history,
path Tab application, foreground child input ownership, interruption, multiline
input, restart and EOF, plus the realistic typed LSP and complete flat400 burst.
An appended Number-to-Bool mismatch reported `E0203` at the current source's exact
line/range, retained its cause in telemetry, and recovered on the next revision.
Receipts are `.temp/editor-perf/native-acceptance/` and
`.temp/editor-perf/native-failure/`.

`lsp.transport.serialize` and `.write` retain response bytes, buffer capacity,
reuse/allocation outcomes and failure causes under their causal request.
`lsp.completion` records actual proposal construction and item counts.
`repl.bindings.describe`/`.flatten` expose prompt preparation instead of leaving
it outside submission spans. Their compiler children distinguish value
projection, type-table snapshots, binding presentation and concepts, with source
identity, scan/work counts and single-source versus joined field decisions.
These spans are opt-in; disabled recording does not collect the counters.

## Revision-owned lexing and declaration reachability (2026-12-01)

The current editor parse publishes the lexer observations alongside its typed
projection. Neither bindings rebase nor a retained append prefix owns the
new revision's lexical coordinates: token highlighting and completion use
exactly the lexemes observed when lexing the new text. Completion derives one
ordered sparse index of comments, Strings, and Regexes per revision. It can
start at the nearest physical newline that is not shielded by a literal;
ordinary names do not build a binding set for the filesystem candidate filter.
Detached callers still use the same authoritative lexer. Semantic tokens walk
source lines in increasing offset order and classify simple ASCII identifiers
without invoking the compound-token regex. The same UTF-16 ranges, incomplete
literal diagnostics, full/delta payloads, and revision ownership still apply.

Outbound completion stores items and edit ranges as typed values. The response
converter writes them to the existing reusable UTF-8 transport writer, avoiding
per-item JSON trees and first-request metadata for each completion field. The
resolver still accepts the same structured `data` tuple and sends documentation
only in the same situations prescribed by client capability negotiation. See
[LSP completion and initialization](https://microsoft.github.io/language-server-protocol/specifications/lsp/3.17/specification/).

A selective Callgrind window around `didOpen` → checked typed hover on the
400-binding fixture (`tests/Msync.EndToEnd/lsp_latency.py::document`) found
173,214,072 instructions on its analysis worker. Of those, 144,919,187
(83.7%) were in `SemanticObservationBuilder.Freeze`; the HashSet union of all
cumulative visibility snapshots consumed 138,387,496 (79.9%). The map updates
were already persistent, but freeze was enumerating the same locations at
every source point. Local declarations are unconditionally materialized, so
freeze now skips visibility scanning when there are no foreign declaration
candidates. In cross-source projections it tracks only foreign candidates and
stops when every one has been found; the exact scope maps stay authoritative.
For a common append, the first lexical scope already contains the inherited
root. Standard modules and other unresolved candidates keep the full precise
selection path. Cancellation is observed at scope and declaration boundaries.

The outer `editor.observation.freeze` span and its
`editor.observation.foreign_declarations` child record projected declaration and
value counts, snapshot count, foreign candidates and hits, and visited/skipped
scopes. `lsp.completion` and its sibling `lsp.semantic_tokens` separately record
lexeme source, sparse-index construction/reuse, typed candidate count, token
encoding work, generation, and failure outcome under the causal LSP request.
A real LSP oracle checks same-revision reuse, prior definition identity after
an append, CRLF/CR/astral ranges, lexical shielding, `E0104` recovery, and
wire-equivalent negotiated completion. Raw matched journeys and selective
Callgrind results are in `artifacts/benchmarks/editor-shared-lexemes/`.

In the same selective opening window the final candidate's analysis worker
executed 34,838,215 instructions (-79.9%); `Freeze` fell to 6,519,465
(-95.5%). The final diagnostic flat400 run confirmed that opening skipped all
801 visibility snapshots, and each processed append checked one inherited
400-binding scope and found all 400 foreign declarations. The residual append
cost is projection of those inherited declaration/value views themselves:
1,346,776 managed bytes per sampled append, even though its reachability phase
only took 0.13–0.14 ms. On an open document the semantic body (~11.5 million
instructions in the sampled worker) is now the largest remaining owner.

The frozen Linux x64 Native AOT image was
`f008b9f7e47ca9e7f62836ee0a9b7437dfb429f9dbe188fdacebcd0af67b1f31`;
the editor-focused integration image was
`a503ae35290553e61c4eed11fe526840529466fa2a03ed678e1baf4a684fcf1e`.
Timing used the maintained actual LSP journeys, fresh randomized pairs on CPU 8
and telemetry disabled. Changes are medians of pairwise RTT ratios, not ratios
of P50s. The warm check used 13 fresh pairs with 20 checked repeated replies per
feature after the document was analyzed.

| Actual LSP observation | Frozen / candidate P50 (ms) | Paired change | Faster pairs |
| --- | ---: | ---: | ---: |
| Flat400 open and typed hover | 44.645 / 15.371 | -58.6% | 21/21 |
| Flat400 first semantic tokens | 4.384 / 3.561 | -21.2% | 20/21 |
| Flat400 entire 16-edit burst | 37.052 / 29.719 | -13.4% | 18/21 |
| Flat400 completion after burst | 23.409 / 19.239 | -7.8% | 13/21 |
| Flat400 warm ordinary completion | 5.932 / 3.854 | -36.7% | 13/13 |
| Realistic ordinary completion | 0.862 / 0.664 | -20.4% | 19/21 |

Both images emitted exactly 8,974 and 95,481 completion payload bytes in the
realistic and flat400 journeys respectively. Warm full-token response was
approximately unchanged (1.036 / 1.042 ms, six of 13 faster; the new encoder
runs only on misses). On an independent CPU-9 realistic run with 41 fresh
pairs, cold standard completion was 3.740 / 3.430 ms (paired -7.3%, 32/41),
but CPU 8 showed +3.4%; no robust cold gain is claimed. Tiny realistic hover
was 0.285 / 0.301 ms (+10.0% paired, 16/41) on CPU 9 with the same direction
on CPU 8. This optimization does not accelerate every editor operation.

Reference commands (replace `BASE`/`CANDIDATE` with the fixed image paths):

```sh
taskset -c 8 python3 tests/Performance/editor_latency.py --baseline BASE \
  --candidate CANDIDATE --case realistic --case flat400 --samples 21 \
  --output artifacts/benchmarks/editor-shared-lexemes/paired.json
python3 tests/Msync.EndToEnd/lsp_lexical_projection.py --baseline BASE \
  --binary CANDIDATE --work .temp/editor-lexical-check
```

## Generation-owned token wire values (2026-12-01)

Full semantic-token projection now retains the canonical writer-produced UTF-8
number array, not a parsed JSON document. The protocol writer copies that
immutable outbound value directly into its existing response buffer. Each reply
still receives a distinct `JsonValue` parent wrapper; no mutable JSON node or
buffer is shared across response envelopes. The constructor accepts integer
tokens only and produces its own bytes with the platform serializer, so raw
writing avoids validating/reformatting a value already owned by that writer;
it is not an input-JSON fast path. No custom transport or handwritten number
codec is added.

Delta-capable documents retain current/prior integer snapshots under the same
generation contract. Inserted delta data uses the same outbound value while
result IDs, close/reopen identity, UTF-16 locations and cache lifetime remain
unchanged. An unnegotiated full-only client retains no extra integer cache.
The owning semantic-token span records actual encoding build/reuse, bytes and
delta inserted/removed work; framing/transport ownership remains on the event
loop. Exact Native AOT benchmark and compatibility receipts are in
[semantic token encoding](../benchmarks/editor-token-encoding-20261201.md).

## Single occurrence queries (2026-12-01)

A hover lookup now selects one covering lexical/semantic occurrence directly
instead of constructing and sorting the general full occurrence projection.
Semantic values still replace an equal-span lexical value; the shortest covering
span wins, with start ordering for equal lengths. Only the selected concept view
needs presentation. Full enumeration keeps its existing lazy, immutable owner
and ordered values. No additional cache, analysis generation or public API is
introduced; keyword/null hover and JSON rendering keep their established paths.
The owning hover observation carries the request's source offset, selected
source range, kind and allocation. Actual Native acceptance, unchanged Unicode
and cancellation/source contracts, and the rejected typed-response alternative
are recorded in [single-match hover lookup](../benchmarks/editor-hover-20261201.md).

## Completion resolve ownership and context selection (2026-12-01)

Completion resolve edits an independently owned clone of the parsed incoming
JSON element instead of converting it to text and parsing it again. Unknown
client properties remain intact, and no response DOM depends on the input PDU's
lifetime. The existing generation/offset data tuple, stale-generation behavior,
documentation lookup and malformed-parameter diagnostics remain authoritative.

Semantic visibility selection uses a single ordered scan: smallest containing
owner, latest visible point within that owner, then concrete observations within
that winning pair. All equal winners retain input order. `At`, `ConceptsAt` and
`Resolve` keep their public contracts and immutable analysis owner; no query
cache or document history is introduced. Actual request-owned resolve telemetry
separates input copy, semantic lookup and documentation render, records source
context and branch outcomes, and preserves the originating error. It does not
attach current-request counters to the earlier analysis span. Native A/A,
isolated counterfactuals and protocol/selection contracts are recorded in
[completion resolve](../benchmarks/editor-completion-resolve-20261201.md).
