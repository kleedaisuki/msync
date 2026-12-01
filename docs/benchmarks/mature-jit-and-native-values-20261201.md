# Native HPIR bottlenecks and ORC acceptance

The measured Linux x64 Native AOT image is `b4d14737f9db…`, compared with
`3abf3d05a88b…` from `44068d73`. Both ran the same checked corpus with
recording off for timing. Separately recorded traces attribute work; timings
from instrumented runs are not used in the latency comparisons. Raw
receipts, hashes and source-independent expected output are in
`artifacts/benchmarks/mature-jit/`.

| Execution boundary | What currently limits it | Measured result |
| --- | --- | --- |
| Source to executable | Repeated LLVM optimizer work and short-lived compiler allocations. InstCombine was the largest named pass; SROA and SimplifyCFG follow on different programs. | On the previous fixed image the optimizer accounted for 66% of Set compile time and 73% of B+ compile time in separate detailed recordings. In a separate exact optimizer replay with identical output, Set CPU improved 2.8% and B+ CPU was flat. See [original attribution](current-bottlenecks-44068d73.md). |
| Bound Unicode path manifest | Guest-to-host path and text calls are still frequent. Component projection now runs on the guest UTF-16 span, without a managed string/path round trip. | Eleven alternating same-bound-image pairs: default-policy CPU median 264.61 to 213.37 ms, paired median −19.3%; interpreter CPU paired median −8.4%. |
| Bound ordered collections | Host imports and repeated interior-owner lookup during GC marking. | Direct Set snapshot construction removed intermediate membership nodes. Broad Set wall latency improved about 15% across source/object/bound; reference Set bound was approximately flat. Direct B+ entries did not materially reduce simulated instructions and was not retained. |
| Ready Process Future demand | Already-completed values used to re-enter the host demand owner repeatedly. | Eleven native same-artifact pairs on an actual process, then 500,000 demands on its completed result: p50 135.79 to 29.43 ms, paired median −80.1%. Pending, failed and cancelled work still goes to its actual owner. |
| Cold LLVM execution | IR materialization, especially machine code generation and linking on large function bodies. | On the same native binary and bound input, four standard workloads were slower in explicit LLVM mode than in automatic x64 mode. On 2,097,152 signal inputs, LLVM CPU p50 was 597 ms against 453 ms for x64 auto, including compilation. |
| Short independent commands | Native AOT startup's initialized data reconstruction fixed cost. | `RehydrateData` was 27.65M of about 37.12M simulated instructions for `--version`; changing the backend does not affect that path. The exact current-image repeat did not reproduce the large initial wall regression; see [startup repeat and link counterfactuals](native-aot-startup-layout-20261201.md). |

ORC is confirmed on the native binary, rather than inferred from a selected
environment value: use diagnostics-level recording to see `jit.backend=llvm`,
actual code publication and executed machine instruction counts. The
[type matrix](guest-jit-acceptance.md) verifies 11 source kinds plus Word32
and scalar parse/math controls, each on source, portable and source-free
bound paths, against independent output and exact logical flow with the
interpreter. Native failure diagnostics for invalid Bool conversion match the
interpreter byte for byte and a subsequent valid run succeeds.

An independent Native AOT execution probe precompiles both engines and
alternates them on the same bound image, input, and exact output. This
removes cold code generation, but still includes the runtime's per-run
heap, frame, literal and input/output work. For 2,097,152 signal inputs,
the warm CPU median goes from 375.29 to 302.77 ms (paired −20.1%);
LLVM construction in that process took 206.32 ms versus 0.62 ms. The
standard signal case has the same direction (paired −19.3%), but saves
only around 2 ms of CPU per execution. The warm Unicode manifest improves
8.4% in this probe; the numeric record stream does not. This makes reuse
or cheaper materialization a prerequisite for frequent short requests,
not a blanket backend substitution. The diagnostic runner and raw rows are
in `native-warm-engine/`.

The collection-owner cache is measured separately from the table above:
on the same bound programs it reduced general searches from 38,263 to
18,877 for reference Set, from 190,504 to 94,258 for broad Set, and from
17,378 to 10,805 for B+. Object/byte liveness, collection count and exact
owner matches stayed unchanged. The sequential numeric control retained
its existing 123 general searches. These are collection-work counts, not
claims of a corresponding reduction in end-to-end time.

The checked core corpus has 36 cells over six workload families, two
distributions and three routes. Five other product groups contribute 44
completed cells; those results are mixed, not a universal improvement.
The later `47d1a52de0b9…` image repeated all 36 core cells with the same
oracles. Reference Unicode bound and broad Set bound improved 28.3% and
18.0% respectively in that wall-time cohort. Its independent 8,192-item
native-type microjourneys use nine CPU pairs on bound execution; Word32
improved 30.0% and `String` 8.4%. Smaller domains and the separate Process
fixture are mixed, so the complete native-type acceptance is not evidence
of a speedup for every native type. See `r3-core.json` and
`r3-default-native-types.json.gz`.

The optional Range-copy diagnostic is not in this coverage claim: its
unchanged baseline fails HPIR selection with `E0400` on
`ranges.transform`, which is not a timing sample. The first non-core wall
sweep also ran on a busy host; the startup/check repeat reports CPU and
simulated work as independent controls. Do not pool unrelated cells into one
speedup or treat the real LLVM acceptance as a faster default tier.

For the execution design and distribution contract see
[LLVM ORC runtime ownership and packaging](../design/llvm-orc-runtime-packaging.md).

## Isolated native code-generation level experiment

An isolated Runtime source snapshot tested a separate control from IR optimization:
keep `default<O2>` and its optimization target machine unchanged, but give ORC an
explicit host TargetMachine with native CodeGenOptLevel 2 or 1. Both alternatives
use the same builder path and the same CLR process. Production source was untouched.
The LLVM 22.1.8 [C binding implementation](https://github.com/llvm/llvm-project/blob/llvmorg-22.1.8/llvm/lib/ExecutionEngine/Orc/OrcV2CBindings.cpp)
copies the target machine's CPU, features, options, relocation model, code model and
codegen level into the JITTargetMachineBuilder, then destroys the supplied machine;
the LLJIT builder setter in turn consumes that JTMB. The independent O2 optimization
machine remains owned by the Runtime, as before.

Host: Linux x64, LLVM 22.1.8, .NET SDK 10.0.403 / CLR 10.0.14, CPU 12 affinity.
The same frozen `application-core/<name>/standard/17/candidate.mexe`, full stdin and
independent expected UTF-8 output were used for each alternative. Every execution
checks exact output and zero failed transfers. This tests LLVM code quality and
construction cost, not a Native AOT release image or the adaptive product policy.

| Frozen workload | Native codegen 2 → 1 compile CPU p50 (ms) | Paired compile CPU change | Materialize wall p50 (ms) | Warm execution CPU p50 (ms) |
| --- | ---: | ---: | ---: | ---: |
| Signal hysteresis | 219.069 → 198.454 | −0.6% | 103.154 → 92.475 | 10.070 → 9.830 |
| Unicode path manifest | 595.956 → 391.493 | −32.5% | 382.453 → 199.062 | 493.481 → 460.017 |
| Live policy dispatch | 538.452 → 410.445 | −23.4% | 347.904 → 216.375 | 269.399 → 256.684 |

Compilation has seven alternating pairs after discarding one cold pair. Each
sample creates a fresh ORC session, emits and optimizes the full module, resolves
all entries, then validates actual guest execution. CPU is measured with Linux
CLOCK_PROCESS_CPUTIME_ID; actual RuntimeTimeline phases supply wall attribution.
The signal compile distribution is noisy: the ratio of separate medians is −9.4%,
but median paired change is only −0.6%; use the latter as evidence of no established
small-module compile benefit. Unicode and policy both show substantial paired
reductions in materialization, even though their unchanged O2 phase had higher
median wall time with codegen1. Do not attribute that O2 variability to a changed
IR pipeline.

Warm execution is a separate recording-disabled experiment: precompile two images,
three warmups per image, then 15 alternating runs in the same CLR process. Warm
CPU changes are −2.4%, −6.8%, and −4.7% respectively. Per-run heap, frames, literals
and I/O are still included. Initial cold compilation rows are retained but are
not compared because the first image also warms the CLR and emitter.

Conclusion: explicit native codegen1 with unchanged IR O2 is a concrete candidate
for cheaper materialization; these three cases do not show a warm throughput
trade-off. A product default change still requires the exact Native AOT candidate
and broader frozen acceptance; it is not established by this managed experiment.
No speculative pure-IR O1 substitution was made.

Raw paired rows, phase samples, fixture hashes and the complete isolated probe
source/managed binaries are retained under
`artifacts/benchmarks/mature-jit/codegen-level/`. `isolated-probe.zip` contains both
runners and the frozen Runtime source. Reproduce the phase experiment by running
`frozen-managed/Msync.HpirRuntime.Tests.dll` with the three fixture paths; use
`Program.cs` / `Probe.csproj` for the separate warm execution runner. The archive's
project references describe its original `.temp/llvm-codegen-probe` placement.

The measured configuration was subsequently ported to the production binding,
without experimental environment knobs. Its compile and materialize spans expose
`codegen.optimization="1"`. The binding-only production smoke confirms native
49/99 returns, precise E0402 parse/unresolved-symbol errors, rollback, recovery,
cancellation and retained entry lifetime. An emitted ELF `.ltext` section has
8 actual executable bytes while `.text` is empty; object accounting now recognizes
LLVM's large-model text section as well. This section-name change is an actual
object-layout observation, not an estimated code size.

One baseline boundary matters: the isolated control and variant both use explicit
PIC/JIT-default code-model target machines. The former product ORC detectHost path
left relocation/code-model unspecified. Therefore the CodeGen2→1 contrast above
isolates codegen level within the tested explicit configuration.

The Native AOT product comparison is now also available: `00b742da5eb1…`
against `47d1a52de0b9…`, explicitly selecting LLVM on both, reusing identical
bound images and input, with no recording in timing runs. Seven alternating
pairs gave paired CPU changes of −21.1% for Unicode path manifest, −25.6% for
live-policy dispatch and +4.4% for the standard signal case; five signal
stress pairs gave −2.3%. All outputs matched the independent oracles. A
separate diagnostic run positively records codegen level 1 and actual text
bytes. These are product changes relative to the former explicit LLVM path,
not the comparison against the faster-to-start x64 default. Windows and
ARM64 do not inherit Linux x64 timing results. The exact raw receipts and
replay script are in `native-r4-codegen/`.

The same final binary was also timed under auto and LLVM, five alternating
pairs, on the frozen standard images. Child CPU p50 (auto → LLVM) was
26.1 → 203.1 ms for signal, 185.5 → 581.1 ms for Unicode manifest, and
46.4 → 407.0 ms for live policy. This is the fresh-process boundary:
the materialization win does not make eager LLVM a better x64 default.
See `native-r4-modes.json`.

The final Linux x64 CLI also passed archive extraction, manifest audit,
standard-library, source/portable/detached, and explicit LLVM smoke with the
locally source-built adjacent 22.1.8 sidecar. The archive receipt is under
`packaged-r4-smoke/` (500 audited payload entries). The local LLVM library
uses GLIBC 2.38 symbols on this Debian build host; this validates the package
mechanism, not the Ubuntu 22.04 ABI floor. The release build must use its
configured deployment-baseline runner, and Windows/ARM64 need their native
acceptance evidence.

## Ready native-type service ABI

`HpirReadyText` and `HpirReadyScalar` expose a shared Cdecl
`UInt64(IntPtr, IntPtr)` leaf ABI. These are native-callable entry pointers,
not a reflection/delegate dispatch table. Number results preserve their raw
binary64 bits and Bool results use 0/1; no boxed values or new guest layout
are introduced. The [Native AOT interop contract](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/interop)
requires blittable signatures, so Bool and UTF-16 characters do not cross
this boundary as marshalled CLR `bool`/`char` values.

The 16 read-only String operations use the existing guest UTF-16 span,
scalar-length/word and scalar-ordinal helpers, and the BCL's vectorized
span paths for long inputs. Text construction and full Unicode casing
remain with their allocating owner. The 21 scalar entries cover the
canonical short-integer Number parse, Bool parse, six math predicates and
all 13 Word32 operations. Word validation uses an exact UInt32 round trip;
fractional, nonfinite and out-of-range Numbers cannot equal the converted
word, independently of the unspecified overflow result of an
[unchecked floating-to-integer conversion](https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/builtin-types/numeric-conversions).
Negative zero remains admitted and Word32 results materialize positive zero.

A leaf never allocates guest storage, admits work, or throws an operation
failure across native code. `Unavailable=UInt64.MaxValue` is not a valid
result of these admitted operations. General/invalid Number text, invalid
Bool/word/count inputs, and UTF-8 byte-count inputs outside the leaf's
nonthrowing Int32 bound resume the unchanged canonical import before any
guest write or successful machine-call count. UTF-8 admission is not a
language size rejection: the original service still decides the result or
failure. Existing short-number and short-text direct x64 instruction
sequences remain ahead of the C ABI bridge. Both x64 and ORC use the same
leaf contracts where selected.

The established `machine_inline_calls` metric counts service completions
inside the guest machine region, including a C ABI leaf call; it does not
claim physical LLVM inlining, absence of CLR transitions, or no BCL work.
Source-specific canonical failures retain E0300 and the original cause.

Direct ABI checks passed Unicode scalar/ordinal ordering, malformed UTF-16,
8,193-code-unit spans, UTF-8 admission before payload access, signed zero,
NaN/infinity predicates, exact word/count domains and parser admission.
Actual Native AOT x64 failure/recovery receipts are in
`artifacts/benchmarks/mature-jit/native-types-runtime/x64-leaf-failures.json`.
The matched bridge-on/off source snapshot changes only x64 leaf selection;
its Word32 machine entries fall 388,310 to 5 with identical output.
Exploratory warmed managed execution records Word32 CPU 47.63 to 10.19 ms
and Unicode 189.06 to 172.31 ms, but its signal nonhit control is noisy.
The fresh managed-CLI samples have roughly 0.5 s of startup/JIT work and do
not establish a CPU win. These are mechanism controls, not replacements
for the Native AOT product pairs above. Raw rows are
`native-types-runtime/bridge-managed-kernel.json` and
`native-types-runtime/bridge-managed-cli.json`. The synchronous-owned-read
prototype was excluded from production without a controlled benefit;
`StandardTextInput` remains unchanged.

### Existing deferred-origin telemetry ambiguity

The ready-leaf failure replay also retains an existing distinction that
needs a separate focused observability change, not a silently altered R4
receipt. In the runtime-fed `fn parse(value: String) { value as Number }`
fixture, the error correctly points to `failure.msync:1:27`, range 26..41,
while the executing physical demand is owned by `<main>`, instruction 10,
range 131..171. The `hpir.execute` event's `attributes.source.offset/length`
are 26/15 after exception-origin projection, but its similarly named
`metrics.source.offset/length` remain 131/40 from the executing operation.
The exact cause, E0300, original CLI excerpt, once-only `before` effect and
sibling recovery all pass. The issue is the two source roles sharing one
field name, not a lost originating source or an incorrect native resume PC.
The raw event is retained in `x64-leaf-failures.json`; current R4 behavior
was frozen rather than conflating origin and execution-owner evidence.

## Independent-launch native object reuse

The Native AOT binding proof under `object-reuse/` captures raw relocatable ORC
object bytes in one process and loads them in independent launches. The sample
contains an internal guest-symbol relocation and an indirect call through live
state; different process helper and executable addresses still produce exact
native result 83. The saved object has 904 bytes and 33 executable text bytes.
In a representative invocation, compilation took 11.476 ms, whereas object
loading took 0.543 ms (LLVM/session startup excluded from both and reported
separately). These are mechanism receipts, not an HPIR application benchmark.
The load run has only add/link-object spans and clears caller byte arrays before
calling the native entry. No parse, IR optimization, optimizer target-machine
construction or machine-code generation is replayed.

The same owner recovers after malformed-object rejection, a partial invalid
batch, missing-entry rollback and cancellation. An 8,389,624-byte native object
also executes successfully while the optional 8 MiB cache capture is declined.
The complete native executable, source snapshot, object and hashes are retained
in `object-reuse/native-reuse-proof.zip` and `sha256.json`. The public integration
must additionally remove all process-address constants from HPIR emission and
bind cache identity to the execution-state/helper ABI; this binding proof does
not substitute for that full-program integration.

## Cache-hit native setup boundary

The object-cache continuation isolated initialization with the actual packaged
LLVM22.1.8 sidecar (`e4add657cf9f…`, 77,599,432 bytes), a Native AOT probe with
`InvariantGlobalization=true` matching the CLI, and CPU12 affinity. Seventeen
independent launches retained all rows; the following phase medians exclude the
first two. Leaf phases time real API calls; outer phases include the diagnostic
probe's printing overhead and should not be added to their own children.

| Initialization phase | p50 ms |
| --- | ---: |
| NativeLibrary.Load / dynamic loader | 6.048 |
| C API export binding | 0.060 |
| Native target initialization | 0.597 |
| Explicit codegen target-machine template | 0.346 |
| Consuming JTMB bridge | 0.039 |
| LLVMOrcCreateLLJIT | 0.672 |
| Process symbol generator and session helpers | 0.009 |

The full native API setup (exports plus target initialization) is0.692ms, and
execution-session creation is1.119ms. Together with loading and helper setup,
binding initialization is about7.87ms. The independent probe's total process CPU
median is15.643ms; its process wall median is16.620ms. These are separate-process
mechanism measurements, not an exact replacement for the product's cache-hit
journey. The constructor does not account for a whole20–25ms product setup cost.
The real product helper-bank trace also takes only about0.025ms on the detached
numerical fixture, so neither helper-bank scanning nor export probing explains
that larger gap.

The sidecar has44,821 ELF relative relocations,3,552 GLOB_DAT and1,728 absolute
relocations. .NET's [native loader](https://github.com/dotnet/runtime/blob/v10.0.0/src/native/libs/System.Native/pal_dynamicload.c)
already uses`dlopen(..., RTLD_LAZY)`; replacing NativeLibrary with direct dlopen
cannot expose an unused lazy-loading optimization. LLVM22's supported C API
provides LLJIT construction, not a standalone execution-session constructor or a
builder data-layout setter that bypasses target-machine setup. Removing mandatory
initialization or changing symbol-interposition behavior would alter the
integration contract for a small fraction of the measured cost. No such change
was made.

An earlier non-invariant host probe included ICU initialization caused by first
culture access. That attribution does not transfer to the invariant-globalization
product and is excluded from the table. Raw rows, exact native executable, source
and typed measurement runner are retained in
`artifacts/benchmarks/cache-continuation/llvm-startup/`.
