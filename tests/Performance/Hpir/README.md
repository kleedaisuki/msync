# Current HPIR/JIT type matrix

`types_matrix.py` uses the ordinary Native AOT CLI, not a retired execution
probe. Eleven runtime-fed type fixtures cover Number, Bool, Null, String,
Path, Range, Object, Function, Type, Connection and a real POSIX Process.
Independent Python arithmetic/Unicode oracles check every execution. Connection
coverage constructs/qualifies endpoints without contacting them; Process really
starts one `/bin/sh` child. Internal Storage and physical width/alias/root
contracts belong to current HpirRuntime/HpirPipeline controls.
Two additional mechanism controls exercise all thirteen Word32 operations and
ready Number/Bool parsing with scalar math.

Light full-contract acceptance:

```sh
taskset -c 11 python3 tests/Performance/Hpir/types_matrix.py \
  --binary NATIVE_CLI --size 16 --samples 1 --warmups 0 --route all \
  --stages --work .temp/jit-types-acceptance
```

The default modes are `off`, `auto`, `force`. Add repeated `--mode` selections
for a particular backend, including `--mode llvm` after that product feature is
available. LLVM acceptance requires a positive `jit.backend=llvm` or
`dispatch.engine` containing `machine.llvm` in a completed profile; an older
binary silently ignoring the environment variable cannot pass. Optional
`--baseline OLD` and repeated `--baseline-mode` keep old supported policies
separate from new ones.
Managed DLL acceptance can use `--dotnet HOST`; those results are explicitly
not Native AOT performance evidence.

A runtime latency cohort uses `--route bound`, standard loop size 32,768, five
samples and one warmup by default. Compile/bind/setup are outside these runtime
samples. Source and object routes explicitly include their normal pipeline
costs instead. The driver balances execution order, records every wall and
child-CPU sample (where supported), freezes native payload dependencies and
records image/source/artifact identities. It neither subtracts startup nor
claims persistent JIT-code reuse from fresh processes. Coordinate formal
measurements with other active builds/profilers.

Each policy also gets a separate checked instructions recording (LLVM uses
diagnostics to expose its runtime backend identity, with instruction counters
still enabled). Exact logical
instruction, taken-edge, call and import counts must equal the `off` profile for
the same artifact. Machine work, native entries, helper crossings and compilation
phases remain separately inspectable. Maxima across functions use maximum, not
sum; additive work counters use sum. Raw SQLite profiles retain the complete
site/source data; the result receipt stores flow fingerprints and record counts
rather than duplicating every profile row. Profiles never enter timed samples.
Finally each bound image runs from an unrelated directory with its original
source/object absent. `--stages` additionally checks the named compiler
checkpoint pipeline with the same independent result oracle.

Full contract and measurement rationale:
[`docs/benchmarks/guest-jit-acceptance.md`](../../../docs/benchmarks/guest-jit-acceptance.md).
`measure_blocks.py` retains the narrower historical signal/HPIR comparison.

## Real-process ORC object-cache journey

```sh
taskset -c 11 python3 tests/Performance/Hpir/cache_journey.py \
  --binary NATIVE_CLI --size 64 --workers 4 \
  --work .temp/orc-cache-acceptance
```

This is functional/cache acceptance, not a paired latency benchmark. The default
signal and Word32 workloads have independent Python oracles. Each program is
compiled/bound once, then its source/object inputs are removed. Distinct CLI
processes must record an actual miss/compile followed by hit/object loading,
with positive LLVM execution and identical logical flow. A semantic program
change gets its own identity. Observed and recording-off code remain isolated;
profile hits do not prove an unobserved timing hit.

The journey also verifies corruption of actual cached object bytes (before
parsing), canonical recompilation/atomic refresh and a subsequent hit; explicit
off and unavailable stores; concurrent cold writers and warm readers; private
store/key permissions on Unix; and default-on policy under a project-owned XDG
cache home. It does not read or publish the local authentication key. Legitimate
bounded-slot collisions remain ordinary misses, not test failures. Optional
`--case bplus-inventory --case set-dedup` covers cached object code invoking the
current-process allocator callback and requires positive ready-allocation census.
These container code-generation controls cost more than the small default cases.
Managed acceptance is supported through the same `--dotnet`/apphost options.

`parallel_jit_journey.py` checks two or more actually overlapping ORC
machine-code partitions, link-only reuse of the unchanged cached objects,
and optional exact source failure/retry on one frozen bound corpus artifact.
Use `--launcher /usr/bin/qemu-aarch64` with a target sysroot for functional
cross-architecture acceptance; the receipt identifies the target ELF, not
the launcher. Emulated results are not native timing or package acceptance.

The type matrix records the effective requested `MSYNC_JIT_CACHE` policy and
actual profile cache outcomes without overriding user selection. Use an explicit
owned cache directory or `MSYNC_JIT_CACHE=off` when designing a controlled
cold/warm experiment; its fresh-process timings preserve configured/default
per-user caching and make no in-process warm-state claim.

`source_cache_pairs.py` measures file-source checks and full corpus runs as
four-arm randomized blocks: clean control, cache-off candidate, fresh empty
cache, and warm cache. Every arm launches a new real CLI. Example:

```sh
taskset -c 12 python3 tests/Performance/Hpir/source_cache_pairs.py \
  --control OLD_NATIVE --candidate NEW_NATIVE --pairs 9 \
  --work .temp/source-cache-pairs
```

`snapshot_roots.py` compares exact and borrowed element ownership in the
same source-generated sparse snapshot on one Native AOT executable. It checks
the complete disassembly delta, independent stdout oracle, collection counters,
and balanced fresh-process A/A/B timings. See the [experiment and controls](../../../docs/benchmarks/snapshot-root-provenance-20261207.md).
