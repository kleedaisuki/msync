# HEAD compiler profiling and representation changes

2026-11-30, Linux x64, clean `5494aa8b` baseline, SDK 10.0.403 and NativeAOT
runtime 10.0.14. These are compiler-mechanism observations, not the integrated
six-group suite speedup. The complete unchanged core corpus is the workload;
no source rewrites are used for performance comparison.

## Attribution and decisions

Detailed compiler spans identified the optimizer as the main source-compilation
owner. Recording-off Callgrind then discriminated real work from the substantial
cost of detailed observation. Linux perf events are unavailable on this host.
Callgrind ran pinned to CPU 6 and completed the real CLI `compile` command.
Use instruction counts as mechanism evidence, not as measured milliseconds.

1. **SCCP struct fields:** the solver repeatedly hashes `(SSA value, field)`
   keys although the represented aggregate carriers are dense and small. Store
   one lazily populated lattice-element array per SSA value instead. Lattice
   objects, transitions, worklist scheduling and emitted code are unchanged.
   Unicode whole-process compilation retired 155,269,430 → 153,130,763
   instrumented instructions (−1.38%) on the exact-HEAD native control and the
   isolated native SCCP candidate. Compiler diagnostic allocation falls from
   3,347,912 → 3,224,824 bytes within SCCP. The actual density is 1,064 created
   fields / 1,150 reserved slots; sensor is 651/711 and set is 891/948. This is
   a modest representation improvement, not the principal suite-level claim.
2. **Callable-return discovery:** `BoundCallableWrites` repeatedly walked the
   same immutable source bodies during callable/write-domain queries, allocating
   recursive enumerators and child arrays. Cache each template's syntactic
   return-node list for one analyzer generation, and traverse source child spans
   directly on the first scan. Keep context-dependent scope/function points-to
   facts and their fixed point unchanged. In a matched managed compiler recording
   of set-dedup, `compiler.analyze` allocated 23,808,456 → 21,474,968 bytes
   (−9.8%). Nineteen templates required 519 initial node visits; 689 subsequent
   requests reused their return lists. This allocation observation is not a
   native latency comparison.

Matched-detail recordings on the integrated NativeAOT candidate reproduce the
mechanism: set `compiler.analyze` allocation is 23,727,096 → 21,375,616 bytes
(−9.91%), with the same 19 scans / 519 nodes / 689 hits. Unicode needs only two
return-list scans and two hits, so its semantic allocation changes only
2,595,504 → 2,585,408 bytes. Integrated SCCP allocation is 7,766,368 → 7,663,208
bytes for set and 3,347,912 → 3,253,192 bytes for Unicode. Both integrated output
artifacts remain byte-identical to clean HEAD. See `integrated-phases.json`;
its inclusive recorded durations are not off-telemetry latency comparisons.

The source-return cache's ownership is deliberately narrower than specialization
or session caches: it cannot retain caller cells or facts, and a fresh analyzer
starts a fresh cache. Literal branch selection and nested-closure exclusion match
the previous traversal. `compiler.semantic.callable_returns` retains template
and source attribution; the enclosing `compiler.semantic.body` reports the
accumulated hit count once. SCCP reports struct values, reserved slots and actual
field-state creations, making sparse/dense behavior inspectable.

## Controls and end-to-end acceptance

The native SCCP control/candidate SHA-256 values are respectively
`9a6503ae651c7f75eb9a56d78c5845242a1941fa5ff1348625b34875860da88f`
and `afdc4e52ca565b671c12dfdcd41e4811d7ad67298828ebf5b3cad84d4529ab43`.
Nine fresh-process alternating pairs with telemetry off produced highly variable
CPU/wall samples under unrelated host contention. Their medians are retained but
are not used to claim a compiler latency win.

All six original core sources compiled with both changes to byte-identical `.mso`
files relative to clean HEAD. Each portable file and its bound image ran on the
native baseline from an unrelated directory with the source temporarily absent,
matching the corpus's independent exact stdout and empty stderr. Separate native
artifact journeys cover explicit returns, literal-selected return paths and
nested returned closures. A real incompatible-record callable assignment retains
`E0213`, the assignment excerpt, the earlier signature-establishing call, the
specific missing field, a failed telemetry outcome, and no published artifact.

Receipts, profiles, typed reproduction runners and binary identities are under
`artifacts/benchmarks/head-optimization/compiler-evidence/`; its `summary.json`
separates native instruction counts, managed allocations and discarded timing
attribution. Source fixtures and all detailed compiler recordings are under
`.temp/compiler-perf-profiles/`. The isolated return-cache producer was managed
to avoid another concurrent NativeAOT build; it emitted exactly the same bytes
that the native VM executed. Integrated native compile recordings then confirmed
the cache census and artifact identity. Integrated native timing belongs to the
final suite.

## Prior work and implementation fit

[LLVM's SCCP solver](https://llvm.org/docs/doxygen/SCCPSolver_8cpp_source.html)
tracks the same per-aggregate-field lattice; its C++ DenseMap representation is
not a requirement to reproduce managed tuple hashing and bucket allocation.
The conditional constant-propagation equations remain those of
[Wegman and Zadeck](https://doi.org/10.1145/103135.103136).
The useful distinction here is representation versus analysis: improve the
managed storage and memoize immutable syntax without weakening either analysis.
