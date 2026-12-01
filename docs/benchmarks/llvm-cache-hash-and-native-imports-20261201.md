# LLVM cold hash startup and native import coverage

## Causal choice

The existing packaged 6ba image was replayed on unchanged frozen bound artifacts
with the release-owned LLVM 22.1.8 sidecar. Diagnostics attributed4.8–6.9ms to
identity hashing for11–75KiB identities. A matching invariant-globalization Native
AOT probe isolated the first incremental SHA provider construction at 5.8–8.2ms;
actual2259-byte hashing was0.015ms and the subsequent HMAC0.067ms. Independent
whole-CLI `openat` confirms the platform path loads libssl/libcrypto and the bounded
LLVM path does not.

Known-cold function omission was rejected for the first common controls: signal
executes9/9 retained functions, numeric3/3, Unicode4/4 and policy4/4. Splitting
those modules would sacrifice direct guest links without avoiding their work.
The more useful measured cold intervention reuses already-loaded LLVM SHA256
through an optional versioned C ABI, preserving exact SHA/HMAC and cache bytes.

## Actual independent-launch comparison

Candidate Native AOT SHA256: `a2c82188ffbeb3fb18cdbf37107fb43a073996d5daa4f54a2e20916769288f81`.
Every lane uses this same binary and the same frozen artifact, input and independent
oracle. The platform/native controls differ only in LLVM sidecar: baseline
`e4add657cf9f…` versus the additive-extension build `a07a645195d0…`. Both are LLVM 22.1.8
and have the same 77,599,432-byte file size. CPU8; recording off;17 rotating/alternating
triples per standard workload and 9 per long/typed control, after an uncounted
warmup. Child CPU includes the complete invocation and waited child processes.

The authenticated object entry is populated once by the platform lane and reused
by both providers. Exact entry SHA256 and mtime remain unchanged through the full
cohort: no provider mismatch or hidden recompilation explains the timings. The
separate auto lane is default x64 selection on that same executable, not a cache
implementation comparison.

| Frozen workload | Platform cached LLVM CPU p50 (ms) | Bounded native SHA CPU p50 (ms) | Paired CPU change |
| --- | ---: | ---: | ---: |
| Signal standard |47.201|39.502|−13.07%|
| Numeric records standard |44.688|35.083|−20.28%|
| Unicode manifest standard |193.153|188.287|−5.19%|
| Live policy standard |56.560|50.753|−11.66%|
| Set standard |74.014|72.669|−2.11%|
| Sensor standard |46.559|39.117|−16.43%|
| Signal 2,097,152 |341.966|342.571|+0.60%|
| Type 8,192 |32.614|27.268|−17.99%|
| Type 1,000,000 |58.855|58.299|−3.63%|
| Remote Connection 8,192 |37.496|31.134|−21.63%|
| Remote Connection 1,000,000 |238.667|235.244|−0.96%|
| Process 8,192 |43.317|36.810|−16.61%|
| Process 1,000,000 |1086.726|1099.845|−0.14%|

Separate medians and paired changes are not interchangeable. In particular, the
million-Process marginal medians increase while median paired CPU is near zero.
All rows, including this distribution, remain in`artifacts/benchmarks/jit-tier/native-pairs.json`.
The bounded native choice removes short-path provider startup; it does not claim
a uniform hot-loop speedup. Standard LLVM controls remain slower than x64 auto.
On the 2,097,152-sample signal control LLVM remains13.04% less paired CPU than auto.
Automatic x64 backend selection is unchanged.

The runtime wrapper agrees with platform SHA/HMAC over 104 message/key boundary
cases plus RFC4231 case1. The source-built native bridge has its own 61-vector
receipt including chunking, reject-before-read length behavior and full ORC smoke.
See the [ownership and budget contract](../design/llvm-orc-runtime-packaging.md#bounded-cache-digest-backend).

## Promotion coverage and remaining hot boundaries

On Linux x64, automatic promotion is per function after the existing physical-work
budget (at least16384 instructions, or64 per function instruction), with a four
native-caller threshold for linked targets. Its backend remains the small x64
emitter. Explicit LLVM eagerly lowers the whole program module and benefits from
direct guest links and process-independent native-object reuse. On ARM64 the
existing automatic backend uses per-function LLVM. Local packaged acceptance and
these timings are Linux x64 only; Windows/ARM64 native acceptance remains external.

LLVM directly emits physical scalar/control/load/store and guest call/return paths,
F64 math/remainder, supported scalar/text leaves, Type display/containment, ready
Future demand, native Path spelling, and allocator callback fast paths. Pending
work, GC-required allocation, failed predicates and effectful imports resume their
canonical host owner at the original instruction. This is native execution of
selected ready paths, not wholesale native execution of every service.

The initial typed cohort exposes two clear omissions in LLVM compared with x64:
remote Path qualification and independent Process result-projection construction
still take generic host boundaries. The million-Connection control is235ms in
LLVM versus65.7ms in auto despite the same tagged endpoint and 48-byte record.
The following isolated emitter experiment tests reuse of the established x64
record/callback semantics, rather than a new representation or weaker effect model.

## Ready Connection and Process paths

An isolated Runtime source snapshot differs only in the two emitter paths and
an allocation-pointer helper extraction. Five post-warmup Native AOT runs use
precompiled LLVM code and the same million-operation bound programs. Remote
qualification CPU p50 falls 222.213→39.978ms; Process projections fall 987.092→924.897ms.
The Type negative control is 20.748→21.128ms and does not execute either new path.
These are warm, mechanism-specific probes, not complete CLI latency comparisons.
The earlier managed probe showed a strong Connection improvement but transient
Process tiering variability; Native AOT, not the CLR transient, justified the port.

The LLVM implementation uses the same representations as x64: it checks SSH/WSL
before any output mutation, captures borrowed inputs into SSA, and initializes
all 48 bytes of the established Path record. Local/environment/executable endpoints
exit to their original host owner. Process projection first captures its source
handle, obtains a distinct cleared cell from the existing owning allocation
callback, writes dependency/operation, then publishes the result. It does not
observe a Task, reuse a completion identity or demand the process earlier.
`process.projection_sites` and`connection.remote_qualification_sites` instrument
both whole-module and source/function emission decisions.

The resulting standalone image 71c270cf939a… passes all 13 public-type/control
fixtures under physical, automatic and explicit LLVM execution at 32768 runtime-fed
iterations: exact oracle, complete logical instruction/edge/call/native flow and
detached source-free execution. The real gated process journey additionally checks
pending Number/Bool lenses, aliased result/source, distinct deferred identities and
one actual child under physical/x64/LLVM. Connection O0–O3 checks cover SSH/WSL,
Object fields, original Path-to-Number failure and one shared function selecting
remote/local/environment behavior with exact inline1 and retained source range.
Missing-process error text/excerpts and native error2 match the pre-port image
byte for byte. The independent package smoke passes with 502 audited manifest
entries, stored object then a fresh-process native-hash cache hit. This host-built
package still requires glibc 2.38; it is not Ubuntu22.04/glibc 2.35 acceptance.

The combined 817585917d8c… image is a separate integrated comparison, not another
isolated emitter counterfactual. Against a2c82188…, with the same extension sidecar,
its million-Connection cached-LLVM control uses 69.16% less paired CPU, and
million-Process 13.11% less. At 8,192 operations Connection is 21.19% lower while
Process is near parity (−0.75%). These rows retain whole-process setup and the
other integrated Runtime changes; see`unified-imports-pairs.json`. Default auto
selection remains unchanged, and these effects do not establish that LLVM beats
auto on every typed control.

## Preserved numerical timing delta

The integrated cohort reports 2M/4M signal paired CPU changes −3.79%/−1.68% versus
a2c82188…, but8M is +8.95%. A separate 11-pair repeat remains +7.28% CPU and +10.08%
wall. Both results are retained rather than pooled into the smaller controls.
All four signal inputs use exactly the same 25,112-byte relocatable native object,
SHA256`b851e6f73e1e76776d406bd860dcb53a71ea3bb9ab51c2a4f40165e0e9ac61df`,
across both executable images; no hidden recompilation explains the delta.
The signal loop has no collection and no per-iteration host boundary. This narrows
the unresolved difference to live data placement, native helpers or whole-process
runtime/host effects rather than a different LLVM arithmetic instruction stream.
Concurrent pinned Ubuntu22 source builds were running on other reserved CPUs;
absolute values from this cohort must not be pooled with the earlier idle cohort.

A diagnostic entry proxy varies State placement without changing the saved
object. Fixed offsets do not consistently improve both images; a 0-mod-64 copy can
remove the between-image difference partly by slowing the control. That copied
context is a finite-only diagnostic and is not cancellation-compatible production
ownership. Its first implementation incorrectly intercepted guest returns and
was discarded; the corrected diagnostic restores original entry-table pointers
while running the native body. A separate direct RunCore stack-storage experiment
uses the same field offsets and actual cancellation-owned State, avoiding that
proxy limitation. No production alignment change is justified merely by assuming
cacheline alignment helps every invocation. The original timing delta remains an
open integrated-image observation unless a discriminating experiment resolves it.

The direct Native AOT RunCore storage experiment now has a matched result:
64-byte aligned State versus the original local is−0.36% median paired CPU
(p501325.21 versus1322.41ms). A layout-neutral A/A control, using the same
executable but forcing both requested arms to the original storage, is−1.78%.
Thus this experiment does not justify a production alignment change. Production
RunCore remains untouched. Sources, native host and A/A adapter are retained
alongside the first/corrected finite-only diagnostics in`state-layout.zip`.

An independent 24-block rerun pins CPU 4 and uses all 24 permutations of
four arms (two exact copies of each executable/cache pair). The 8,388,608
inputs, bound artifact, LLVM shared library and cache entries are fixed;
each invocation checks independent stdout and empty stderr, and all cache
hashes and mtimes remain unchanged. The four candidate-vs-control estimates
range from **−2.41% to −0.51% CPU**; the identical control A/A difference
is −2.38% and the candidate A/A difference is −0.37%. The earlier CPU-8
+7.28% result does not reproduce under this protocol. The new cohort does
not establish a speedup or a cause for the earlier timing difference.

An additional recording-off Callgrind pair on CPU 0 under the same fixture
resolves **7,123,636,891 self instruction reads** in the mapped native
object in each executable (~93.75% of each whole process). Under Valgrind
the reported CPU features change the cache identity, so both profiles
include a cold compile of a separate, byte-identical object; the real
native timing cohorts remain pre-warmed. Whole-process reads differ
by just 0.0034% in this simulated pair. This independently rules out
additional executed loop instructions as an explanation for the observed
whole-image timing difference. It also locates the actual compute budget:
the source draws once and calls three captured detector bodies per sample.
The benchmark driver, all randomized samples, the two extracted object
variants and the raw Callgrind profiles live under
`artifacts/benchmarks/latency-continuation/unified/signal-*`.
