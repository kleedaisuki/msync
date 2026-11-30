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
