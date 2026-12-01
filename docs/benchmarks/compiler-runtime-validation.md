# Compiler, numerical, allocation and container acceptance

2026-11-30. Follow-up to `68e4fc0b`; fixed baseline CLI:
`artifacts/benchmarks/head-optimization/candidate/msync`.
This note owns workload selection and independent acceptance, not before/after
latency claims. Root-owned paired measurements provide the performance result.

## Current execution hosts

Use the released CLI and the current `tests/Performance/Corpus` fixtures for
end-to-end measurements. Several attractive older component probes still use
retired APIs: `NumberExecution` and `ObjectAllocations` reference
`NativeProgram`/`NativeInterpreter`, and the `LibraryMatrix` execution host
references `Module`/`Interpreter`. Their historical READMEs and timings do not
establish current HPIR behavior. Migrating those hosts is unnecessary when an
existing current product journey answers the same question.

| Mechanism | Current application/control | Independent expected result |
| --- | --- | --- |
| Stateful numerical loop/captures | `signal-hysteresis`, standard 65,536, reference + long-bursts | Python detector transitions and checksum; externally supplied seed |
| Materialized numeric objects and live heap | `numeric-record-stream`, standard 32,768, reference + sparse-selection | Python selection, interval width and checksum |
| Strict binary64 recurrence | `ordered-calibration`, standard 2,048 × 129 rows | Python separately rounded multiply/subtract/add recurrence, bucket and checksum |
| Mutable callable captures | `live-policy-dispatch`, both distributions | Python exact dispatch/update trace and checksum |
| Ordered Set and retained snapshot | `set-dedup`, standard 8,192 events + 4,096 actions, both distributions | Python sets and independent pre-mutation snapshot |
| B+ ordered map mutation | `bplus-inventory`, standard 3,072 actions | Python dict upserts/deletes, ordered/range probes and operation checksum |
| Heap scheduling and nested object state | `heap-scheduler`, standard 4,096 arrivals | Python heapq priority/arrival ordering and lane accounting |

Do not pool shapes, seeds, scales or source/object/bound routes. Ordered
calibration, B+ and Heap are explicit diagnostics in the current catalog,
not extra votes for a general application score. Each timed application
invocation checks its independently generated stdout/files after timing.

## Paired application command

Run in the root-owned measurement window; the following is not a request for
an independent concurrent timing run:

```sh
taskset -c 7 python3 tests/Performance/Corpus/run.py \
  --baseline artifacts/benchmarks/head-optimization/candidate/msync \
  --candidate NEW_NATIVE_CLI \
  --case signal-hysteresis --case numeric-record-stream \
  --case ordered-calibration --case live-policy-dispatch \
  --case set-dedup --case bplus-inventory --case heap-scheduler \
  --distribution both --scale standard --seed 17 --seed 503 \
  --route all --pairs 7 --warmups 1 --profile instructions \
  --work .temp/compiler-runtime-paired
```

Telemetry is collected in separate checked executions, not timed samples.
Source route includes the full compiler/bind/run pipeline; object route
includes artifact read/bind/run; bound route includes process/read/runtime.
Their separately measured medians must not be subtracted to manufacture a
compiler phase timing.

For actual fresh-process O2 compilation of any frozen corpus source, use
`tests/Performance/HirCompilation/native_list.py` with `--baseline`,
`--candidate`, `--source`, `--candidate-receipt`, `--pairs 15`, `--work`, and
`--output`. Existing standard sources are under
`.temp/perf-full-baseline/applications/<case>/standard/17/workload.msync`.
Separate `--telemetry-level diagnostics --trace FILE compile -O2 SOURCE -o FILE`
replays expose real compiler stages/pass decisions without mixing exporter
cost into user latency.

## Baseline mechanism check

CPU 11, acceptance/profile only, one observation and no warmup, standard size,
seed 503, both numeric-record-stream shapes, bound route:

```sh
taskset -c 11 python3 tests/Performance/Corpus/run.py \
  --baseline artifacts/benchmarks/head-optimization/candidate/msync \
  --case numeric-record-stream --distribution both --scale standard \
  --seed 503 --route bound --pairs 1 --warmups 0 --profile profile \
  --work .temp/deep-validation-gc-baseline
```

Both fixtures passed the independent stdout oracle. Each recorded 32,796 native
heap allocations, five real collections, 66,875 borrow candidates/matches,
66,910 indexed objects, 94,223 traced edges, 20 reclaimed objects / 262,656
reclaimed bytes, 1,375 reused objects, and a 1,573,184-byte live peak.
The materialization grew its buffer 12 times and copied 32,752 items.
These observations make the fixture a strong retained-heap/interior-borrow
index control; it is not primarily an ephemeral-object reclamation workload.
The two shape reports remain distinct even though these allocation counts agree.

## Focused semantic acceptance

`tests/HpirRuntime` is a current hand-built physical-ABI control. It checks
exact roots, transitive edges, heap interior borrows, non-heap stack borrows,
nonmoving addresses, allocation alignment/reuse, stale-reference clearing,
inactive-slab release, and actual collection telemetry. It also checks nested
calls and cancellation. It is not a replacement for a source/CLI journey.

Current `tests/HpirPipeline` source controls provide complementary semantics:

- `math-test`: O0–O3 math/number formatting, signed zero, base-prefixed parsing,
  native/interpreter paths, concrete failure causes and source context.
- `number-effect-test`: deferred Number projection held through real churn,
  exact roots, selected failure/false receipt and cancellation.
- `vector-access-test`, `nullable-vector-test`: exact storage alternatives and
  range access across both physical engines.
- `global-test`, `session-test`: identity and roots retained through global or
  earlier-submission owners.
- Default source cases `vector-membership-and-gc` and `escaping-closure-gc`
  explicitly require nonzero guest collections. Their oracles retain an old
  alias through rebinding/mutation and independent mutable closure captures.
  They exercise O0–O3 encode/bind/decode/execute, with expected results 27 and
  20,047 respectively.

Coordinate shared builds with the root rather than rebuilding component
projects in parallel with the official Native AOT measurement window. Use
focused controls selected by the actual changed invariants.

## Detached source GC/identity baseline

The typed independent probe
`.temp/compiler-runtime-validation/source_gc.py` extracts the existing
`escapingClosure`, `vectorGc` and `mutation` constants from
`tests/HpirPipeline/Program.cs`. It wraps each unchanged source block only to
print its established expected result (20,047, 27 and 120). Each executes as
source and portable object, then is bound; source/object inputs are removed
and the executable is run from an unrelated directory. A separate checked
profile confirms actual collection and reclamation for the two churn controls.

```sh
taskset -c 11 python3 .temp/compiler-runtime-validation/source_gc.py \
  --binary artifacts/benchmarks/head-optimization/candidate/msync \
  --work .temp/deep-validation-source-gc-baseline
```

All three baseline controls passed every route and the detached replay.
Escaping closures allocated 40,007 objects, performed four collections,
reclaimed 32,763 objects / 1,048,416 bytes, and reused 8,168 allocations.
The aliased vector control allocated 24,004 objects, performed two collections,
reclaimed 16,381 objects / 524,192 bytes, and reused 4,088 allocations.
The no-collection field-snapshot control allocated four objects and preserved
its expected result. The exporter sessions completed without errors.
Receipt: `.temp/deep-validation-source-gc-baseline/result.json`.
These are functional/mechanism observations, not paired latency results.

## Integrated candidate acceptance

The integrated Native AOT image
`artifacts/benchmarks/deep-optimization/candidate/msync` passed the same
detached source GC/identity probe on CPU 11. Results and actual collection/
reclamation counts match the fixed baseline. Candidate receipt:
`.temp/deep-validation-source-gc-candidate/result.json`.

Independent Python container oracles also passed seed 503 at four-times
standard scale, source/object/bound routes: Set reference and broad-expiring
shapes (32,768 events each), B+ inventory (12,288 actions), and Heap scheduler
(16,384 arrivals). All twelve route observations passed. Receipt:
`.temp/deep-validation-containers-candidate/result.json`. These are one checked
observation each, not performance comparisons or useful tail estimates.

### Actual CLI remainder edge cases

`.temp/compiler-runtime-validation/remainder_cli.py` creates eight
constant-divisor functions (1, 2, 7, 10, 128, 1,000,003, 2^53 and 2^63).
Each consumes 25 runtime-fed binary64 numerators, independently checked against
Python `math.fmod`, signbit (including signed zero), and NaN classification.
Inputs include positive/negative integers, fractional values, both zero signs,
subnormals, representable neighbors of signed-i64 bounds, finite extrema,
infinities and NaN. Both products passed all 200 cases through source,
portable-object and source-free bound execution. Separate instruction profiles
completed without exporter errors. Receipts:
`.temp/deep-validation-remainder-{baseline,candidate}/result.json`.

These short default-policy runs do not reach the adaptive promotion budget.
To prove the newly changed machine remainder path, the exact same detached
artifacts were replayed on both products with the explicitly diagnostic
`MSYNC_JIT=force` policy. Every case still passes. Each candidate divisor
records exactly 25 remainder hits: 13 integer fast-path hits and 12 system
fallbacks. Receipt:
`.temp/compiler-runtime-validation/remainder-eager-results.json`.
This verifies path behavior, not the profitability of forcing machine code.

### Nullable B+ guard and existing optional-journey gaps

The existing `tests/Msync.EndToEnd/bplus_nullable_journey.py` fails before
execution on both fixed baseline and integrated candidate: `E0220` at its
callback's repeated `entry::key as String` access. It tests a previous member
access rather than retaining a stable nullable local. The existing journey
is not counted as passed. Logs:
`.temp/compiler-runtime-validation/bplus-nullable-{baseline,candidate}.log`.

A separate valid source guard retains `let key? = entry::key` and iterates
the snapshot directly. Both products pass source, object and source-free
bound routes, checking: nullable key membership after page splits;
`Some(Null)` distinct from missing `Option`; removal, membership and size;
and a pre-removal range snapshot retaining the removed Null key plus keys
0–3. This independent guard does not change or relabel the existing failing
journey. Receipt and source:
`.temp/compiler-runtime-validation/nullable/result.json` and `control.msync`.

Adding `Tree::validate` exposes a second pre-existing compiler gap on both
products: HPIR `E0400` in `_same_scope` for pointer-valued
`ranges.contains(PointerTyID, PointerTyID)`. The concrete embedded-standard-
library source offsets are retained; they differ between products because
the library source changed. This unsupported validator is not claimed as
tested successfully or silently replaced by constant assertions. The valid
guard checks the externally observable invariants listed above; the stress
corpus supplies its independent map/heap/set oracles separately.
