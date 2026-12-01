# 0.9.6 HEAD optimization review

Reviewed the integrated working-tree performance changes on 2026-11-30,
against `5494aa8b`. This is a source and contract review, not independent
performance acceptance; the paired Native AOT journeys own the latency claim.

## Assessment

No substantive correctness or compatibility defect was found in the reviewed
changes:

- The HPIR decoder keeps its packed 21-byte, little-endian wire representation,
  table bounds, non-seekable stream handling, and structural validation. Bulk
  reads do not mix with character-buffered BinaryReader operations. Instruction
  decode failure retains the artifact owner and original cause.
- The x64 Number fast path accepts at most 15 decimal digits and preserves
  signed zero. Every failed guard exits at the original call instruction before
  writing guest state or incrementing the successful inline counter. General
  syntax and invalid input retain the original service's diagnostics.
- The direct NativeString Path projection implements the authoritative
  `HpirPathValue.NativeText` rule: local preferred spelling when present,
  otherwise raw text. It does not resolve or reconstruct path context.
- Dense SCCP field storage preserves lazy lattice identity and unknown states.
  The return-node cache stores only syntactic source-template information;
  caller-sensitive points-to results still iterate normally. KnownBoolean in
  that traversal depends only on source literals and logical negation.
- Editor seeds remain private to a document analysis revision, with detached
  query facts and transactional suffix work. Existing rejection gates for
  mutation, singletons, standard modules, inspected invocation graphs, and new
  template instances remain in force. Current-source navigation remapping
  occurs at the existing joined analysis boundary.
- LSP reply serialization stays owned by the protocol event loop. A shared
  JsonElement backing immutable completion ranges does not violate JsonNode's
  single-parent constraint; each candidate still receives its own JsonObject.
- Scoped file-sync workers preserve bounded staged-file ownership and ordered
  publication. A worker-start failure leaves the current stage with its caller,
  whose existing catch closes and abandons it. Submitted task failures are
  captured in Tasks, pending files are observed before worker completion, and
  workers are joined before their queue is disposed.

## Telemetry correction

The initial return-cache patch used `CompilationTrace.Metric(..., 1)` for
each hit. Metric is assignment, so repeated hits in one owning span were
reported as one. This was corrected during review: the cache accumulates hits
when recording is enabled and reports once in the owning
`compiler.semantic.body` finalizer, including a failed analysis. Source review
of that correction found no further issue; the final integrated recording owns
its runtime confirmation.

No production changes were made by the reviewer. Expensive builds and timing
were deliberately left to the existing measurement owners.

## Second-pass review against `68e4fc0b`

The current lazy EarlyCSE/DSE, heap, bounded String, and linked map patches
were also reviewed. No concrete semantic defect was identified in those
changes:

- EarlyCSE constructs an owned MemorySSA only at the first actual
  cross-generation candidate, over the surviving CFG-preserving IR. Prior
  removals therefore need no updater. Supplied MemorySSA retains eager
  incremental maintenance and caller ownership. Subsequent erases use the
  newly constructed updater.
- DSE admission uses the same unordered-store predicate as its represented
  elimination rules; none of those rewrites can fire without a candidate.
- The heap borrow-owner cache stores only the most recently resolved live
  extent and resets after every sweep. It retains the existing padding and
  one-past ownership convention rather than broadening root acceptance. Small
  free-bin dispatch preserves the prior smallest-available fitting-bin order.
- Short String comparison uses the host's UTF-16 ordinal equality/prefix
  semantics, not scalar ordering. Size mismatch, empty, matching loop
  exhaustion, and mismatch all retain the correct ZF until Boolean writeback.
  The bounded loop falls back before writeback for long comparisons.
- B/B+ linear key scans operate on the actual linked representation. Under
  the documented stable StrictOrder invariant, lower-bound and upper-bound
  choices match the existing unique-key pages. Direct B+ query descent
  removes an unused mutation path without changing page identity. The
  nearer-end `_Chain::at` traversal still returns Null when an index is
  fractional, nonfinite, negative, or out of bounds.

The proposed Heap constructor tweak was removed by its owner after its
measurement/acceptance case was found not to execute that path. No performance
claim is inferred for it.

The subsequent adjacent-owner-cache extension checks the next entry of the
existing ordered live-object index, not an inferred adjacent native block.
Its candidate extent uses the same ownership check as binary lookup, and its
base/index state resets with every collection. No concrete defect was found.

### Guarded constant-divisor remainder

The numerical remainder patch was reviewed once visible. Its prologue constant
scan only selects candidate specializations: actual divisor bits must match
at execution, so mutable/aliased slots still fall back correctly. FP-to-signed
integer round-trip guards reject NaN, infinity, fractional and out-of-range
dividends without changing either FP operand used by system `fmod`. Negative
2^63 is valid; positive 2^63 takes the system path. Unsigned magnitude handles
the signed minimum. A power-of-two mask or unsigned reciprocal multiply with
one correction computes a remainder smaller than a divisor of at most 2^63;
its signed conversion is therefore valid. The original dividend sign is
restored, including negative zero. Modified general registers and xmm0–2 are
volatile on both supported x64 ABIs. The original total opcode counter and
the new integer/system counters describe exclusive execution decisions.

An independent inexpensive arithmetic model using Python integer arithmetic
and system `math.fmod` compared binary64 output bits for 50,000 represented
integer dividend/divisor pairs (seed 503) over the guarded magnitude range;
all agreed. This checks the reciprocal arithmetic, not emitted-code execution;
the runtime owner's real machine journeys remain responsible for the latter,
including exceptional values, divisor mutation, and telemetry outcomes.
