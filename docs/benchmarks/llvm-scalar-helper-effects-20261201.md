# LLVM scalar helper relocation and memory effects

## Decision

The LLVM binary64 remainder fallback loads `fmod` through the immutable helper
bank in execution state, rather than embedding its process address in IR. This
lets the same machine object be linked in a different process. No additional
invariant-load metadata or manually hoisted helper entry is needed: the matched
native probe did not establish a helper-table cost worth more machinery.

The call carries `nounwind memory(inaccessiblemem: readwrite)`, not
`memory(none)`. The floating arguments expose no guest pointer; libc may update
its own thread-local error state, but cannot mutate the guest frame or heap.
The guest language does not expose libc errno or a floating-environment API.
This gives LLVM the relevant alias boundary without falsely declaring libc
side-effect free. See the [LLVM memory-effects contract](https://llvm.org/docs/LangRef.html#function-attributes).
No fast-math flags, constrained-FP change or replacement approximation is used.

Remainder divisor hints now inspect the initial straight-line block rather than
stopping at the first nonconstant instruction. Producers interleave pointer
initialization and constants. These remain hints: every specialized execution
checks the actual divisor bits and exact integer roundtrip. Aliases, negative
zero, exceptional values and a changed divisor still take the appropriate path.

## Matched observations

Linux x64, CPU 7 affinity, LLVM 22.1.8, .NET SDK 10.0.403. Receipts, probe
sources, typed runners and assembly identities are in
`artifacts/benchmarks/mature-jit/scalar-helpers/`.

* **Native AOT helper probe:** 21 alternating samples, each 500,000 actual fmod
  calls, thread CPU time. Absolute-address p50 11.906 ms; state-table p50
  11.973 ms; median paired table change −0.38%. Every kernel result matched.
  Additional invariant metadata and entry hoisting did not establish a gain.
  This measures the helper mechanism, not complete application latency.
* **Guarded remainder semantics:** 155,155 differential observations match
  libc fmod bit-for-bit, including ±0, NaN payloads, infinity, subnormals,
  signed-i64 boundaries, random finite inputs and changed denominators. Another
  44,578 scalar observations cover arithmetic, comparisons, shifts and ordinals.
* **Actual sensor profile:** initial-block hints replace 11,999 system calls
  with 11,999 integer remainders, without changing output. Initial constants
  examined rise from 114 to 194; no whole-function analysis is added.

The following comparisons use a **managed .NET host invoking actual
ORC machine code**, not a Native AOT release CLI. Images are compiled before
timing; complete per-run heap/frame/input/output work remains included. Each
variant has eight warmups, then nine samples of three executions, in five
alternating process pairs. Each execution checks independent exact stdout and
zero failed transfers. CPU changes are medians of paired process medians.

| Isolated change | Sensor pipeline | Numeric record stream | Signal hysteresis |
| --- | ---: | ---: | ---: |
| Initial-block divisor hints | −4.8% (mixed) | −12.0% (4/5 faster) | +5.4% (mixed) |
| Honest libc call memory effects, hints held fixed | −2.0% (mixed) | +1.5% (mixed) | −11.0% (4/5 faster) |

The call-effects change exposes real frame promotion opportunities in the signal
case. The helper-only control does not show a corresponding intrinsic fmod
speedup. These isolated observations justify the simple representation and the
accurate memory contract; they do not establish an all-benchmark Native AOT
speedup or imply that the two rows can be added together.

## Integrated Native AOT continuation

`native-sensor/` retains real R5/R6 CLI profiles and an additional long Signal
comparison. Sensor stdout matches the independent frozen oracle in both native
images; both execute 11,999 integer remainders and zero system remainders. R5
already contains the initial-block hint change, so this is acceptance, not an
R6 incremental speedup. R6 additionally records 65 successful ready allocations
and no collection/failure callbacks on this particular workload.

For 2,097,152 Signal inputs, explicit LLVM with object cache filled before
timing has 11 alternating R5/R6 process pairs on CPU 7. Exact expected stdout is
checked every time, and recording is disabled for timing. CPU p50 is
396.535 → 392.216 ms; median paired change −3.44%. Wall p50 is
397.952 → 393.446 ms; paired change −3.41%. This includes native startup,
object loading/linking and complete per-run heap/I/O work. R6 integrates both
the allocation callback and scalar effects changes; this comparison does not
isolate fmod causality. Cache directories use owner-only permissions, and each
image actually populated its own object slot before measurements.
Eight of eleven pairs improve CPU. Separate recorded runs show zero executed
system remainders in both images and 38 ready allocations plus one initial
no-heap boundary in R6. No actual fmod call became faster on this input;
attributes may still change LLVM's frame promotion across the cold fallback
branch. The integrated comparison cannot separate that effect from other R6
changes.

## Native x64 allocation callback ABI

`native-allocation/` retains a Native AOT probe that links the actual
`X64.Allocation.cs` emitter into a minimal executable code harness. On Linux
SysV it verifies all four callback arguments (owner, active frame, original pc,
layout), successful result publication and one hit, plus three original-pc
boundaries: callback rejection, missing owner and pending cancellation. Every
boundary leaves the result slot and hit count unchanged; missing owner and
cancellation do not enter the callback. These are native ABI/commit checks;
heap ownership, collection and captured failure handoff are validated by the
integrated allocation journey, not simulated by this harness. Windows argument
emission follows its existing four-register C ABI but was not executed on this
Linux host.

## Exact conversion on the LLVM x64 backend

The previously measured long Signal timing gap did not reproduce under A/A
control, but the executed loop still consumed billions of instructions. On
x64, [CVTTSD2SI's hardware contract](https://cdrdv2-public.intel.com/671110/325383-sdm-vol-2abcd.pdf#page=420)
provides a cheaper exact-integer admission than guarding a generic LLVM
`fptosi`: the signed indefinite value is also the exactly representable
input −2^63. An ordered round-trip test therefore accepts that endpoint and
rejects every other invalid, fractional or out-of-range conversion. Ordinals
add their existing nonnegative domain. On other architectures the guarded
portable conversion remains. The literal divisor is still only a hint; its
actual bits are checked before using the integer modulus. The fallback stays
the same libc operation and the original dividend sign, including −0, is
restored. No guest layout, checkpoint or public floating semantics change.

One Native AOT experiment (`60b3e576cadb…`) changes only ORC IR selected
within that same executable. Each arm uses a private prefilled cache,
identical bound input and library, and verifies exact stdout. Cache bytes and
timestamps remain unchanged throughout each randomized cohort.

| Runtime samples | Blocks | x64 paired CPU / wall | Identical A/A CPU / wall |
|---|---:|---:|---:|
| 2,097,152 | 12 | −7.83% / −8.14% | −3.94% / −3.99% |
| 8,388,608 | 24 | −6.32% / −6.31% | −0.04% / −0.06% |

Converting the nonnegative remainder with signed rather than unsigned IR
alone produces the **same object bytes** (b851e6f73e1e…) and is a negative
control, not a separate gain. The x64 specialization produces a different
verified object (86d4c6cc1ed7…). At 2M, separate recording-off Callgrind
controls (both compile objects for Valgrind's reported CPU) count
1,780,909,531 → 1,685,567,349 self instruction reads inside the native
object (−5.35%). In the production emitter, the actual per-function and
image-level `number.hardware_exact_integer_sites` reports its use;
existing per-site integer/system remainder output still measures execution
outcomes.

The differential probes check 15 positive divisor shapes, changed divisors,
binary64 bits, restored signs, NaNs/infinities, subnormals, integer endpoints
and ordinal admission. A separate 120-case guest-call check feeds input
and divisor through real frame parameters rather than letting LLVM fold the
test operands in the caller. Experiment binary, exact input hashes, warm
paired samples, disassembly, managed strict-boundary tests and raw native
profiles: `artifacts/benchmarks/latency-continuation/llvm-exact-integer/`.
The production freeze `5288ccc9821f…` separately verifies its exact
artifact under the ordinary Native AOT CLI, with six actual hardware
conversion sites and 10,192,672 integer hits on the 2M Signal workload.
The updated `HpirLlvmChecks` validates dynamic dividend/divisor and ordinal
boundaries plus positive x64 emission telemetry against the same source
freeze. Those receipts are in `unified-cohort-llvm-heap-number/acceptance/`.
