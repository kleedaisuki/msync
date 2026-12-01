# Native-type audit: identical artifacts, actual default runtime

2026-12-01 · Linux x64 Native AOT, SDK 10.0.403/runtime 10.0.14.

## Judgment

The combined installed image establishes benefits on **11 of the 13 typed
fixtures at the sizes shown below**, not every kind at every invocation size.
Bool and captured Function need sustained execution to expose their leaf-call
benefit. The nullable Number control remains flat against A/A. The Number
recurrence shows a small measured negative, approximately 3%; its generated hot
region executes exactly the same simulated instruction count. This audit keeps
that negative and does not invent an arithmetic optimization or causal diagnosis.

These are isolated typed workload results. The actual application suite owns
end-to-end application claims; complete semantic coverage is not evidence that
every native type speeds up in arbitrary programs.

## Exact provenance and workload contracts

Control: `artifacts/benchmarks/deep-optimization/candidate/msync`, SHA-256
`3abf3d05a88b9fb34d4461245f8a166b615d663f7549d58dd6f4108a9581fc8b`.
Combined: `artifacts/benchmarks/latency-continuation/candidate-unified-cohort-compact/msync`,
SHA-256 `7d635955e2bae857c66c011b203882d61cfb8b71f4d1d8472180cd6b5dae2ad1`.

`tests/Performance/Hpir/type_fixtures.py` defines eleven source-kind journeys
plus Word32 operations and scalar parsing: thirteen **cases**, not thirteen
disjoint primitive representations. Null exercises nullable Number, Object is
a Scope record, and Word32 still uses the public Number contract.

The prior complete matrix is
`artifacts/benchmarks/latency-continuation/unified/types-performance.json`.
All thirteen cases compiled successfully on both original lanes and shared exact
source and `.mso` hashes. Its lane-specific `.mexe` bytes differed because each
lane bound independently. This audit removes that distinction: each original
**baseline** source, `.mso` and bound `control.mexe` is archived, then the **same
byte-identical bound artifact** is replayed on both CLIs at every size.
Compilation and binding never enter these timings. `provenance.json` records
original paths and hashes; `inputs/` retains every payload in the audit artifact
directory below. The independent current oracles also match all thirteen
historical 32,768 outputs. Every invocation checks exit 0, exact stdout and empty
stderr; inputs and expected outputs do not change between arms.

The loop limit comes from stdin. String alternates ASCII and `λ😀`, counting
Unicode scalars and UTF-8 bytes. Path extracts filenames/extensions. Object
allocates records and mutates through an alias; Range materializes three values
per iteration. Function updates a retained captured counter. Connection uses
SSH/WSL qualification without contacting a server. Process launches one actual
`/bin/sh` exiting 7, then repeatedly creates distinct exit projections and
arithmetic lifts: this is **not** child-launch throughput. Number is a modular
recurrence with a remainder-bearing callee. Null uses a nullable Number branch.

## Current paired measurement

Fresh processes use actual default `auto`: `MSYNC_JIT` and `MSYNC_JIT_CACHE`
environment overrides are absent, config and telemetry are disabled, and default
OS/per-user caches are preserved. No forced LLVM, startup subtraction or
persistent-process warm-state claim is used. Each case has two warmups per arm,
then deterministic randomized blocks containing baseline, candidate and a second
identical baseline (A/A). CPU is child user+system through reap; wall is monotonic
launch-through-reap.

The short cohort runs all thirteen cases at 32,768 iterations with 13 three-arm
blocks on CPU 3. Sustained cohorts use 19 blocks: Number/Bool/Function at 8M and
Null/Object/Range at 1M on CPU 0; six services at 100k on CPU 3. Path already wins
all 13 short blocks and is not redundantly extended. The shared host has material
A/A variation. Changes are medians of **per-block ratios**, distinct from ratios
of displayed p50s.

| Case | 32768 paired CPU | Shown iterations | CPU p50 ms (before → after) | Paired CPU / wall | A/A paired CPU | CPU wins | Judgment |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| number | -2.07% | 8,000,000 | 204.797 → 212.878 | +3.18% / +3.94% | +0.66% | 6/19 | Small negative; unchanged hot instruction work |
| bool | -0.78% | 8,000,000 | 136.276 → 95.714 | -27.65% / -27.87% | -5.01% | 19/19 | Benefit established at shown size |
| null | +2.68% | 1,000,000 | 41.920 → 39.091 | -2.46% / -2.73% | -2.43% | 11/19 | No established gain (matches A/A) |
| string | -28.01% | 100,000 | 53.824 → 25.583 | -52.49% / -51.26% | -0.15% | 18/19 | Benefit established at shown size |
| path | -35.60% | 32,768 | 141.313 → 89.591 | -35.60% / -35.55% | +3.86% | 13/13 | Benefit established at shown size |
| range | -14.23% | 1,000,000 | 213.850 → 147.024 | -31.50% / -31.13% | +0.79% | 19/19 | Benefit established at shown size |
| object | -9.84% | 1,000,000 | 175.930 → 109.049 | -37.86% / -37.62% | +1.91% | 19/19 | Benefit established at shown size |
| function | -5.21% | 8,000,000 | 150.102 → 115.814 | -20.76% / -20.09% | -1.84% | 19/19 | Benefit established at shown size |
| type | -7.11% | 100,000 | 31.190 → 18.795 | -33.26% / -31.95% | -8.32% | 17/19 | Benefit established at shown size |
| connection | -33.59% | 100,000 | 52.337 → 20.937 | -58.70% / -58.10% | +9.72% | 19/19 | Benefit established at shown size |
| process | -15.06% | 100,000 | 122.156 → 83.232 | -32.08% / -31.47% | -1.73% | 19/19 | Benefit established at shown size |
| word32 | -63.76% | 100,000 | 197.774 → 56.403 | -71.39% / -71.07% | -0.39% | 19/19 | Benefit established at shown size |
| scalar-parse | -18.12% | 100,000 | 40.384 → 27.957 | -27.72% / -27.69% | +7.22% | 17/19 | Benefit established at shown size |


Short Bool (−0.78%), Number (−2.07%), Null (+2.68%) and Function (−5.21%) do not
establish short-invocation benefits. Short String has A/A +19.05%; its separate
100k cohort establishes the benefit instead. Word32 and Path already win all
13 short pairs. Type and scalar parsing have some noisy pairs, but their larger
effects also agree with the prior isolated mechanism controls below.

## Number negative: bounded causal investigation

A separate CPU 3 repeat uses three warmups and 25 randomized three-arm blocks at
8M. It records Number CPU +2.88% and wall +2.90%, against A/A +1.34%/+1.40%,
with 9/25 CPU wins. The initial CPU 0 cohort was +3.18%/+3.94%. The negative is
retained in `number-repeat-cpu3.json`, not averaged away.

At 1M, the exact same bound artifact under recording-disabled Callgrind gives:

| Simulated instruction reads | Before | After | Interpretation |
| --- | ---: | ---: | --- |
| Complete invocation | 147,405,253 | 147,642,456 | +0.161%; not hardware retired instructions |
| Generated hot guest region | 106,805,034 | 106,805,034 | Exactly unchanged numerical loop work |
| Cursor.Enter inclusive | 106,805,990 | 106,806,018 | 28 extra instructions outside guest region |
| InitializeModules inclusive | 35,540,921 | 35,789,053 | Most total increase is Native AOT startup |

A separate current-image 100k instruction census confirms 98,178 integer
remainder hits, zero system-remainder hits and zero frame-free leaf inlines.
The callee contains `RemF64`, whose exceptional/FP fallback can call its canonical
helper; existing register-only leaf admission excludes such a body. This is the
intended negative control, not an unselected positive. Identical hot-region work
does not explain the approximately 3% shift. Executable layout, frequency/cache
effects and fixed setup remain plausible, **unresolved** causes; these data do
not justify a structural product change. The profile uses
`MSYNC_JIT_CACHE=off`, default auto and CPU 0, separately from timed default-cache
cohorts. Raw complete traces and census are retained under `profiles/`.

Null at 1M has −2.46% CPU against −2.43% A/A: no gain is established on its
ordinary union/branch path. Substituting an easier fixture would not improve
coverage of this actual control.

## Mechanisms and historical evidence: separate the epochs

- Bool and captured Function use short pure, frame-free native calls. The
  [native leaf study](native-leaf-calls-20261201.md) contains exact off/on and A/A
  controls, admission/execution census and the rejected helper-capable variant.
  Its Number body is intentionally not admitted.
- String, Word32 and scalar parsing use the
  [ready native-value ABI](mature-jit-and-native-values-20261201.md#ready-native-type-service-abi):
  existing UTF-16 spans, exact integer validation and canonical parser fallback.
- Path uses [span projection](path-text-pipeline-20261201.md). Object and Range
  exercise actual allocation and
  [GC work](heap-allocation-gc-20261130.md), including
  [pointer-free trace bypass](heap-leaf-tracing-20261201.md).
- Type uses immutable descriptor containment, Connection selects ready remote
  qualification, and Process preserves independent completion allocation and
  demand ownership. [Native effect values](native-effect-values-20261201.md)
  records isolated counterfactuals and positive inline census.

The R3 matrix `mature-jit/r3-default-native-types.json.gz` compared old `3abf`
with `47d1` at 8,192 operations; its nine-pair results are not this combined
image. The `6ba` Type/Connection/Process continuation compared **f008**, not
3abf, with its own fixed bound bytes. The pure leaf Native AOT experiment `5226`
used an off/on counterfactual; production `7c9` overlaid only leaf paths on `5288`.
Those establish mechanisms. Their percentages cannot be added to this audit or
presented as current `7d` application gains.

All thirteen current frozen fixtures execute on the original runtime: none of
their ratios uses an old compiler failure. Separate named prompt/input Scope
features previously rejected with E0400 are functionality restoration, with no
finite speedup against failure. Their actual installed PTY/error/recovery proof
belongs to [session input carriers](../design/session-input-carriers.md), not
typed throughput. Session-only scalar-tail reservation is likewise absent from
these standalone bound Object allocations.

## Reproduction and receipts

All raw rows, driver, hashes, fixed payloads, complete instruction census and
compressed Callgrind traces are in
`artifacts/benchmarks/latency-continuation/typed-performance-audit/`.

```sh
taskset -c 3 python3 artifacts/benchmarks/latency-continuation/typed-performance-audit/pairs.py \
  --baseline artifacts/benchmarks/deep-optimization/candidate/msync \
  --candidate artifacts/benchmarks/latency-continuation/candidate-unified-cohort-compact/msync \
  --output .temp/typed-audit-repeat.json --size 32768 --samples 13 --warmups 2 --aa
```

Sustained cohorts select cases with repeated `--case` and the sizes recorded in
their JSON. No build, product source change, hidden experiment switch or new
artifact generation is required.

### Native startup follow-up (separate image)

The exact packed-startup product `d6a308e7ba9b…` was subsequently paired
against the same original `3abf3d05a88b…` and frozen bound bytes. At 8M
Number operations, 25 randomized A/A + A/B blocks give −0.47% paired CPU
against −1.91% A/A; neither a remaining 3% slowdown nor a numeric-loop
speedup is established in this cohort. At 1M Null operations the first
25-block screen is +12.55% CPU despite only +1.83% difference between
the arm p50s. Independent 48-block runs report −7.63% (A/A −0.15%)
against the original and −9.24% (A/A +2.66%) against the preceding
compact image. The latter isolates host startup packaging, not a change
to the Null representation or its hot loop. Do not pool incompatible
cohorts or relabel that gain as specialization coverage. All runs check the
same exact output, and raw evidence is under
`artifacts/benchmarks/latency-continuation/unified-cohort-predecoded-startup/`
(`number-long.json`, `null-long*.json`).

### Current whole-image sustained replay

The Linux x64 Native AOT image `95e1033a4639…` was subsequently compared to
the same original `3abf3d05a88b…` with the same archived bound bytes on both
arms. All 13 fixtures match the independent stdout oracle. Each row uses
19 randomized A/A+B blocks, CPU 0, two warm-ups per arm, and the CLI's actual
default JIT policy with recording disabled. Positive A/A indicates variability;
the case-specific workload sizes below are not a short-startup experiment.

| Frozen typed fixture | Iterations | Paired CPU | A/A CPU |
|---|---:|---:|---:|
| Number | 8,000,000 | −11.64% | +1.28% |
| Bool | 8,000,000 | −27.89% | −0.29% |
| Nullable Number | 1,000,000 | −11.55% | +1.88% |
| String | 100,000 | −51.92% | −8.59% |
| Path | 32,768 | −35.74% | +0.25% |
| Range | 1,000,000 | −51.89% | +2.68% |
| Object with alias writes | 1,000,000 | −69.68% | +0.39% |
| Captured Function | 8,000,000 | −25.85% | −2.29% |
| Type | 100,000 | −46.95% | −10.87% |
| Connection | 100,000 | −64.53% | −3.20% |
| Process projection | 100,000 | −36.96% | −3.09% |
| Word32 | 100,000 | −78.23% | −0.23% |
| Scalar parsing | 100,000 | −33.80% | +8.01% |

This closes the earlier flat/negative *measured* Number and nullable cases at
these sizes, not a proof of speedup for every operation or language program.
The [numeric leaf control](native-number-leaf-20261201.md) isolates the actual
Number improvement. An earlier separate startup counterfactual explains part of
the nullable result; this whole-image replay cannot assign that row's speedup
to a different Null ABI or to native hot-loop work alone.
Raw rows and exact identities:
`artifacts/benchmarks/latency-continuation/cfg-startup-editor-input-types/sustained-types/`.
