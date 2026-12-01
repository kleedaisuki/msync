# Native inline allocation over the owned guest heap

## Selected mechanism and measured workload

The remaining sparse numeric cost includes 32,768 genuinely retained mutable
row objects. Their identity cannot be removed by a local allocator rewrite.
The old generated `AllocateObject` enters the managed allocation callback for
each object, even when it only consumes existing active-slab capacity. The
selected x64 emitter performs that common allocation directly. It also uses
the same path for Process projections and FutureLift cells rather than adding
a separate representation for deferred values.

This changes allocation work, not the language, object count, heap policy,
collector, lifetime or artifact format. Existing native callbacks still own
reservation, free-list reuse, collection handoff and allocation failures.
There is no new external library or script at runtime.

## Ownership and the native lease

```text
actual allocating callback
  -> register the execution's window with the current heap
  -> publish active slab, remaining collection budget and reuse-bin mask
  -> generated native allocation consumes active-slab bytes
  -> managed heap mutation invalidates the reuse mask
  -> next actual allocation uses the existing callback and refreshes the window
```

The active slab's `Used` is authoritative, not a cursor copied back on exit.
The heap owns base allocated bytes plus the native budget delta; its ordinary
`WantsCollection` decision includes both. Pending bytes commit before heap
mutation, collection, owner switches and disposal. A deferred-collection lease
invalidates the window when entering and leaving that policy. Untracking the
window before freeing machine state prevents a session heap from retaining a
pointer into a completed submission's native state.

There is no snapshot refresh, epoch check or flush at an ordinary machine
reentry. The original owner reference-equality fast path is retained.
LLVM receives no window because its emitter does not consume this x64 lease.

The generated path handles fixed payloads up to 128 bytes and clears exactly
the original payload, including odd tails and zero-size objects. It refuses to
bypass a fitting reusable block: the 32-byte class checks all bins, 48 checks
48/64/general, 64 checks 64/general, and larger extents check general only.
Budget exhaustion, missing active slab, available reuse or insufficient bump
capacity uses the existing callback at the original call PC. Cancellation is
polled before mutation. Collection still occurs only after the canonical
executor has adopted the native cursor and root map.

## Sink-neutral observations

Actual function emission reports `allocation.inline_bump_sites`. The existing
native import-hit counters already count each completed allocating import.
The recording-enabled callback records successful allocations at that exact
import site. Their difference is the exact native-bump count; no fourth
counter slot or extra disabled-path counter stores are needed.

The function census publishes `machine_allocations_inline`; the existing
source-bearing `vm.native` row publishes `native_inline_bump_allocations`.
Object, payload and physical extent statistics include those exact native
allocations. Native reservations and reused objects remain attributed to the
callback. Existing callback-ready, no-heap, collection and failure counts keep
their meanings. The fast path adds no new failure producer; concrete allocation
causes, code, function and original source remain at their existing owner.

## Isolated Native AOT results

Linux x64, SDK 10.0.403/runtime 10.0.14, CPU 14, fresh processes, telemetry off,
unchanged detached artifacts and independent exact output. The reference is
combined executable `664b81158bde…`. The measured uniform x64 implementation is
`3bf64aac2c27…` (v6). The final overlay's subsequent one-line change only omits
the unused LLVM lease; it does not change x64 allocator emission or accounting.
Final combined-release measurements belong to the parent release acceptance,
not these isolated comparisons.

Thirty-one seeded A/A/B blocks, one million loop iterations:

| Actual typed journey | CPU p50 before → after | Paired CPU / wall | A/A CPU | Faster CPU pairs |
|---|---:|---:|---:|---:|
| Object creation and mutation through an alias | 107.772 → 61.710 ms | **−45.00% / −44.51%** | +1.62% | 31/31 |
| Range materialization and iteration | 143.929 → 103.889 ms | **−26.44% / −26.15%** | −3.78% | 31/31 |
| Distinct Process projection and lift cells after one real child exits 7 | 653.173 → 550.143 ms | **−15.06% / −15.34%** | −2.06% | 30/31 |

The sparse numeric application has −10.35% paired CPU / −10.01% wall with
A/A −5.34% / −4.22%. Its stronger causal work result is 52,723,672 →
42,564,633 recording-off simulated instruction reads (**−19.27%**).
The complete sparse allocation/reservation/reuse/collection/root/edge census
is identical; the managed-ready callbacks fall 32,082 → 1,400 and the other
30,682 allocations execute directly.

Pointer-rich controls are retained rather than extrapolating sparse gains:

| Frozen workload | Whole-process simulated Ir change | Independent balanced 32-pair CPU / wall |
|---|---:|---:|
| Ordinary Set | +0.62% | −5.91% / −5.20% |
| Broad-expiration Set | +0.47% | Not repeated in this two-arm cohort; three-arm result −0.57% / −0.66%, A/A +0.86% / +0.49% |
| B+ inventory | −0.27% | −1.37% / −1.42% |

The three-arm B+ screen's +5.14% CPU does not reproduce in the independent
balanced cohort. The separate v5 Set screen's +7.09% also does not reproduce
in its independent 32 balanced pairs (−0.27% CPU / −0.43% wall).
These are separate cohorts, not pooled samples or a universal container gain.
The small additional pointer-rich instruction work is a real trade-off,
despite near-parity or faster observed invocation timing.

### Final explicit LLVM control

Final executable `b41dfc48c3a15…` passes all thirteen source/object/bound/
staged/detached type journeys in off, auto and explicit LLVM. Its cold
activation supplies no unused x64 allocation lease to LLVM. The provider in
both warm controls is the exact Jammy LLVM sidecar `5713befe9e7b…`.
The first sixteen balanced Process 1M pairs still show +3.63% CPU / +3.62%
wall, so removing that lease alone does **not** explain the timing observation.
Thirty-two separate warm A/A/B blocks repeat to +1.01% CPU / +1.17% wall,
against A/A +0.50% / +0.41%. The separate final combined-image control is
[reported independently](crosscut-performance-20261201.md#combined-semantic-graph-and-x64-allocator-image-c3080c857b92).
Do not pool the two executables or call the initial sixteen-pair row a
repeatable material warmed Process regression.

## Discarded synchronization and accounting designs

Refreshing the snapshot at every native reentry removes 19.3% of sparse
instructions but adds 2.63% whole-process instructions on ordinary Set.
An epoch does not solve enough of that work. Actual Set self attribution
finds 1.825M instructions in the new Enter wrapper, 1.118M in Flush, 0.816M
in OpenWindow and 0.599M in Refresh. Those operations, not guest tracing,
cause the loss. Moving ownership and budget accounting to actual heap mutations
removes the per-entry machinery rather than adding workload-name thresholds.

An object-only allocation path makes Process's existing callbacks more expensive
without optimizing its cells. The uniform allocator corrects that asymmetry.
The proposed fourth per-instruction counter slot is also discarded: actual
native import hits and successful callback events already provide exact
source-bearing accounting.

## Correctness and recovery evidence

All four frozen sparse/Set/broad/B+ native oracles retain exact calls, HPIR
instructions, native entries, object/payload/reservation/reuse and physical
extent counts, collections, traced roots/edges, borrowed matches and reclamation.
The generated-code check executes 40,000 odd-size cleared objects, actual
collection and reuse, and exact census coverage. Existing callback tests retain
captured failure, one-shot handoff, cancellation and suspended-caller roots.

The independent actual persistent REPL journey exercises native allocation,
physical session allocation, later native FutureLift, owner disposal, retained
aliases and later schema adoption. E0300 preserves the original `<repl:1>`
source range and excerpt when a later submission invokes the failure, then a
valid submission returns 42. The retained alias remains 21, earlier text and
the new schema survive subsequent collection, and the child still reports 7.
The exact submission stream, JSONL trace and output are retained in the
acceptance directory. An independent review is
[recorded separately](../../artifacts/reviews/native-allocation-window-20261201.md).

The strengthened persistent fixture records 270,067 allocations: 190,172
inline, 3,273 successful native callbacks and 76,622 physical allocations,
with fourteen collections. The same-directory independent control preserves
all eighteen selected logical/heap/GC/reuse metrics exactly, including
742,456 traced edges, 493,289 queued objects, 267,808 reclaimed objects and
9,860 reused allocations. It also checks native → physical Scope allocation
→ native FutureLift within one owner in submission eight.

The first comparison used different working-directory names and therefore
captured different Path-anchor String extents outside the function allocation
census. Its initial 16-byte live-size difference shifted subsequent collection
positions. Reusing the **same cwd**, not weakening the equality gate, removes
that difference. This fixture context belongs among controlled allocation
inputs even when the user source never explicitly prints its cwd.

## Receipts and prior work

`artifacts/benchmarks/heap-inline-allocation-20261201/` contains the exact
immutable ten-file production overlay and SHA-256 manifest, native comparison
samples, compressed recording-off profiles, source-bearing census recordings
and actual persistent failure/recovery receipt. `v6-report.json`,
`v6-types-1m.json` and `v6-containers-balanced.json` retain the distinct cohorts.
The fully typed drivers are retained with the receipts; they are development
infrastructure, not product dependencies.

The mechanism follows established inlined allocation practice, not a new
collector. Native AOT's
[pinned fast allocation helper](https://github.com/dotnet/runtime/blob/v10.0.14/src/coreclr/runtime/amd64/AllocFast.S)
separates allocation-context consumption from its slow allocation helper.
The [MMTk integration guide](https://docs.mmtk.io/portingguide/perf_tuning/alloc.html)
explains why the fast path is inlined and carefully synchronized at slow paths.
[Immix](https://www.steveblackburn.org/pubs/papers/immix-pldi-2008.pdf) studies
contiguous allocation and reclamation for mutator performance. This change
keeps msync's existing nonmoving collector and free-list policy; its measured
benefit does not require adopting Immix or moving guest object identities.
