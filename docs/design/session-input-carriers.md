# Session input carriers and stable mutable storage

## Why the prompt boundary needed a real carrier

The existing named prompt returns the same deferred `String?` as `io.read_line`.
The producer already forwarded it through the typed guest call, but the saved
REPL binding accepted only a direct native-read spelling and observed its Text
at the store. A wrapper therefore failed with `E0400`; broadening that whitelist
would have moved a wait to the declaration rather than fixing the representation.

A selected Text slot now carries a ready String address or an actual Text
completion in the same pointer lane. For nullable Text, that lane is the union's
existing pointer offset. Stored loads, direct arguments/returns, PHI/select and
captures preserve the address and ready/pending tag. A null/type predicate is a
typed Bool projection; a branch owns its Boolean demand. Regex and other strict
text consumers use the established Text owner. Transport and publication do not
become implicit observers.

Session stores and loads are edges in the existing Text result worklist, not a
second repeated whole-program analysis. A selected capture uses the producer's
actual field declaration and payload offset; it never infers an object header
from an interior field address.

## Input completion and the foreground reader

```text
admit Input -> store completion -> execute subsequent guest effects
                                  |
                         retain reachable dependencies
                                  |
                         join host Input at handoff
                           /                  \
                    success                 fault/cancel
                       |                         |
             publish already-read Text      retain original receipt
             into the same completion       and original source
                       |
             normalize only final matching Input slots
                       |
             accept exact ready storage facts
```

The handoff waits for host reading to finish before the REPL editor borrows the
terminal again. It does not demand Text, parse a dependent Number/Bool, or run
additional I/O. Successful raw input can be published by its owner just as an
inline-ready read is published at admission. This preserves the established
ready-after-submission behavior without blocking a later guest effect at the
Text store. All aliases share the same completed Text allocation. Publication
reads the final slot binding after the join, so a ready reassignment is not
replaced by an older admission. True aliased globals unwrap their canonical
field address before accessing raw/union lanes.

The compiler's existing physical observation pass collects exactly the slots
normalized by the input owner. Only those Input annotations are retired;
sticky Process/FileRead carrier facts remain unchanged. No second linear scan
or duplicate String observation occurs on a no-input submission. The publisher
also returns immediately when this submission has no tracked Input cells.

## Mutable scalar geometry

A delayed conversion can reach an initialized Number/Bool cell or an existing
Object field before its actual observer. A future tail cannot be appended to
an already-allocated object: old closures and borrowed member addresses still
point to that exact storage. Session mutable scalar cells and user Object
Number/Bool-capable fields therefore reserve their completion tail on first
materialization. Raw payload offsets do not change.

Reservation and selection are distinct. Tail ordinals use the full, sorted
reserved field list, so selecting field 1 before field 0 cannot change either
address. Unused tails are zero. Only current or inherited readiness-selected
fields use mixed scalar execution; an ordinary ready field retains its plain
load/store path. The exact selected `(layout, ordinal)` facts survive later
submissions and seed the existing producer readiness/capture analysis.

This reservation is session-only. Standalone source/object/bound numeric record
layouts are unchanged. Each reserved logical lane costs eight bytes; allocation
alignment can increase the actual block reservation by a larger quantum. Scope
presentation describes reserved offsets from the first allocation, not only
fields selected in the current image. Without a display frontier it performs
`TryReady` or returns `RequiresDemand`, rather than reading a stale raw payload
or demanding a pending conversion during semantic refresh.

Native builtin records use a separate structural interning domain. Their fixed
sizes/offsets remain exact even when a user Object has the same named fields.
The compiler never silently enlarges a native schema. The original user-layout
interning domain and its identities are preserved across metadata forks.

### Geometry proofs across prompt generations

Readiness seeds retained scalar fields even when their allocating body is absent
from the current image. A selected field therefore need not have an LLVM
`PhysicalStructs` entry in that image. Session display admission first checks
current reserved ordinals, then the retained logical-to-physical mapping and its
`ScopeLayouts` field completion offset. These are the same stable physical
offsets used by presentation; querying a dormant field must not reconstruct an
LLVM type or infer its extent from a different generation.

The release regression is `wc(./inside.txt)` followed by a file write and a fresh
ready Object. `wc` constructs an ordinary user Object with stable reserved
scalar tails. Looking only at current reservations crashes on an absent producer
struct or falsely rejects the later ready Object with `E0400`. Inherited
presentation geometry is the proof that those tails remain stable. Telemetry
records `session.scope_fields.stable_geometry` and
`session.field_geometry.inherited_hits` at HPIR selection.

The readiness graph retains its conservative opaque-storage exposure for old
captured aliases. A dynamic callable's ABI is `[descriptor, ..valueArguments]`:
only indices one onward feed `callbackParameters`, matching `GuestCall` and the
callback's actual formal parameters. Pooling the descriptor as an argument made
historical `wc` fields taint an unrelated Number callback through an opaque
Function load and incorrectly reject `ranges.transform`. Captured field reads
and actual pending value arguments keep their existing edges; an open call's
result keeps its existing deferred source. The owning readiness trace records
`flow.callable.argument_edges` and `flow.callable.descriptors_excluded`.

A scalar completion can retain FileRead just as it retains Input, even without
any named Text slot. Both owner admissions therefore use the same
`mayRetainText = textSlots.Count != 0 || futureFields.Count != 0` predicate.
Restricting FileRead admission to named Text slots leaves a later retained
Number/Bool conversion without its work owner. The session's existing typed
dependency walk already retains that file work through Object fields and
aliases; no runtime null fallback is needed. Selection reports
`session.text.may_retain` and the specific `session.file_read_owner` /
`session.input_owner` decisions.

For the distinct private-display-only lane, dropping a logical layout mapping
also retires that layout's deferred-field facts from the *next generation*.
Current submission facts, completion/work ownership and display-frontier flags
remain unchanged. This clone/prune occurs only when private presentation changed
the retained layout map; `session.future_fields.presentation_retired` records its
work. The focused real CLI regression lives in
`tests/Msync.EndToEnd/repl_shell_journey.py`; stable pending mutable fields and
captured aliases are additionally exercised by `session-fields-test` and
`session-scope-retention-test` in `tests/HpirPipeline`.

## Host jobs, heap roots and source ownership

A scalar completion may be the only remaining owner of Input/FileRead after a
Text name is shadowed. Retention follows the typed scalar graph and pending
concat operands without parsing, waiting or presenting values. Selected Scope
and captured-cell roots are reached through declared heap pointer/borrow edges,
with each owner visited once. Owner resolution reuses the heap's slab/object
index without marking objects or changing borrowed-owner caches. Its bounded
lease invalidates the index snapshot before later publication allocations.

The original parser operation, not a later demand statement, owns conversion
failure. Retained Number/Bool text projections reuse their existing header's
operation-specific integer lane for a session diagnostic-origin token. The
session interns source range, function name and instruction, never a trace sink
or source excerpt. The canonical parser reports original `E0300`, text/hints
and source while telemetry separately retains the executing owner context.
See [retained scalar origins](retained-scalar-diagnostic-origins.md).

The distinction between non-strict transport and a strict observer follows the
future semantics described in [Mul-T](https://people.csail.mit.edu/riastradh/t/halstead89mul-t.pdf):
passing, returning and storing a future preserve it, while a value-dependent
operation performs the touch. LLVM's [PHI and select contracts](https://llvm.org/docs/LangRef.html#phi-instruction)
likewise require carrying a value's complete selected physical representation,
not copying only the raw lane of a deferred value.

## Evidence and observability

`HpirSessionInputChecks`, `HpirSessionMutableFieldChecks`, `HpirInputWorkChecks`,
`HpirSessionDependencyChecks`, `HpirTextBoolChecks` and `HpirSessionOriginChecks`
exercise focused source/runtime journeys. The real installed CLI path is
`tests/Msync.EndToEnd/stdlib_stdio_journey.py --tty` and
`named_prompt_journey.py`, including exact UTF-8/Tab data, nullable EOF,
Ctrl-C, an earlier-REPL-source decoding failure and same-session recovery.

Producer telemetry records reserved/selected fields, inherited readiness seeds,
Text arguments/captures, typed predicates, condition demands and builtin layout
cache/domain decisions. Runtime spans distinguish host handoff, raw Text
publication, dependency traversal, retained failure revisits and scalar parsing.
Work counts attach to those actual decisions; recording-disabled paths avoid
observer dictionaries. Timing receipts must identify the exact immutable image:
predecessor `817585917d8c` already passes the original named prompt PTY, but does
not include the later mutable-field compatibility closure.

## Frozen continuation acceptance and remaining boundary

The 48-path production manifest at
`artifacts/benchmarks/latency-continuation/session-input-compatibility/source-freeze.json`
identifies the coherent managed snapshot, including `LlvmHpirLowerer.Futures.cs`
(`ForwardsText`, SHA-256 `746bc817918b5b13d0e4697be1def2b3a55b7eedd7546b9f47e6a72781a69349`).
The actual managed CLI matches frozen `f008b9f7e47c` stdout/stderr/status on
eight prior choose/Bool/Number/captured binding journeys and passes all four
maintained `repl_state_journey.py` `input-scope-*` cases. Physical O0/O2 tests
separately retain an existing Object field and a captured-only Scope through
`Function.env`, admit input before the gate opens, and observe exact 41 later.

A stricter mutable scalar captured by an earlier submission remains rejected:
`let access = { let n = 1; object { set: fn { n = io.read_stdin() as Number; null },
get: fn { n } } }; null`, followed in a later submission by `access::set()`.
Frozen `f008b9f7e47c`, `5288ccc9821f` and the coherent managed snapshot all report
the same producer `E0400`, `store through LlvmArgument`, at the earlier setter
source. This is not an admitted field path or a regression: the retained
mutable-scalar capture proof is still absent. The actual CLI differential is
recorded in
`artifacts/benchmarks/latency-continuation/session-input-compatibility/captured_compare.json`; apparent trailing
`41` output after rejection is the REPL parsing remaining input as a later
expression, not successful execution of the rejected setter.

The combined installed Native image `7d635955e2bae857c66c011b203882d61cfb8b71f4d1d8472180cd6b5dae2ad1`
passes the complete original `stdlib_stdio_journey.py --tty`, the extended
named prompt journey (nine actual PTY rounds, EOF, Ctrl-C, failed-byte earlier
source and retained Number/Bool parse origin/hint/recovery), all four maintained
`input-scope-*` CLI cases, and all eight byte-exact f008 differentials. CPU 3
absolute p50 was 6.403 ms declaration-to-prompt, 2.273 ms submitted-line-to-REPL
handoff and 3.818 ms later regex observation. These are service latency
observations, not improvement ratios against an E0400 baseline. Raw receipt
logs and compressed sink-neutral telemetry are in
`artifacts/benchmarks/latency-continuation/session-input-compatibility/`.
