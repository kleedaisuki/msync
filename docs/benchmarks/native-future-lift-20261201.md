# Native FutureLift graph publication

## Representation and ownership

Both native emitters publish the existing typed Future DAG; this is not a new
carrier or a completed-Task deduplication cache. Ready input is a raw scalar,
Deferred is an exact dependency pointer, and Either has independent pointer/raw
lanes. A nonnull Either pointer remains a dependency even if that cell is already
Ready. LLVM conditionally reads the raw lane only when its pointer is null: an
unselected raw operand can legally be an indirect location whose pointer is null.
A branch/phi, rather than an unconditional load/select, preserves that contract.

When a mixed carrier has no dependency, the native path exits at the original
import PC before allocation or writes. The canonical owner evaluates Number/Bool
and writes the existing raw-result out-parameter. For a graph, inputs are captured
before allocation; the existing owning callback allocates a cleared cell using the
producer-admitted layout. Heap-unavailable, collection, failure and cancellation
retain their original-PC handoff. Dependency/raw fields and operation initialize
before publishing an aliased result. Pending graph publication never demands its
producers or changes their identities. The unsigned layout admission/allocator
checks remain intact.

LLVM and x64 static emission report `future.lift_graph_sites` and
`future.lift_raw_bailout_sites`. Existing three-slot instruction counters retain
actual left/right nonnull dependencies; runtime census reports
`future_lift_nodes`, `future_lift_dependencies` and `future_lift_raw_results`.
No per-operation observation work is emitted when recording is disabled.

## Independent acceptance

The shared `HpirFutureLiftChecks` covers 219 valid operation/carrier combinations:
all 17 supported operations, Ready/Deferred/Either modes with null and nonnull
Either states, Number/Bool layouts, two independent producers, an alias copy,
result/input aliasing, exact demanded bits, guarded indirect raw operands and
actual node/dependency/raw census. Physical, x64 and explicit LLVM use the same
independent oracle; ScalarIsNull correctly distinguishes a completed deferred
scalar from the raw null tag. LLVM passes this matrix in Native AOT as well as CLR.

The actual process gate checks pending Number/Bool lenses, two lifted identities,
one real child, aliases and no observation before its gate opens. Cancellation
occurs after exact `ready\n` output and before FutureLift at PC6: the original
source/range and cancelled outcome remain, only the one source cell exists and
no lift node publishes. An independent missing executable is observed through an
already-published lifted graph with the same Win32 cause and source20..56 as the
physical owner. A 65,536-iteration real process graph checks actual collection:
65,537 nodes, 131,072 dependencies and eight collections exactly match physical;
LLVM takes eight collection-required original-PC bailouts. Callback no-heap,
one-shot managed failure, recovery and cancellation handoff controls also pass.

## LLVM total-process counterfactual

A single isolated Native AOT executable has an emission-only test switch; this
switch is absent from production. Both lanes use the same frozen bound artifact,
LLVM22.1.8 sidecar and exact process-output oracle (7×the supplied count). Nine
alternating independent process pairs run on CPU8 after an uncounted warmup.
All times include process startup, artifact read, native setup, execution and a
real child. The uncached route also includes IR/O2/native code generation.
Cached lanes have separate primed directories because the isolated test switch
is deliberately outside production cache identity; no cross-variant object is
mistaken for a valid comparison. Production has no such switch and new emitter
code invalidates older objects through the existing Runtime MVID identity.

| Iterations | Uncached off→graph CPU p50 (ms) | Uncached paired CPU | Primed object off→graph CPU p50 (ms) | Primed paired CPU |
| --- | ---: | ---: | ---: | ---: |
|8,192|75.885→81.794|+7.79%|27.523→25.352|−8.34%|
|32,768|90.480→89.503|−6.65%|44.920→40.284|−11.82%|
|100,000|138.719→117.743|−18.50%|97.390→80.581|−19.32%|
|1,000,000|934.964→699.072|−25.18%|883.856→647.262|−26.71%|

The short uncached regression is retained: richer native publication costs more
to compile, so a hot execution win is not a universal first-launch improvement.
The default cache and the explicit `MSYNC_JIT_CACHE=off` route are distinct.
There is no change to default x64 versus LLVM selection, HPIR/HIR formats, future
identity or scheduler/admission semantics. These mechanism measurements are not
a whole-product aggregate speedup. Host-built evidence is Linux x64; it is not
native ARM64/Windows verification or a glibc2.35 release-baseline receipt.

Raw Native AOT proof, complete before/after source, frozen artifact and process
pairs are under `artifacts/benchmarks/native-future-lift/llvm/`; x64 controls remain
under the sibling `evidence/`. The parent combined-package gate owns final image
identity and actual release-platform acceptance.

The production, toggle-free DLL checkpoint separately compiles cleanly and passes
the official `llvm-future-lift-test` entry (219 cases plus original-PC cancellation).
Its Runtime SHA256 is`75b27e38351c…`, Core`f093138cbbc2…`; copies and logs are retained
under`llvm/production/`. This identifies the FutureLift checkpoint before the
parent's subsequent exact numeric-lowering overlay, not the eventual combined
release image. Remaining FutureMath, guest callback math and text-observation DAG
forms retain their canonical owner; the 17-operation claim is specifically the
producer-admitted `FutureLift` family, not every HpirFutureOperation enum member.
