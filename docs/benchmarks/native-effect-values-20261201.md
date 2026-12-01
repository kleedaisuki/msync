# Ready completions, Type witnesses and Connection selection

2026-12-01 · Follow-up to `44068d73`; the enclosing mature-LLVM integration
owns whole-product acceptance and Native AOT speedup claims.

## Existing representation and measured work

Process, Connection, Type and scalar Future values do not need a new universal
object representation. A Process handle contains its existing job ID. Connection
is already a tagged pointer to immutable guest text; Type is already an interned
producer ordinal. Process result projections must retain separate completion
identity even after the host process has exited. The pure lift graph likewise
retains identity; no successful-Task deduplication or premature demand was added.

The remaining avoidable work was a ready `FutureDemand` taking the general import
path, looking up source context, constructing a work-site view and re-entering the
completion helper. A captured `Process::success` used as a loop predicate makes
this work explicit without changing the user source between compared images.

`HpirFuture` exposes the operation and payload offsets from its actual completion
layout. The ordinary host demand returns a ready Number/Bool by typed load before
constructing unresolved-demand context. Both x64 baseline selection and LLVM
selection use the same representation: a null Either lane reads its existing raw
payload, a Ready completion reads its payload, and an unfinished completion exits
at the original import PC before writing a guest result or incrementing successful
machine counters. Host failures, cooperative guest pumping, pending dependency
roots, per-producer identity and cancellation stay on their original owning path.

The existing native per-site census reports inline/non-inline calls. Additional
`future_demands_ready` / `future_demands_resolved` function metrics report the
selected host demand path and successful inline ready demands. Recording-disabled
execution does not allocate observer work.

## Discriminating observation

The fixed source in `artifacts/benchmarks/native-effect-values-20261201/` starts
one real `/bin/sh -c 'exit 0'` process, retains its Bool success completion, reads a
runtime iteration count and branches on that same completion for every iteration.
The output oracle is exactly the iteration count. An initial 100,000-iteration
recording observed 99,999 ready demands and two unresolved demands (input-null
projection and the first Process success observation).

Nine alternating managed CLI process pairs, pinned CPU 12, use the same already
compiled and bound image, with 500,000 iterations and exact stdout/empty-stderr
checks. One untimed warmup per lane precedes the timed observations. The candidate
runtime includes the early host-demand branch; the control was the frozen managed
runtime immediately before that change. Both use `MSYNC_JIT=auto`, not the LLVM
backend. Child user+system CPU includes startup and the one real child process.

| Targeted managed user journey | Control p50 | Candidate p50 | Median paired change |
| --- | ---: | ---: | ---: |
| Complete invocation wall | 1401.50 ms | 927.60 ms | −31.47% |
| Child user+system CPU | 686.59 ms | 462.10 ms | −33.37% |

This is managed causal attribution under a shared development host, not a Native
AOT or general-process-throughput result. The later x64/LLVM ready-demand lowering
is not included in this first pair.

After wiring the x64 ready-demand intrinsic, a fresh nine-pair alternating run
used the same frozen control, source, bound image, iteration count and CPU 12
affinity. The candidate kept the default `auto` backend; this therefore measures
the production baseline selector rather than forcing LLVM.

| Targeted managed user journey, including x64 ready demand | Control p50 | Candidate p50 | Median paired change |
| --- | ---: | ---: | ---: |
| Complete invocation wall | 1198.97 ms | 758.60 ms | −44.27% |
| Child user+system CPU | 687.31 ms | 351.85 ms | −50.08% |

The host was concurrently building LLVM, so wall time changed materially during
the alternating run; child CPU and exact successful inline counts are the more
stable causal evidence. A separate 100,000-iteration recording observed 97,632
inline calls at the hot FutureDemand site after promotion, 99,999 total ready
demands and two unresolved demands. The first 2,368 calls at that site precede
promotion. Raw samples, source, typed drivers, census and payload hashes are
retained with the fixture; final product timing must use the integrated image.

## Type selection

The LLVM backend copies the already-frozen Type literal kind/element descriptors
to private module constants and emits exactly the existing iterative containment
comparison over them. It does not derive new type proofs or introduce a loader
cache. Type display indexes its producer-owned immutable text suffix directly.
This removes generic import dispatch for pure Type operations while retaining the
same catalog, ordinal, aliases, names and nested Range/union semantics.

Focused acceptance includes the source Type witness journey at O0–O3 and an
independent 81-pair Number/String/union/nested-Range descriptor matrix, round-tripped
through HPIR and compared between physical execution and LLVM with per-site call
census. Low-level Future acceptance checks ready NaN payload bits, byte Bool
payloads, unfinished-producer inspection, identity retention, dependency DAGs,
deep chains and primary failure/cancellation cleanup.

## Default-x64 Type and Connection continuation

The continuation control is the exact Native AOT executable
`f008b9f7e47ca9e7f62836ee0a9b7437dfb429f9dbe188fdacebcd0af67b1f31`,
retained at `artifacts/benchmarks/cache-continuation/candidate-final/msync`.
All three runtime-fed source fixtures were compiled and bound by that control
once; every compared execution uses the same bound bytes and an independent
integer output oracle. Type alternates Number/String witnesses. Connection
alternates SSH/WSL without contacting either endpoint. Process really starts one
released `/bin/sh`, observes exit 7, and repeatedly creates distinct exit-code
projections before demanding the resulting arithmetic graph.

The control's 100,000-iteration profile located a host import boundary at every
Type containment test and Connection qualification. Default-x64 selection now
performs the existing containment loop over a private copy of the immutable
producer descriptors embedded in its code page; it introduces neither derived
proofs nor a mutable acceptance cache. Type display indexes the already-linked
literal bank. This is the same descriptor algorithm as the physical and LLVM
paths, rather than a new definition of subtyping.

Remote Connection qualification has an equally small ready subset: SSH and WSL
write the established 48-byte Path record, retaining the original raw text and
endpoint-address pointers. The source operands are captured before an aliased
output is written. Local, environment and executable-search endpoints exit at
the original import PC before any output mutation; their contextual resolution,
concrete failure and source range still belong to the existing host path.

| Same 100,000-iteration bound image | Control hot-function machine entries | Selected-path entries | Successful inline imports |
| --- | ---: | ---: | ---: |
| Type `accepts` | 98,941 | 1 | 98,940 |
| Connection `project` | 98,738 | 1 | 98,737 |

Logical instruction/call counts stay unchanged. `type.selection_sites`,
`type.descriptors_embedded`, and `connection.remote_qualification_sites` describe
actual emitter decisions. Runtime native call sites retain exact successful
inline counts and source attribution. An inline pure record construction has
no host `hpir.path.qualify` span; the retained host fallback still records its
concrete endpoint and failure. The source-free Connection journey checks their
combined exact census, original endpoint display, and source-attributed invalid
Path-to-Number conversion. A single shared `project` function also exercises
remote success, local fallback, and a missing environment-variable failure.

A same-source managed counterfactual disables only the new Type/Connection
selection dispatch. Nine alternating CPU-7 process pairs with one warmup per
lane and 1,000,000 iterations yielded:

| Complete managed invocation | Control CPU p50 | Selected CPU p50 | Paired CPU change |
| --- | ---: | ---: | ---: |
| Type witness containment | 530.74 ms | 315.16 ms | −40.95% |
| Remote Connection qualification | 768.63 ms | 361.68 ms | −52.09% |
| Process control, neither selection used | 2534.24 ms | 2549.88 ms | −0.15% |

These are causal managed comparisons, not Native AOT release timing. At 8,192
iterations the CLR process startup dominates and results are mixed. The Process
control retains its projection/lift identities and is approximately flat; this
comparison does not imply a Process speedup. Raw alternating samples and the
fully typed driver are retained under the native-effect evidence directory.

The final integrated Native AOT snapshot
`6ba068bec4ecc0b0ba24d2496d0c3dba2c26dd1eaa3fe5152ae7c23640a060bd`
contains these Type/Connection changes and the Process change below. Eleven alternating CPU-7 native
process pairs, one warmup per lane, use default `auto` and recording off. The
same bound artifacts, runtime-fed loop limits and exact output checks are used:

| Complete Native AOT invocation | Iterations | Control CPU p50 | Candidate CPU p50 | Paired CPU change |
| --- | ---: | ---: | ---: | ---: |
| Type containment | 8,192 | 16.70 ms | 16.45 ms | −1.31% |
| Type containment | 100,000 | 25.74 ms | 18.36 ms | −26.76% |
| Type containment | 1,000,000 | 135.24 ms | 38.35 ms | −69.13% |
| Remote qualification | 8,192 | 18.17 ms | 17.53 ms | −3.65% |
| Remote qualification | 100,000 | 35.98 ms | 20.95 ms | −44.48% |
| Remote qualification | 1,000,000 | 232.03 ms | 68.21 ms | −70.77% |

The integrated image also includes other team changes; the managed dispatch-only
counterfactual above isolates this mechanism. Native profiles positively confirm
the new inline paths rather than inferring them from an environment selection.
Short invocations remain startup-dominated; this is not a universal small-input
or all-type speedup claim. `native-final-type-connection-pairs.json` retains all paired
wall/CPU samples and executable/artifact hashes.

## Independent Process projection allocation

The subsequent Process change retains every producer's distinct completion cell.
It uses the existing owning allocator callback to reserve the actual projection
layout, initializes the process dependency and operation in the cleared cell,
then publishes the result. It does not inspect a process Task, observe exit early,
share completion identities or change child admission/lookup. The source process
operand is read before result publication even when both occupy the same frame
slot. Cancellation, absent heap, collection and allocation failure still exit at
the original PC; the existing owner performs collection and precise failure
handoff. Splitting `ReadyAllocationPointer` from its ordinary publish wrapper
also keeps `AllocateObject`'s established contract unchanged.

The 100,000-iteration Process profile records 98,629 successful inline projections
and five canonical collection fallbacks. The `status` function's machine entries
fall from 98,635 to six, while its 100,000 logical projections and heap objects
remain unchanged. Its arithmetic graph still performs every required lift.
`future.process_projection_sites` records the new emitter decision, while the
existing native/allocation outcome census describes actual execution.

A separate same-source managed counterfactual, with nine alternating CPU-7
process pairs and 1,000,000 iterations, improves complete-invocation CPU p50
2473.50 to 1974.04 ms (paired −21.63%), and wall p50 2509.53 to 2019.14 ms
(paired −22.06%). The 8,192 case is mixed (+4.50% CPU), so no short-command gain
is claimed.

The final Native AOT image above positively confirms 98,629 successful inline
projections, five collection fallbacks, and zero failed callback allocations on
the 100,000-iteration fixture. Eleven alternating CPU-7 pairs compare that image
against the same frozen native control, artifact and exact output oracle:

| Complete Native AOT Process invocation | Control CPU p50 | Candidate CPU p50 | Paired CPU change |
| --- | ---: | ---: | ---: |
| 8,192 projections/lifts | 23.76 ms | 23.82 ms | +2.21% |
| 100,000 projections/lifts | 109.82 ms | 100.50 ms | −9.03% |
| 1,000,000 projections/lifts | 1044.57 ms | 905.28 ms | −13.95% |

The long-run wall medians improve 1048.20 to 907.46 ms (paired −13.99%). The
8,192 native case remains approximately flat; neither the retained arithmetic
graph nor a real child's launch is removed. `native-process-projection-pairs.json`
retains every sample and both executable identities.

Focused acceptance runs a real gated child through physical and direct-x64
execution, uses aliased input/result storage for ProcessSuccess, checks exit 7
and false success without duplicate launch, preserves two separately lifted
identities, and checks exact inline census. Shared allocator collection,
one-shot failure, original-source cancellation and Future DAG/deep-chain/error
journeys also pass. The saved-image test itself now fully initializes all Path
fields: guest frames are intentionally not zeroed, and writing only Raw had
previously depended on fresh malloc memory. Its output wait races the execution
task so an early producer failure is surfaced instead of hidden by a timeout.
The final native CLI also executes a real nonexistent executable with forced
x64 projection selection. Its one projection is successfully inlined, then
the actual host admission failure preserves exit status 1, native error 2,
the original ProcessStart source range and byte-for-byte identical stderr to
the control. A subsequent valid process run returns 700000 and the exact
successful inline/collection census above.

This follows the production principle behind
[SELF customization](https://bibliography.selflanguage.org/customization.html):
remove repeated generic dispatch when the physical representation is already
known. Here the catalog is frozen by the producer, so no inline-cache prediction,
invalidation protocol or speculative type guard is needed. The LLVM path's
descriptor constants use the ordinary
[immutable global contract](https://llvm.org/docs/LangRef.html#global-variables).

## FutureLift graph publication after the unified 817 image

The exact next control is `817585917d8ce525c04ba306c8237efc56df7e675897853ba725a3b636acfe57`.
Read-only Callgrind on the same real-child Process fixture, 32,768 iterations,
recording off, reports 160.76M simulated instructions. `LiftFuture` is 35.41M
inclusive (22.0%, including allocation); final `Future.Resolve` is 19.45M
inclusive (12.1%). Repeated source-context lookup alone is 6.55M exclusive,
and source-array indexing another 5.22M exclusive. These are instruction-count
attributions, not wall-time fractions; overlapping inclusive spans are not added.

The loop creates a fresh ProcessExit projection on every iteration, so a generic
"fold already-Ready inputs" change would not hit this actual workload. Inspecting
the underlying process Task early would also cross its established observation
and retention boundary. The selected optimization instead retains **every node,
dependency edge, layout, raw payload and deferred operation** and directly
publishes that same typed graph in x64 code. Import shape/operand decoding moves
from every execution to its existing emission owner. No Ready-tag inspection,
early arithmetic, scalar substitution, node sharing or new process observation
is introduced. `ScalarIsNull` is a useful reason to keep the distinction explicit:
a completed deferred scalar is non-Null, while a raw carrier's tag is interpreted
by its separate existing path.

An initial private copy of the complete frozen 817 source tree produced one
Native AOT experimental image, `c1827ee6fb1d353a1d61e015e010dab743e61e9d5f59c93c08e95392eda1d681`.
Only that private image has an emission-time `off` / `graph` experiment selector;
the production port has no environment switch. This permits same-binary fresh
process A/B measurements with identical startup/layout/compiler/runtime code.
Eleven alternating CPU-7 pairs use the same frozen bound bytes, runtime loop
limit, one real child, default-auto policy and exact independent `7 * N` output.
One warmup per arm precedes recording-disabled timing:

| Iterations | Canonical CPU p50 | Graph publication CPU p50 | Paired CPU change |
| --- | ---: | ---: | ---: |
| 8,192 | 33.20 ms | 32.80 ms | −8.45% |
| 32,768 | 48.43 ms | 45.14 ms | −0.34% |
| 100,000 | 108.82 ms | 84.43 ms | −21.24% |
| 1,000,000 | 1008.87 ms | 699.34 ms | −24.83% |

The small cohorts are mixed; the 32,768 paired CPU result does not establish a
gain despite different marginal medians. At one million iterations, wall p50 is
1013.13 → 720.04 ms (paired −24.20%). This is the private matched Native experiment,
not a claim that the earlier published unified image already contains the port.

The independent 32,768 recording preserves all 98 logical instruction/edge/call/
import rows exactly. Machine entries fall 31,417 → 14, with 31,403 successful
inline lifts and two canonical collection boundaries at the hot lift site.
Heap objects remain 65,545, collections six, peak live bytes 4,422,432 and traced
edges 192,146. Thus the improvement does not come from silently removing aliases,
completion nodes, graph ownership or collection work.

The port uses the existing execution-owned allocation callback, returning at the
original PC for cancellation, no heap, collection or failure. Mixed inputs with
no dependency return to the existing raw-result owner before allocating or
writing anything. Only selected raw alternatives are read; a deferred Either
operand may have an unusable indirect raw slot. All operands and both dependency
fields are initialized before publishing an aliased frame result. The ordinary
host path is unchanged apart from actual-work census.

Telemetry adds `future_lift_nodes`, `future_lift_dependencies` and
`future_lift_raw_results`; successful native publication counts actual nonzero
dependency fields, not just possible descriptor edges. Compiler decision metrics
are `future.lift_graph_sites` and `future.lift_raw_bailout_sites`. Disabled
recording emits no dependency-counting instructions. Host-only `hpir.future.lift`
spans still describe the canonical path; native site/source census and the owning
allocation scope describe native publication rather than inventing a host span.

Acceptance includes all 219 operation/carrier combinations with independent
numeric/Bool/null-test oracles, two producer identities, copied aliases, result
storage overlapping the original pointer/raw input, and unselected indirect-null
raw operands. The matrix checks exact node, dependency, raw-result and heap-object
census. Real gated-child checks retain pending order and one launch; existing
DAG/deep-chain/primary-failure/cancellation checks remain valid. A Native CLI
failure after an inlined lift retains exit 1, original ProcessStart range 20..56,
native error 2 and byte-identical stderr; a subsequent valid run still returns
the independent expected total. Raw frozen source, image, samples and profile
evidence are retained under `artifacts/benchmarks/native-future-lift/`.

## Independent whole-CLI x64 FutureLift replay

The native `4a36c44ba8d0…` source freeze starts at `6ca88a36a0f1…`
and overlays just the x64 FutureLift runtime and its work attribution.
It does not splice in the in-progress REPL carriers or LLVM emitter.
An independent 12-block randomized Linux x64 CLI replay uses the same
detached Process artifact on all arms and sends 1,000,000 operations.
The exact output `7000000\n` is checked in every recording-off process.
Median paired CPU improves **27.81%** (marginal p50 870.72 → 616.22 ms)
and wall improves **27.75%** (873.18 → 620.32 ms), both 12/12 faster.
The identical-control A/A arm gives +0.62% CPU and +0.79% wall.
The pair isolates runtime execution, not startup alone or source
compilation, and shares the same bound-program hash on all arms.

Separate 100,000-iteration diagnostic runs keep 100,001 logical lifts.
The candidate publishes 100,001 nodes and 200,000 dependencies,
inlines 98,633 of the lifts and drops machine entries from 98,650 to
17. The source/object/bound/staged Process oracle agrees across off,
auto and eager x64. A real missing executable with two inlined lifts
returns the same E0300, source range at the original `release` and stderr
bytes as the control; the real child success route then recovers.
Source manifests, typed route receipt, exact failure scopes and paired
measurements live in
`artifacts/benchmarks/latency-continuation/unified-cohort-x64-lift/`.
