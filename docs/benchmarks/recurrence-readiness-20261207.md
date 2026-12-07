# Input readiness changes the cost of the same numeric loop

On the local Linux x64 Native AOT 0.9.9 release, a branching numerical
recurrence creates three deferred-operation nodes per iteration when its
initial state comes from the second input line. Swapping the order of the
two input null tests changes which input reaches the loop in raw form.
The two inputs and their read order stay the same. The change substantially
reduces guest allocations and elapsed time on the valid input measured here.
This is a compiler/runtime mechanism probe, not advice to reorder user code.


## Final integrated candidate: 343b650ed876

The original input-driven recurrence, with neither argument specialized to a
constant, runs **45.17× faster than packaged 0.9.9 on the repeated public
source route at 8M iterations** (paired wall; 4,030.63 → 89.38 ms wall p50).
At 1M its bound route is around 20×; the source route includes more fixed
work. These results apply to the recurrence; the [whole-product matrix](whole-product-20261207.md)
reports the other workloads independently.

Both arguments came from stdin. Each fresh process printed the checked
binary64 result and wrap count. The time interval includes startup and
stdout, and includes compilation on the source route; compilation and binding
are outside the prebound route. Same-toolchain clean AOT 8bb3bea01f19 was
compared with the final AOT below using the same balanced A/A/B protocol as
the earlier integration. Speedups are medians of within-block ratios.

| Route / disk caches | Iterations | Blocks | Old → final wall p50, ms | Paired wall / CPU |
|---|---:|---:|---:|---:|
| bound / warm | 1,000,000 | 24 | 504.92 → 23.15 | 21.50× / 22.44× |
| source / warm | 1,000,000 | 18 | 524.09 → 37.26 | 14.84× / 15.27× |
| source / cold | 1,000,000 | 6 | 551.85 → 40.64 | 13.47× / 14.51× |
| source / off | 1,000,000 | 12 | 555.34 → 37.85 | 13.89× / 14.21× |
| bound / warm | 8,000,000 | 12 | 4001.88 → 72.85 | 55.03× / 55.64× |
| source / warm | 8,000,000 | 6 | 4118.09 → 81.65 | 51.31× / 51.97× |
| source / cold | 8,000,000 | 6 | 4114.30 → 100.53 | 41.32× / 41.65× |
| source / off | 8,000,000 | 6 | 4070.56 → 95.29 | 43.92× / 44.28× |

* A separate comparison with the **actual packaged 0.9.9 binary**
  (88bf4cca55ae) gives paired wall/CPU **19.09×/19.88×** bound at 1M,
  **13.49×/13.94×** source/warm at 1M and **45.17×/45.56×** source/warm
  at 8M. At 1M the precise 20× threshold is sensitive to cohort and startup;
  at 8M every measured pair for all four same-toolchain routes exceeded 20×.
* Warm means reuse of the private cache location, not a guaranteed hit.
  A separate default-policy source check ran twice with recording off and
  wrote no cache payload; its next execution trace recorded a compile of
  18,594 µs and a direct-compile-cheaper decision. Cold gives each invocation
  a fresh empty disk-cache location, not cold OS disk pages. Off disables both
  disk caches. In all lanes the backend used its default policy.
* The final 100k diagnostic reproduces 300,000 → 0 lifted nodes, 300,001 → 1
  guest heap allocations and 99,216 → 1 machine entries in the loop
  function(s). The main function allocates nine objects on both arms.
  Bound hashes are identical to the earlier integration, even though the
  host executable changed. The recompiled image is needed to get the new
  ready-loop code.
* [Final executable, native sidecars and SHA-256 manifest](../../artifacts/benchmarks/recurrence-20x-20261207/final/revision-b/candidate/);
  [immutable source snapshot, raw pairs, original output, compatibility journey and profiles](../../artifacts/benchmarks/recurrence-20x-20261207/final/revision-b/).
  Use the [paired driver](../../tests/Performance/Hpir/recurrence_pairs.py) with
  `--control OLD --candidate NEW --cpu 4 --route bound --cache warm --iterations 1000000 --blocks 24 --output DIRECTORY`.

## Reproduction

The executable was `artifacts/publish/linux-x64/msync`, SHA-256
`88bf4cca55ae3442536c4b813847e5dfc859dd1641701ab522a3e6298724b534`,
matching `bin/msync` in the local 0.9.9 release archive manifest.
Checkout HEAD: `381aab66`. The real program is
[`recurrence.msync`](../../tests/Performance/NativeJit/recurrence.msync).
Build each form with `msync --no-config compile FILE --prepare -o FILE.mexe`.
The original was built from its repository-relative path; its 7,908-byte
bound artifact hashes to `61df14f2470a702c014a4ad11a27ae825b93492263376228a016533b506d4526`.

* Original: unmodified.
* Reordered: replace `if count? or initial?` with `if initial? or count?`.
* Known initial: instead replace only the second argument at the call site:
  `accumulate(count as Number, 0)`. This specializes the workload to zero;
  it is a counterfactual, not a semantics-preserving rewrite.

Feed decimal iteration count followed by zero (e.g. `1000000\n0\n`) by
redirected stdin. The harness independently iterated the same binary64
recurrence in Python and checked all three stdout lines: `armed`, final
value and wrap count. Measurements used fresh processes pinned to CPU 10,
with warm OS pages, `--no-config --no-telemetry`, `MSYNC_JIT_CACHE=off`,
and nine measured randomly interleaved rounds per cell after one warm-up
round. Wall includes process creation, stdout collection and exit.

| Bound form, adaptive backend | 1M iterations, wall median (ms) | 100k iterations, guest heap objects in accumulate | Lifted operation nodes | Resolved demands | Guest payload bytes |
|---|---:|---:|---:|---:|---:|
| Original | 511.59 | 300,001 | 300,000 | 100,000 | 14,400,024 |
| Reordered | 325.55 | 100,002 | 100,001 | 100,001 | 4,800,064 |
| Known initial | 22.42 | 1 | 0 | 0 | 16 |

The right four columns use separate, recording-on invocations at 100k:
`msync --no-config --trace events.jsonl --telemetry-level profile run FILE.mexe`,
event `vm.function`, attribute `function.name=accumulate`.
These are cumulative allocations, not live memory or RSS.
The original disassembly's function @1 uses FutureLift for the data-dependent
less-than comparison and the two arithmetic operations, then demands its
branch condition. Its count comparison is raw. In the reordered form,
less-than, multiply and add on the evolving value become physical F64
instructions, but the count comparison uses a lifted operation. In the
literal control both paths are raw; the loop still reads a dynamic bound
and still computes the numerical recurrence. Known-initial's machine-entry
count is one, versus 99,216 in the original at 100k. Cross-form timing
includes all consequences of the changed representation, not just allocation.

The result suggests preserving a successful demand's **raw scalar and its
provenance**, including on the successful short-circuit path, or versioning
a loop at its first mandatory demand. The evidence identifies a missed
opportunity, not the exact producer pass responsible. A transformation must
honor evaluation order, failure origin and demand timing, including the
zero-trip case. Neither the literal control nor short-circuit reordering
is a valid general user-program optimization.

## Separating startup, compilation and execution

A separate nine-round cohort on the original reports the following fresh
process medians (ms). Lower values in the zero-iteration column do not
measure only loader time: argument consumption, result creation and output
still run. Differences between routes are end-to-end effects, not phase spans.

| Route | 0 iterations | 100k iterations |
|---|---:|---:|
| Source, auto | 23.35 | 77.12 |
| Same original bound artifact, auto | 13.93 | 68.43 |
| Same original bound artifact, physical (`MSYNC_JIT=off`) | 12.64 | 148.52 |
| Same original bound artifact, cold LLVM (`MSYNC_JIT=llvm`) | 71.66 | 121.98 |

The cold LLVM comparison deliberately excludes compiled-object disk cache.
These local wall timings describe these inputs and release; they are not
a saturation benchmark or a population estimate.

## Implemented distinction: nonobserving entry probe versus mandatory demand

The producer now versions a closed numeric loop at its **function entry**.
The public function and its physical parameter/result contract stay in place.
If all potentially deferred Number parameters yield a usable value without
waiting, diagnostics or publishing completion, it invokes a private raw-Number
body. Otherwise it enters its original body with the original input cells.
Selection runs once per activation, never once per iteration.

The physical `FutureTryNumber` import can read an already-ready scalar or
successfully parse a completed, present Text input of a Number projection.
Pending dependencies, missing Text and invalid strings leave the original
projection intact. In particular seeing that a line is non-null proves that
the line was observed; it does **not** make a later numeric conversion
infallible or give permission to move its error. A zero-trip loop or unused
input can legitimately finish without demanding a malformed conversion.
A raw incoming ABI lane bypasses the import. The scalar projection and any
observer holding it retain their identity.

The compile-time admission requires a loop-bearing, capture-free definition
whose arguments are Numbers, a genuinely tainted arithmetic or comparison
site, and at most 512 pre-middle-end instructions. It accepts private scalar
loads and fresh/local stores, including constructing the returned record.
Field reads are kept on the general path: a shared record layout can reserve
a future lane even inside a version with raw parameters. In particular
`row.n = row.n + 1` through a materialized record must remain executable
at O0 without relying on a later scalar-replacement pass. Callees with
new effect sources or external calls keep their existing execution.
This admits one additional code body per selected function, not a power set
of parameter combinations or a clone per call site. The cloned body is an
implementation symbol rather than a new source-level callable.

Per-function compiler spans `compiler.llvm.lower.readiness.version` record
eligibility, rejection, cloned work, lifted sites and probed parameters.
HPIR emission records `future.number_entry_probes`; runtime probe outcomes
are separate from original demand/lift metrics. The actual 100k release-mode
managed CLI journey on the original input produced one private raw-function
call, one machine entry, one guest allocation in that function and zero
lift nodes in either the entry dispatcher or the raw function. Separate O0,
O3 and source-free lowered-checkpoint → optimize → codegen → run controls
gave the independent recurrence output.

## Physical edge copies after the numbers are ready

This is a distinct, producer-side change. Scalar arithmetic on a ready
binary64 value already emits HPIR arithmetic. An SSA PHI (a value selected
by a predecessor edge) can still require copying from the predecessor's private
frame slot into the successor's slot. The ready recurrence used to execute
five such copies per hot iteration, including branches into/out of separate
copy blocks. To isolate this cost we rebuilt *the same known-initial source*
with 381aab66 HIR and with only the Number PHI storage selector overlaid. The
rest of the managed compiler, its switches and the release **runtime** stayed
identical. The old compiler reproduced the exact earlier 7,562-byte artifact.

The selector coalesces only raw, non-reference Number PHIs with other Number
PHIs or arithmetic definitions. Both must have consumers that read the scalar
directly: e.g., a freeze or aggregate construction can extend a physical
location's use beyond the SSA instruction and is excluded. It solves block
liveness for a bounded set of 64 candidate values in CFGs up to 256 blocks.
PHI inputs are predecessor-edge uses; simultaneous destinations interfere.
Two groups may share a private slot only if the liveness conflicts from
both groups permit it. The original parallel-copy emitter handles remaining
moves and cycles. This is placement of the same operations, not a change to
numeric precision, heap roots, alias identity, the artifact format, or
when a deferred operation executes. The engineering distinction between
deconstructing SSA and coalescing storage is also described in
[LLVM's target-independent code generator](https://llvm.org/docs/CodeGenerator.html)
and [Boissinot et al., CGO 2009](https://bernsteinbear.com/assets/img/boissinot-out-ssa.pdf).

* The ready recurrence's frame shrinks 216 to 152 bytes and its instruction
  count 52 to 39. There are eight successful merges in its six-block function.
  Same-runtime, same known-initial source, CPU 6, 23 randomly shuffled
  A/A2/B blocks after warmup: at 8M iterations paired child CPU is -26.96%
  (A/A +4.21%) and wall -21.72% (A/A +2.30%). At 1M the paired CPU is
  -7.95% (A/A -1.02%); wall is +10.33% (A/A +5.92%) on this busy host.
  Use the original **two dynamic inputs** and separate release comparisons
  for the deliverable's end-to-end speedup, rather than multiplying numbers.
* The B+ inventory post-middle-end checkpoint admits 22 merges across nine
  functions. The complete detached B+ application reduces guest instructions
  from 14,488,774 to 14,368,991, with 4 collections, 395,979 stack frames and
  identical full output. Its fresh-process timing (15 three-arm blocks) is
  +5.79% paired CPU / +2.81% wall with A/A -4.55%/-11.11%;
  this cell does not establish a latency win. The signal-hysteresis workload
  emits byte-identical artifacts.
* Cost control: fresh managed CLI, same B+ optimized checkpoint, CPU 4,
  11 shuffled A/A2/B blocks. Checkpoint-to-object CPU and wall are +2.10%
  and +2.08% (A/A +0.60%/+0.52%). These are managed fresh-process
  observations, not the cost of the full Native AOT source compilation.
* The `rootmaps-test` journey covers a PHI swap, alias/closure retention
  during actual collection, and a loop whose old value is still read after
  defining its candidate replacement. The last case computes 22341 and
  exercises both conflict rejection and independent coalescing.

[Raw timing blocks, physical controls and selection evidence](../../artifacts/benchmarks/causal-attribution-20261207/raw-edge-cost/).


## Integrated Native AOT execution (e43040389ed4)

The unmodified recurrence now compiles to a guarded raw Number loop; the
user still supplies both Number arguments at runtime. Measured from fork/exec
through stdout and process exit, the long run exceeds 20× with or without a
source cache. This is a result for the recurrence, not a whole-product score.

The clean control was rebuilt from the 381aab66 product source with the same
.NET 11.0.100 SDK, Linux x64 Native AOT, Clang 22.1.8 and BFD 2.44
(8bb3bea01f19). Each binary independently compiled the same source
(fe6aba97ab5b) at its default O2. Old/new bound hashes were 61df14f2470a
and 9156f82e9146. In source runs the full source path was executed directly.
The six permutations of control, identical control, and candidate were
shuffled in complete blocks; each arm started a fresh process. Warm means
one warm-up per binary with a private XDG cache under the normal default
policy. Cold means an empty on-disk cache for each invocation, with OS file
pages still warm. Off means both disk caches explicitly disabled. No tier
override, recording, or source-fixture edits were used. Every output line,
including the final binary64 result, was checked against the independent
Python recurrence. CPU is child user+system time, wall is elapsed time.

| Iterations | Route / disk caches | Blocks | Wall p50, old → new (ms) | Paired speedup wall / CPU |
|---:|---|---:|---:|---:|
| 1,000,000 | bound / warm | 24 | 528.78 → 25.70 | 20.07× / 21.47× |
| 1,000,000 | source / warm | 18 | 528.47 → 35.80 | 15.48× / 17.08× |
| 1,000,000 | source / cold | 6 | 569.51 → 50.87 | 11.03× / 11.21× |
| 1,000,000 | source / off | 12 | 551.52 → 37.48 | 14.21× / 14.41× |
| 8,000,000 | bound / warm | 12 | 4313.99 → 78.34 | 56.88× / 59.76× |
| 8,000,000 | source / warm | 6 | 4685.94 → 104.34 | 49.12× / 48.30× |
| 8,000,000 | source / cold | 6 | 4264.00 → 107.05 | 40.62× / 41.04× |
| 8,000,000 | source / off | 6 | 4499.60 → 103.67 | 44.81× / 45.22× |

CPUs were fixed at 4 (bound), 5 (warm source) and 2 (cold/off source).
Each timing arm is compared within its own cohort; the ratios are medians
of paired ratios, not ratios of marginal medians. At 1M only 13 of the 24
bound pairs reached 20×; a 20× per-invocation guarantee is not established.
Longer execution better amortizes compilation, startup and I/O.

Independent recording-on profiling at 100k counts 300,000 lifted operations,
300,001 heap objects and 99,216 machine entries in the baseline function,
versus zero lifts, one heap object and one machine entry in the candidate's
raw body. The dispatch wrapper contributes zero guest allocations and zero
machine entries. These are execution counters, not a breakdown of the time
ratio. The result requires recompilation; running an old bound artifact
does not inject the new producer-selected loop.

[Binary payloads, source snapshot, hashes, disassembly, profiles and raw paired samples](../../artifacts/benchmarks/recurrence-20x-20261207/final/).
The [checked timing driver](../../tests/Performance/Hpir/recurrence_pairs.py)
takes the two binary paths, CPU, iteration count, route, cache mode, balanced
block count and output directory. Both the packaged 0.9.9 binary and the
same-toolchain control produce byte-identical original bound artifacts.

## Windows x86-64 release measurement

On the GitHub-hosted Windows Server 2025 x64 runner, the packaged 0.9.10
build of `0823cb8a` ran the unchanged eight-million-step source fixture
against the executable from the published 0.9.9 Windows ZIP (archive SHA-256
`5db19ad312e4e34dae0b515f5f9e32fd0b74daefc6e0f4aff0510cabe8560fc2`).
Both disk caches were off, the execution tier used its default policy,
and every sample used a fresh process. One warm-up per binary preceded
six shuffled A/A′/B blocks; all three lines of output matched the
independent recurrence oracle in every arm.

| Fresh source invocation | 0.9.9 p50 | 0.9.10 p50 | Paired wall speedup | Same-binary A/A′ |
|---|---:|---:|---:|---:|
| Eight million iterations | 2,490.90 ms | 67.77 ms | 36.85× | 0.992× |

The six individual speedups ranged from 35.09× to 38.58×. This measures
one Windows CPU workload including startup and compilation, separately
from the Linux whole-product matrix. The later change to the Windows
path test updates its platform-specific expected text; it does not change
this product code. [Windows job and benchmark output](https://github.com/kleedaisuki/msync/actions/runs/47838050046/job/146694190283).
