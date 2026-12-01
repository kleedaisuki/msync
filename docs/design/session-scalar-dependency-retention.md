# Session scalar dependencies behind scopes and captures

An initialized persistent scalar lane can keep a pending Number/Bool node
without observing its value. Direct bindings are not the only roots: an old
Object field or closure environment can own the same node after the original
Text binding has been replaced. Cleanup must retain the node's Input/FileRead
admissions before handing the foreground reader back to the terminal.

The producer's session metadata distinguishes selected scalar bindings from
selected scope/capture carriers. Ready storage keeps its original payload ABI;
reserved completion-tail offsets belong to the concrete layout from its first
allocation. The producer's scope descriptors also describe mutable capture-cell
layouts. No runtime type rediscovery or presentation is used to infer a tail.

When admitted work exists, direct roots and reachable descriptor fields share
one iterative `HpirFuture.SessionRetention` walk. It follows pending scalar
edges, including a third math dependency; Text projections lead into Text
completions. Only Input and FileRead jobs are marked retained. A pending concat
follows exactly the children selected by its pending mask. Ready values, raw
ready-text operands, host jobs and Process handles are never interpreted as
other scalar/Text headers. Shared dependency identities are visited once.
This traversal neither waits, parses, presents values, nor runs a collection.

Scope/capture reachability is enabled only by `HasScopeCompletions`, with the
existing outstanding-work gate. It starts at initialized session cells and
statics, follows the actual layout's exact and borrowed reference offsets, and
visits each resolved allocation once. This includes Function environments and
borrowed interior addresses into captured cells. Each allocation's element
cardinality and stride apply; a negative lexical-site cardinality denotes one
session record. Descriptor completion fields seed the same dependency walker.
The owning phases report roots, objects, physical reference locations, fields,
pending fields, shared visits, nonheap references and retained work counts.

## Read-only owner lookup and index lifetime

`HpirHeap.SessionReferences` reuses the heap's slab/object indexes and nearest
owner lookup. Its allocation-extent and one-past policy matches `MarkBorrow`.
It does not set marks, enqueue GC work, update borrow-owner caches, or contribute
borrow counts. Crucially its lease invalidates only index validity flags/count
on exit: owner-completion Text publication may allocate afterward. Leaving an
allocation snapshot active would let a later collector miss those new objects.
The workspace itself remains reusable, and the next collector builds its own
current snapshot. No collection is added to ordinary submission cleanup.

## Focused acceptance

`HpirSessionReferenceChecks` verifies exact/interior/padding/one-past ownership,
foreign references, lexical-site and repeated-element cardinalities, unchanged
mark/borrow state, and successful GC lookup of an allocation made **after** the
read-only walk. `HpirSessionDependencyChecks` verifies a derived Number retains
its Input after its original Text slot is shadowed and collected, then demands
exactly 42 after host handoff. It also checks concat masks, Bool/FileRead,
third math dependencies and Process/host boundaries.

With the actual frozen managed CLI assemblies,
`HpirSessionScopeRetentionChecks` passes O0/O2 for an existing Object updated
with a genuinely pending `read_stdin() as Number`, and for an Object reachable
only through closure environments. A later guest effect occurs before input
completes; only terminal handoff waits. The next submission observes exactly
41; physical Object presentation also preserves a neighboring ready field 7.
No scalar parse occurs during retention/handoff.

The stricter mutable-scalar-only cross-submission closure probe is separate.
Actual CLI comparison of f008, 5288 and the current image gives the same E0400
`store through LlvmArgument` at `<repl:1>:1:46`: this is a pre-existing unsupported
session path, not a Runtime regression. The standalone source-file form can
execute and print 41, but that is a different boundary from retained session
capture and does not establish cross-submission support. The optional
`RunCapturedScalar` fixture is not called by default acceptance and no production
change was made for it. Receipts and hashes are in
`artifacts/benchmarks/cache-continuation/input/` under `scope-retention-*`,
`captured-scalar-cli-compat.json` and the separate producer-gap log; isolated
probe setup is `.temp/session-scope-retention/`.
