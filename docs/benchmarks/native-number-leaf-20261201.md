# Number execution: bounded numeric leaves and sign-separated remainder

2026-12-01 · Linux x64 Native AOT, SDK 10.0.403/runtime 10.0.14.

## Result and bottleneck

The exact frozen Number recurrence already used the integer remainder path on
98,178 of 100,000 profiled operations, with zero system-remainder hits. Merely
replacing `fmod` again could not address its residual cost. Its seven-instruction
`step` body was excluded from frame-free leaf admission because `RemF64` retains
a canonical floating-point helper fallback. Consequently it repeatedly published
guest frame headers, advanced/restored the stack cursor and consulted return
tables despite being a straight-line, nonyielding call.

Two bounded changes now improve the same actual default-runtime workload:

1. Numeric leaves retain their own small host-stack save area, allowing the
   existing FP fallback while removing guest-frame publication/return bookkeeping.
2. After the established exact integer guards, positive remainder skips magnitude
   construction and sign restoration. Negative values, including negative zero,
   retain the signed path.

In 31 randomized same-image three-arm blocks, Number at 8M operations improves
**12.07% CPU / 10.28% wall**, and the real frozen Signal workload at 2M inputs
improves **7.33% CPU / 7.35% wall**. Numeric-record and sensor controls establish
no additional benefit. The third, mathematically exact reciprocal proposal was
measured and excluded rather than accumulating an unproven optimization.

## Representation, ABI and ownership

The existing structural leaf cache distinguishes a numeric body from a pure
register-only body. Both retain the same 24-instruction limit, terminal Return,
no Call/branch/frame-address/safepoint rule, parameter copies and initial
cancellation/capacity boundary. Existing Bool/Function register-only code remains
unchanged. The decision occurs during emission, not once per call.

For a numeric leaf, R12 (caller frame) and the **pre-call result address** in R9
are saved in two host-stack slots. The body uses its ordinary would-be guest
payload area without publishing a guest frame header or stack cursor. Two pushes
preserve 16-byte alignment. Windows additionally reserves 32 bytes of shadow
space so the helper's home slots cannot overwrite either saved value. The
canonical `fmod` preserves R12/R13/R14 under both ABIs; volatile remainder scratch
registers no longer conflict with the caller/result registers used by pure leaves.

The target's prologue constant table temporarily replaces the caller's table
during emission and is restored afterward. Literals still only suggest integer
specialization: actual divisor bits remain authoritative after any overwrite.
No numeric proof, scalar layout, artifact version or future ABI is added.

The helper is an ordinary nonallocating system math entry, not a guest/native
service that can collect, suspend, pump guest work or inspect the unpublished
frame. Every exceptional/fractional/unordered/out-of-domain FP operand reaches
that same helper with untouched FP operands. The guest result is written once,
after the saved original destination is restored; even a callee that mutates the
pointer-bearing result cell cannot redirect the store. A capacity miss exits at
the original Call before parameters or successful counters are committed.

The integer remainder's actual-divisor bit check and signed-i64 roundtrip are
unchanged. The sign branch reads **original binary64 bits**, so `-0` takes the
negative path. Positive input skips approximately six dynamic instructions;
negative input pays the check and an extra join jump. The unsigned reduction
and signed-zero restoration algorithm itself is unchanged. Reduction code is
duplicated across sign branches, increasing emitted code size; this is why real
Signal and record controls were measured instead of relying on operation counts.

## Controlled Native AOT comparison

The experiment uses the frozen CLI/Core/compiler inputs of packed-startup image
`d6a308e7ba9b34268b1cd5369e1a501ed4ccb0c3161cb56b061dd2ac9fdffa0b`, replacing
only Runtime. The existing compiled `StartupPackTask` reserves and packs each
counterfactual's own Native AOT data; hydration remains enabled and correct.
The selected cohort uses one executable,
`237ba9141b04c5c84e84a52a59b24e137a09688eca68d7655b67065714e23c5d`.
Emitter-only experimental selectors compare baseline, a duplicate baseline A/A,
numeric leaf, sign split and their combinations **inside that executable**.
No selector is retained in production source.

The Number artifact is the same archived baseline `control.mexe` from the
[typed audit](native-type-performance-audit-20261201.md), not newly optimized
source. Signal uses the unchanged `jit-materialize-20261201/fixtures/signal-2m`
artifact and independent output. Numeric-record and sensor use the exact frozen
application artifacts, stdin and expected output from the packed-startup suite.
Compilation/binding are outside timing. Every invocation checks exit 0, exact
stdout and empty stderr.

Fresh processes use actual default auto, config/recording disabled, no JIT/cache
override, three warmups per arm, and 31 deterministic randomized three-arm
blocks. CPU is child user+system; wall includes process launch through reap.
Number/record/sensor run on CPU 0; Signal runs on CPU 3. Shared-host variation is
retained, not filtered. Percentages are medians of paired ratios, distinct from
ratios of displayed p50s.

| Same bound workload | CPU p50 before → after ms | Paired CPU / wall | A/A CPU / wall | CPU faster |
| --- | ---: | ---: | ---: | ---: |
| Number, 8M recurrence steps | 208.481 → 189.923 | −12.07% / −10.28% | −0.86% / −0.70% | 30/31 |
| Signal, 2,097,152 inputs | 421.995 → 392.471 | −7.33% / −7.35% | +0.10% / +0.04% | 26/31 |
| Numeric-record, standard | 27.942 → 27.028 | −0.62% / −1.10% | +4.59% / +5.38% | 18/31 |
| Bounded sensor, standard | 29.123 → 30.080 | −0.82% / +4.36% | −1.41% / −1.10% | 16/31 |

The controls' mixed values are not claimed as wins. An earlier nine-block sensor
leaf-only window was +23.17% CPU; the larger selected combined repeat above is
approximately flat in CPU, and separate instruction profiles have identical
selected work in both arms. Both windows remain archived. Sensor wall remains
mixed; this study does not claim an all-workload improvement from the numeric
change or silently discard that observation.

Separate 13-block factorial Number measurements identify the contributions:
leaf −7.38% CPU, sign split −4.91%, combined −11.50%, A/A −0.52%. The first
independent nine-block combined cohort gave −12.10% CPU, 9/9 faster. These are
controls, not percentages to add to the final combined result.

## Actual selected work and semantic checks

Observed runs are separate from recording-disabled timings. All four artifacts
have identical complete instruction/edge/call/import flow hashes off versus on.
At 100k Number steps, 98,181 successful numeric leaf calls execute after
promotion; `step` needs no standalone machine entry. Signal records 2,096,974
successful new leaf calls. Numeric-record has zero new leaf calls; sensor's
12,512 existing pure leaf calls and all machine counts are unchanged.

Total observed emitted code is 1,924 → 1,800 bytes for Number (the separately
emitted callee disappears), 15,556 → 15,676 bytes for Signal, 9,124 → 9,428 bytes
for numeric-record, and **48,828 → 48,828 bytes** for sensor. Thus the sensor
control has neither new numeric leaf execution nor additional generated guest
code; its mixed short timing is not evidence of extra numerical loop work.
`profiles/code-bytes.json` retains the exact phase totals.

Same-image recording-disabled Callgrind at 1M Number steps reduces complete
simulated instruction reads from **123,153,881 to 92,215,570 (−25.12%)**.
That first counterfactual is `870841c70784d8cc20ad4b5f995d5ade0598d0c6044d26a0e86719c484ec548b`;
it emits the same selected two mechanisms but predates the excluded reciprocal
selector. These are simulated instruction reads, not hardware retired counters
or a 25% wall-time claim.

Production adds per-owning-function `guest.numeric_leaf_sites` and
`number.remainder_sign_split_sites`, with aggregate emission totals. Existing
instruction-local integer/system hits and successful inline-call census retain
their meanings. `guest.leaf_rejected_native_helper` remains a zero-valued field
for telemetry compatibility now that this bounded math helper is admitted.
Recording-disabled guest code has no new observer work.

Maintained `HpirNumericLeafChecks` compares 322 bit-exact physical/native cases
across eight divisors: signed zero, fractions/subnormals, integer boundaries,
infinities, quiet/signaling NaNs and overwritten divisors. Its adversarial callee
mutates the indirect result pointer before returning a remainder, separately
using integer fast and real FP-helper paths. `HpirMachineLeafChecks` retains
narrow return widths, byte aliases, frame address rejection, segment growth,
capacity fallback and exact logical census. Both pass against the actual
selector-free product Runtime, including the new owning emission metrics.
The isolated experiment additionally passes all eight combinations of its
three switches. Source review verifies Windows ABI layout; this is not native
Windows execution evidence.

## Rejected arithmetic proposal and prior leaf experiment

For `0 ≤ x ≤ 2^63`, non-power-of-two positive `d ≤ 2^63`, `s=floor(log2 d)` and
`M=ceil(2^(64+s)/d)`, the quotient `high64(x*M)>>s` is exact. The retained proof
bounds the reciprocal error even at the magnitude of INT64_MIN. An eight-op
sequence removes the existing conditional remainder correction. Independent
models pass 296,427 quotient cases and 80,024 represented-integer bitwise `fmod`
cases. This is related to the known-upper-bit simplification used by
[LLVM constant division](https://llvm.org/docs/doxygen/structllvm_1_1UnsignedDivisionByConstantInfo.html),
not evidence that fewer instructions improve this recurrence's dependency chain.

The actual seven-arm Native comparison did not establish incremental gain over
leaf+sign: combined −11.50% CPU versus all-three −10.57%. A real record window
with all three was negative and noisy. The reciprocal proposal is **not in
production**; proof, source and raw comparisons remain available rather than
being presented as a delivered speedup.

The earlier [pure leaf investigation](native-leaf-calls-20261201.md) rejected a
broader helper-capable variant after no convincing Signal benefit. Those old
measurements are not reused as evidence here. This continuation profiles the
actual Number remainder boundary, keeps the established pre-call destination
alias contract, leaves the existing register-only path intact, and separately
measures the sign specialization and real Signal at their current artifacts.

## Files and reproduction

Production ownership is exactly the three hashes in
`artifacts/benchmarks/native-number-leaf-20261201/product-freeze.json`:
`HpirMachineImage.X64.Leaf.cs`, `HpirMachineImage.X64.Remainder.cs`, and surgical
x64 emission metric additions in `HpirMachineImage.cs`. Current LLVM function
context changes are preserved. No LLVM lowering, heap, artifact ABI or user
option is changed.

`artifacts/benchmarks/native-number-leaf-20261201/` retains both packed experimental
Native CLIs with debug links, exact Runtime and frozen CLI/compiler inputs,
source capsule, ILC/link/pack receipts, typed drivers, every timing row and A/A
arm, compressed complete profiles, rejected proposal/model, source review, and
selector-free product build/check logs. Scripts retain the original
`.temp/numeric-improvement/` execution layout for reproduction; they are
development evidence, never product dependencies. The root's combined Native
freeze owns the final integrated application replay and release comparison.
