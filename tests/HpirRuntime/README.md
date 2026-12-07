# HPIR physical runtime control

Run `dotnet run --project tests/HpirRuntime -c Release`. This is an internal
physical ABI control, not a substitute for compiling, binding, and running a
language program through the released CLI. It supplies hand-built HPIR to
isolate the executor from compiler decisions.

The main invocation goes through a fixed non-leaf call and 10,000 nested
guest calls, reading a parent field before its live mutation at the deepest
callee. It verifies value snapshots, native segment growth and reentry, exact
argument transfers, and normal returns with recording off and on. A
cancellation delivered on a nested segment transition checks failure
attribution and disposal of live stack segments. Further controls cover
the address snapshot of an indirect return destination and unaligned narrow
pointer arithmetic/access. The profile and timeline assertions check actual
growth and call-site source context. The heap controls include independently
measured allocation, reuse and tracing, and collection at a physical call
with a suspended caller's exact root, a transitive edge, a heap interior
borrow, and a non-heap stack borrow. The integrated control checks that only
the live heap objects survive and that the source-attributed collection
record reports the actual work.

The typed text control holds a live reader behind a gate while the program
constructs a nullable-test future. A real stdout write must complete before
the reader is released. It then reads an exact Number from a hexadecimal
line or returns the EOF alternative, without rereading the same completion
or retaining its host job.

## Explicit LLVM ORC control

`dotnet run --project tests/HpirRuntime -c Release -- llvm-test` selects the
actual LLVM backend (`HpirMachineImage.Compile(..., useLlvm: true)`). It fails
if that backend is unavailable rather than counting a physical fallback.
The focused control round-trips physical artifacts and independently checks
1/2/4/8-byte unaligned writes, aliased memory across a guest call, exact narrow
argument/return writes with surrounding-byte sentinels, signed zero/subnormal/
finite-extreme/signaling-and-quiet-NaN binary64 bits, and exact logical
instruction/edge/call/import flow. One compiled image executes twice to check
invocation state, without claiming a product-wide persistent cache.
It also reuses the actual suspended-caller/interior-root collection control,
retains a three-frame host failure's original cause/source, and cancels a real
native backedge only after a preceding output effect has completed.

## Native allocation ownership

`dotnet run --project tests/HpirRuntime -c Release -- machine-allocation-test`
checks the execution-owned allocation callback through its real unmanaged ABI,
then executes the existing suspended-caller/interior-root collection journey
through an actual x64 machine image. It checks untouched first/collecting
bailouts, cleared payload, exact allocation/outcome partitioning and a one-shot
specific exception handoff. A completed output effect synchronously cancels the
next allocating call; its original source/PC remains visible and no ready
allocation or repeated output follows cancellation. The callback never owns a
second collector or retries a side effect after failure.

`dotnet run --project tests/HpirRuntime -c Release -- process-future-test`
runs a saved-image real child behind an explicit file gate in both physical and
x64 execution. It retains distinct lifted identities, aliases a ProcessSuccess
result with its input slot, and checks typed exit/success results, exact inline
projection census and one host launch. Hand-built Path records initialize all
fields; guest stack frames do not promise implicit zeroing.

## Typed FutureLift publication

`future-lift-test` checks all 219 operation/carrier combinations through physical
and default machine execution; `llvm-future-lift-test` explicitly requires LLVM.
Each case checks independent result bits, two distinct producer identities,
copied aliases, a result overlapping its original pointer/raw input, and an
indirect-null raw operand that must remain unread on the pending Either branch.
Actual node/dependency/raw-result and heap-object census must match. A real output
effect synchronously cancels the next lift: its original source/PC is retained,
with no published node or repeated output after cancellation.


`future-number-probe-test` runs the serialized Number probe ABI on physical and
x64 execution (`llvm-future-number-probe-test` selects LLVM explicitly). A
gated line remains pending until stdout confirms the first probe returned.
The second probe reads either a published text line or a materialized Number.
The fixture checks bit-exact results including signed zero and NaN, untouched
scratch on invalid/EOF/pending input, and the original projection operation
tag and per-attempt telemetry outcome.
