# Guest JIT acceptance and measurement

2026-12-01 · Fixed starting point: `44068d73`, .NET 10 Native AOT CLI,
HPIR format 8 / HIR format 4. This note owns independent contract coverage
and measurement boundaries for the mature guest-JIT work. Product architecture
and native-code policy belong to the runtime design, not the benchmark driver.

## What “all native types” covers

The authoritative public source-value alternatives are the `TypeKind.Any`
members in `src/Msync.Core/Types/TypeKind.cs`. `Scope` is the internal/wire
identity for the user-facing `Object` type; source renaming must not silently
change the wire flag or physical ABI. `Storage` is internal runtime state,
not another public source type; `Never` has no runtime value.

| Value | Current acceptance owner | Required concrete behavior |
| --- | --- | --- |
| Null | HPIR scalar/union, nullable-vector checks | Exact tag/payload, nullable joins, absent versus present-Null, discard without premature demand |
| Bool | Scalar casts, machine primitive boundary checks | Narrow-byte return/argument/load/store, branch truth, ready/deferred carrier, exact surrounding bytes |
| Number | Scalar imports/casts/remainder, ordered-calibration | Full binary64, NaN and signed zero, strict operation order, runtime-fed operands, exceptional fallback domain |
| String | String/live-text/text-observation/text-chunk checks | UTF-16 storage with Unicode scalar indexing/order, nonmoving identity/lifetime, actual allocations/reuse, gated completion |
| Path | Path/connection-display/directory-authority checks | Raw versus native spelling, detached anchor, live working-directory selection, endpoint qualification, source-owned errors |
| Range | Range/transform/counted/zip/nullable-vector/quantifier checks | Snapshot membership, element identity and finite representation, one cursor lifetime, exact stop/cancel/unwind, no speculative demand |
| Function | Default fixed/indirect calls, closure-GC and promotion | Captured addresses and callee snapshot before argument mutation, direct/indirect ABI, callbacks, deep calls and native return |
| Object | Field-snapshot/global/session and physical collection | Alias identity, concrete layout alternatives, mutable projection, exact/interior roots, transitive edges, stable global/old-submission owners |
| Process | Process-source/cooperative/future/number-effect checks | Inert handle versus actual admission, gated stdout/stderr/exit, no host pointer retained across a suspension, settle/cancel/cleanup |
| Connection | Connection-display and path-source checks | Selected local/SSH/WSL identity and formatting without accidental connection, qualification and exact diagnostic origin |
| Type | Type and session checks | Exact finite witness/identity and type alternatives through calls/fields, no reconstruction at artifact load |
| Internal Storage | HpirRuntime and physical ABI controls | Owned native stack/heap/vector state, widths/alignment, spill/reload, helper write aliases, roots and disposal |

Use current `tests/HpirPipeline` and `tests/HpirRuntime`, plus product CLI
journeys. Older `tests/NativeTiering` hosts target retired Native2 APIs;
NumberExecution/ObjectAllocations/LibraryMatrix VM hosts are historical and
must not be relabeled as HPIR/JIT evidence.

### Current 6ba native-family screen

The exact Native AOT image `6ba068bec4ec…` passed all eleven public TypeKind
families plus Word32 and parse/math controls at 32,768 runtime-fed iterations,
physical versus default-auto execution, exact independent output, identical
logical flow, and detached execution with the original source/object absent.
Command: `taskset -c 9 python3 tests/Performance/Hpir/types_matrix.py --binary
artifacts/benchmarks/latency-continuation/candidate-final/msync --work
.temp/native-object-coverage-6ba --route bound --size 32768 --samples 1
--warmups 0 --mode off --mode auto`.

| Native value | Executed source contract | Remaining repeated boundary in this screen |
| --- | --- | --- |
| Null | Runtime-fed nullable Number selection and guarded projection | None after promotion |
| Bool | Bool guest call, mutable loop state and branch | None after promotion |
| Number | Runtime arithmetic recurrence through guest calls | None after promotion; numeric ORC work is owned separately |
| String | Unicode scalar length and UTF-8 count across calls | Ready leaves inline after warmup |
| Path | Runtime path selection, filename/extension projection, text length | Repeated FromText/Join construction, all host calls; 326,789 machine entries |
| Range | Fresh materialized three-element snapshot and traversal | Allocation first/collection boundaries only |
| Function | Escaping closure, mutable capture and repeated indirect call | None after promotion |
| Object | Fresh object, alias mutation and conditional field projection | Allocation first/collection boundaries only |
| Process | Real released child, independent exit projections and lifted arithmetic | 32,768 FutureLift calls remain host; 31,417 machine entries |
| Connection | Runtime SSH/WSL selection, qualification and String projection | Ready qualification/text leaves inline after warmup |
| Type | Runtime Number/String witness selection and containment | Ready containment inline after warmup |
| Internal Storage | Heap/frame/vector state exercised by every fixture | Exact physical lifetime controls remain HpirRuntime's owner |

This is value-family coverage, not coverage of every exposed native routine.
Regex match/group Objects, byte-file Range results, live text/directory cursor
lifetimes and external transfer streams require their dedicated journeys; they
are not additional TypeKind alternatives. A one-sample timing screen is not a
speedup claim or a cross-workload ranking. The largest observed boundary count
here is Path construction, before already-optimized component queries. The
initial recommendation is to remove this pure construction boundary while
preserving all 48-byte Path fields and dynamic directory authority; Process
FutureLift is the next explicit measured candidate. Heap-owner and numeric ORC
changes remain outside this investigation's ownership.

## Artifact and CLI acceptance

1. Compile real source through the ordinary compiler at relevant O0–O3 levels.
   Encode/decode relocatable HPIR, bind without source, encode/decode executable
   HPIR, remove original source/object inputs and run from an unrelated CWD.
2. Compare the *same bound artifact bytes* under physical (`MSYNC_JIT=off`),
   default adaptive (ambient policy removed), and eager diagnostic
   (`MSYNC_JIT=force`) execution. Check independent stdout/files/exit status,
   exact diagnostic code/cause/source range and recovery; equality between
   two engines alone is not an independent semantic oracle.
3. Keep direct compilation and staged
   `analyze -> lower -> optimize -> codegen -> bind -> run` equivalent.
   Resume each checkpoint in another process without prior source/HIR. A
   post-middle-end checkpoint must not rerun optimization. `codegen` produces
   HPIR, not guest host-machine code; guest JIT occurs at runtime.
4. Check passive disassembly/editor/source navigation, malformed/truncated
   artifacts, old-format rejection and conflicting checkpoint optimization.
   Preserve established diagnostics rather than adding a legacy execution
   fallback. Artifact reading may link but may not reanalyze producer facts.
5. Actual REPL continuation must retain old code, globals, captures, literals,
   pending processes and source identity across successful and failing later
   submissions. Session reset releases execution-owned code/resources.

Existing product entry points: `tests/HpirPipeline/cli_journey.py`,
`tests/Msync.EndToEnd/hir_artifact_journey.py`,
`tests/Msync.EndToEnd/artifact_disassembly_journey.py`, and the ordinary
compiler checkpoint journey documented in
`docs/design/compiler-stage-checkpoints.md`.

## Differential physical ABI acceptance

The current machine-block control already compares exact logical
`vm.instruction`, `vm.edge`, `vm.call` and `vm.native` flow for one identical
signal artifact. Extend this principle across materially different type/host
boundaries. Registers, native entry counts and helper crossings may improve;
logical source effects, taken edges, guest calls and instrumentation coverage
must remain equivalent for the same program and input.

Discriminating controls are:

- U8 versus U64 and unaligned addresses; finite union tag/payload moves;
  aggregate return destination snapshot; more live values than registers;
  spills/reloads across branches and guest/host calls.
- Direct/indirect calls, recursion crossing stack segments, closures whose
  mutable cells alias arguments, callee identity changed by an argument,
  host/helper writes through pointers that alias a cached scalar.
- A real allocation/collection with suspended caller roots, transitive edges,
  heap-interior borrow, stack-only borrow and immutable literal-bank pointer.
  Verify contents/identity and actual reclamation, not only collection counts.
- A genuine incomplete host operation with live values across park/resume,
  precise owning source on failure, cancellation at back edges/call/await,
  cleanup with multiple outstanding primary causes, then successful reuse.
- Executable code ownership and publication: never writable and executable at
  once; active/suspended frames retain valid code and constant/global banks;
  invalidation/cache eviction may not free a live return/resume address. Test
  actual invocation/session ownership if the new architecture introduces
  persistent caching. Cross-platform machine support requires real platform
  evidence, not a Linux instruction-byte unit test.

Production detailed telemetry must identify the owning function/source, actual
phase/pass work, allocation/spill/materialization decisions, publication/cache
outcomes, and concrete native-to-host boundary causes. Disabled recording must
not perform per-site export work. Telemetry assertions concern actual paths;
nonzero native-entry count alone does not prove a useful JIT or type coverage.

## Measurement boundaries

| Question | Appropriate observation | Separate from |
| --- | --- | --- |
| User source latency | Frozen Native AOT CLI, standard corpus source route, alternating before/after, independent oracle | Exporter/profile time; compile-only phase estimates from median subtraction |
| Compiler cost | Fresh `compile -O2` process on identical frozen source; checkpoint starts for phase attribution | Guest execution; historical retired component hosts |
| Runtime payoff | Each compiler's own bound artifact for end-to-end effects; same-artifact ablation for runtime causality | Binding and source setup; startup subtraction |
| Promotion and native code cost | Separate recording of emission/analysis/allocation/publication with actual work counts and boundary reason | Timed telemetry-off production latency |
| First versus warm invocation | First execution and repeated same-image execution only if the product really reuses code across invocations; otherwise real hot guest loops and REPL sessions | Fresh-process CLI startup; artificial code-cache prewarming |
| Resource trade-off | Managed allocation traffic, native heap/code live/peak bytes, actual collection/reclamation, child CPU and wall | RSS versus allocation traffic; inclusive overlapping spans |
| Broad effect | Existing six groups and separated input shapes/routes/transports; affected optional controls | A universal pooled score without workload-frequency evidence |

The baseline's native counts (for example 94.5% machine instructions in B+)
are a census, not proof that its remaining boundary cost is small. The current
bottleneck note records `Execute`/`CallPath`/`InvokeImport` costs and compiler
InstCombine/SROA/CFG allocation evidence; preserve those named mechanisms as
controls rather than merely changing promotion thresholds.

Root owns official timing CPU windows; independent light acceptance uses CPU 11.
Fresh Native AOT images must use the matching toolchain. All raw samples,
fixture/artifact/image hashes, exact commands, effective JIT policy, oracle
status and incomplete coverage remain inspectable. Diagnostic forced-native
runs establish correctness and mechanism, not a recommendation to force that
policy in production.

## Independent implementation and first accepted native image

The maintained CLI driver is `tests/Performance/Hpir/types_matrix.py`, with
independent generators/oracles in `type_fixtures.py`. The eleven public type
fixtures are complemented by Word32 (all thirteen operations) and ready
Number/Bool parsing/scalar-math controls. It freezes complete product payloads,
records source and artifact hashes, child CPU/wall samples outside verification,
checks exact per-image logical flow, and verifies detached bound execution.
LLVM profiles use diagnostics so the runtime timeline actually exposes backend
identity; the other profiles use instructions. Their profile durations must not
be compared as matched-detail timing observations. Both levels retain exact
instruction/site counters. A requested LLVM run must positively identify
`jit.backend=llvm` or `dispatch.engine=...machine.llvm` and record nonzero
native guest instructions. An old binary ignoring `MSYNC_JIT=llvm` is rejected.
Managed apphost/DLL acceptance is supported, explicitly labeled as managed
rather than Native AOT performance evidence.

Baseline `44068d73` passed all eleven types at size 16, all three routes,
off/auto/force, with independent oracles, exact logical flow and detached
replay: `.temp/jit-types-baseline-smoke/result.json`. Type and Process also
passed the named checkpoint pipeline. Word32 and scalar-parse controls passed
separately at size 9: `.temp/jit-types-leaves-baseline-smoke/result.json`.
These are acceptance observations, not timing comparisons.

The first real Native AOT candidate at
`artifacts/benchmarks/mature-jit/candidate/msync` passed all thirteen fixtures
at size 17 on source/object/bound routes, physical off versus explicit LLVM,
with positive ORC identity, nonzero native work, exact instruction/edge/call/
import flow and source/object-absent execution. Receipt:
`.temp/jit-types-native-first/result.json`. The receipt's frozen payload hashes
identify the exact snapshot even if a later candidate is published at the same
path. Type, Process and Word32 additionally passed
`analyze/lower/optimize/codegen/bind` and LLVM execution in
`.temp/jit-types-native-staged/result.json`. A managed DLL+dotnet-host smoke
also passed, separately labeled in `.temp/jit-types-hosted-dll-smoke/`.

### Direct ORC physical control

`tests/HpirRuntime/HpirLlvmChecks.cs`, selected by `llvm-test`, uses
`HpirMachineImage.Compile(..., useLlvm: true)` directly. It validates encoded
and reloaded physical programs rather than relying on an environment variable
that could select another engine. It independently checks:

- U8/U16/U32/U64 writes at unaligned addresses, a guest helper's aliased write,
  pre-call value snapshots, narrow guest arguments/returns, and exact adjacent
  sentinel bytes (including raw NaN bits).
- Fifty binary64 operations covering signed zero, subnormals, finite extremes,
  infinities, and signaling/quiet NaN payloads, with exact result bits.
- Identical logical instruction/edge/call/import flow and repeated invocation
  on the same compiled image, without claiming a product-wide persistent cache.
- Twenty thousand nested guest calls crossing native-stack segments with a
  live parent alias and pre-call snapshot.
- The existing collection control's suspended exact root, transitive edge,
  heap-interior borrow, stack-only borrow and actual reclamation.
- A real three-frame host clamp failure retaining its exact cause/span and
  frame cleanup, followed by separate successful execution.
- Cancellation at an actual native backedge only after a preceding real output
  effect, preserving its source and printing that effect exactly once.

Isolated build/run commands (CPU 11):

```sh
DOTNET_ROOT=$PWD/.temp/hpir/sdk taskset -c 11 .temp/hpir/sdk/dotnet build \
  tests/HpirRuntime/Msync.HpirRuntime.Tests.csproj -c Release \
  --artifacts-path .temp/jit-abi-build -m:1
DOTNET_ROOT=$PWD/.temp/hpir/sdk taskset -c 11 \
  .temp/jit-abi-build/bin/Msync.HpirRuntime.Tests/release/Msync.HpirRuntime.Tests llvm-test
```

Logs: `.temp/jit-abi-build.log`, `.temp/jit-abi-llvm.log`. This is direct
semantic/ABI acceptance, not a component timing benchmark.

### Failure and recovery evidence

Actual AOT source journeys on both physical and LLVM engines preserve `E0300`,
concrete cause, original function source excerpt, one preceding `before`
effect, failed command outcome and completed exporter for invalid Number text,
invalid ready Bool text, Word32 operand and Word32 shift-count errors.
A subsequent EOF sibling command succeeds. Receipt:
`.temp/jit-type-failure-probes/result.json`. Failed ready-leaf admission resumes
the canonical service; it does not manufacture a false/zero successful result.

Explicit LLVM with `MSYNC_LLVM_LIBRARY` pointing to an absent owned path returns
nonzero `E0402` and the concrete loader chain, with zero guest output. Native
emit, promotion, execution and command spans are failures in a complete
exporter session; artifact input identity is retained. Removing the override
lets the same bound artifact execute successfully. Evidence:
`.temp/jit-missing-llvm/{stderr,failure.sqlite,recovery.stdout,recovery.stderr}`.
The first candidate's CLI diagnostic omitted source/artifact identity even
though its execution telemetry had the main source identity. This was reported
and corrected by the runtime owner. Native AOT R3 (`47d1a52de0b90801…`) was
independently checked against the same detached image: its `E0402` preserves
the original loader chain and `control.msync` range `12..33`, independently
matched to the original `read_line()` expression. The failed exporter session
completes, and the same valid sibling invocation then succeeds with output
`41161` and empty stderr. Receipt:
`.temp/jit-missing-llvm-r3/result.json`.

### Existing producer gap, not accepted coverage

A Future String argument crossing a guest call and converted to Bool is not yet
admitted by the producer. With a real `io.read_line`, both the fixed
`44068d73` baseline and first ORC candidate produce `E0400`:
`a text completion crossing an unfinished physical carrier boundary` in
`fn parse(value: String) { value as Bool }`. Observing that result as String
instead hits `msync.value.convert.2` at the caller. The exact source and baseline
failure logs are under `.temp/jit-type-failure-probes/bool-observed-branch/`
and `bool-observed/`. Ready Bool conversion, the Type fixture and successful
Future controls are separate accepted paths; they do not prove this missing
producer path. Discarding an unobserved deferred conversion correctly produces
no error and must not be used as a negative-test oracle.

## Authenticated per-user ORC object-cache acceptance

The continuation's reusable harness is
`tests/Performance/Hpir/cache_journey.py`. It runs real CLI processes in
explicit LLVM mode over the exact same bound artifact with original source and
portable object absent. It freezes the product payload and retains its hash,
artifact identities, complete process commands/outcomes, independent oracle,
actual backend/native work, logical-flow fingerprints, and cache/compile/load
telemetry. It neither mocks object callbacks nor infers a hit from output or
elapsed time. Cache-store paths, private mode/size facts and public object-key
identities are observed; authentication-key contents are not read/exported.

The two small default controls are the existing signal-hysteresis application
(seed 503) and the all-thirteen-operation Word32 source fixture. Coverage:

- A new private store has `empty-slot`, one `hpir.llvm.compile`, no object load;
  the next independent process has `hit`, zero compile, one
  `hpir.llvm.load_objects`, and the same logical instruction/edge/call/import
  fingerprint. Guest stdout exactly matches the Python oracle in every run.
- A semantic artifact change adds a checked output line. It misses, then hits
  its own object; the original also recovers its own slot. Legitimate 128-slot
  collisions use `different-key` rather than being rejected as impossible.
- Recording-off executions create a distinct machine-code identity, run with
  exact output and reuse the same stored object on repetition. Returning to
  diagnostics retains the original correct instrumented flow. An observed
  profile's hit is not presented as evidence that an unobserved timing hit.
- An owned cached record is corrupted while retaining its key/header. The read
  reports `entry-authentication`, compiles/publishes fresh code and stores a
  replacement; the next process hits it. Initial full receipts corrupt the
  authentication tag; the maintained harness strengthens this to corrupt a
  byte inside the actual object payload, leaving the tag unchanged.
- `MSYNC_JIT_CACHE=off` explicitly compiles without cache read/load and leaves
  the owned store unchanged. A configured path occupied by an owned sentinel
  file reports `store-unavailable`, preserves the sentinel and still executes
  the same LLVM program correctly.
- Four concurrent fresh writers into one absent store complete with exact
  output and valid miss/hit outcomes. Four subsequent concurrent readers all
  hit without compiling. The final store contains only the private key and
  complete bounded-slot entries, with no abandoned temporary files.
- Default per-user policy is exercised on Unix by an absolute project-owned
  `XDG_CACHE_HOME`, never by writing test artifacts into the actual account's
  cache. It misses then hits. Unix store/key/object permissions remain private.
  Windows default-directory selection is explicitly not claimed by this local
  Linux acceptance; explicit store logic remains the portable test path.

Managed acceptance passed at
`.temp/cache-cli-managed-acceptance/result.json`. R5 Native AOT
`1aa164c680739d56a575ed6d6ca32e131d332ba325a84bb84109a3d6b7ce25ab`
passed both default controls, 25 independent process observations per case,
including unavailable-store handling:
`.temp/cache-cli-native-r5-acceptance/result.json`.
These are mechanism/functional observations under diagnostics, not paired
production latency comparisons.

R6 Native AOT
`0eabea27a195f9b397bf131190e58054624f9555c7ae8f69951dac6a1de67b6f`
additionally passed the same complete scenario set for existing B+ inventory
and Set workloads, seed 503, size 64. Each had 25 independent observations,
including concurrent writers/readers and recording-off objects. The actual
cached hit had zero compile/one object load and **364 B+ / 124 Set ready native
allocator callbacks**, with no no-heap/collection/failed callback outcomes in
these small controls. Thus the loaded object calls the current process's
allocation owner rather than retaining a stale address or merely taking the
old canonical fallback. Receipt:
`.temp/cache-cli-native-r6-containers/result.json`.
The allocator's rare exception-census change after the R6 source snapshot is
not claimed as exercised by these normal-success cache cases.

The type matrix now records requested/effective cache policy and profile cache
outcomes without changing the environment policy. Its additive metadata update
was exercised with `MSYNC_JIT_CACHE=off` and a positively identified native LLVM
Word32 run in `.temp/cache-policy-matrix-smoke/result.json`. Recording-off timing
continues to preserve the selected/default per-user cache policy; separate
cold/hit measurements must declare preparation and counter-mode identity.

The strengthened actual-object-payload corruption probe also passed on R5:
`.temp/cache-cli-object-payload-corruption/result.json` (Word32, size 16,
two cold writers/two warm readers, 21 independent process observations).
A byte inside the object payload was flipped while preserving the original
header/key and authentication tag; the product reports `entry-authentication`,
recompiles and refreshes, and the next process loads the replacement. This
separately verifies that authentication covers native object bytes, not just
that a damaged tag is rejected.
