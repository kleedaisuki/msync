# Root817: eliminate scalar SROA reconstruction before promotion

## Workload and boundary

The reference Native image is `817585917d8ce525c04ba306c8237efc56df7e675897853ba725a3b636acfe57`,
`artifacts/benchmarks/latency-continuation/candidate-unified/msync`.
The current Set/B+ sources are frozen in
`.temp/latency-continuation/current-compiler-attribution/`; their SHA256 values
are `e09998fd750d7eebd46fdac5b1f53e1dfd38489f89abdb827fb15777c9bdb6fb`
and `61a15e3fdac265a68b3e1448d41b125e3e619de18f748199213f7591ffbe42a4`.
The reference image produced fresh lowered checkpoints under
`.temp/compiler-sroa-admission/latest817/{set-dedup,bplus-inventory}/lower.mllvm`.
They are also retained in the companion
[CFG evidence](compiler-root817-cfg-admission.md) artifact's `checkpoints/` directory.
Earlier `compiler3` inputs are a separate preliminary cohort, not this source oracle.

## Repeated work and invariant owner

An ordinary same-type scalar slot already has exactly the shape required by
mem2reg: its only accesses are direct loads and stores. SROA nevertheless walked
these uses through aggregate rewriting, allocated and sorted slices, proved a
single partition's type, rewrote every access, and then immediately asked
mem2reg to delete all of those accesses. The new owner admission removes that
representation round trip, rather than caching a proof across mutations.

`LlvmSroa.AnalyzeAlloca` retains its existing dead/unsupported size checks.
`TryDirectPromotion` then admits only one-element, fixed nonzero allocations
of a single-value type without inalloca/swifterror roles. Every actual use must
be a simple, non-elementwise direct load/store of exactly `AllocatedType`.
Invariant-load metadata and storing the slot's own address are rejected. In
particular, equal byte width is insufficient: a double allocation accessed as
an i64 still needs the old SROA type reconstruction.

The existing worklist pop order, promotion insertion order and single promotion
batch remain the owner of mutation. No second mem2reg pass is introduced.
Stored addresses publish the same post-promotion alloca dependencies as the
old `RewriteStore`, only after the entire admission succeeds. Dependencies are
published in reverse use-list order to match SliceBuilder's LIFO traversal and
stable equal-range slice order. This matters when an escaped target was
visited before the pointer holder is promoted.

This preserves the standard allocation-to-pruned-SSA division of responsibility:
[LLVM's mem2reg documentation](https://llvm.googlesource.com/llvm-project/llvm/+/refs/heads/main/docs/Passes.md)
describes promotion of load/store-only allocas; the existing SROA route remains
responsible for aggregate decomposition and type reconstruction. The new gate
is deliberately narrower than `IsAllocaPromotable`, which permits a common
access type different from the allocated type.

## Actual eliminated work

Final pass-owner metrics, not nested cumulative dictionaries, give:

| Work | Set before → after | B+ before → after |
| --- | ---: | ---: |
| Strictly admitted slots | 0 → 146 | 0 → 360 |
| Admitted direct accesses | 523 | 1,254 |
| Slices constructed | 608 → 85 | 1,724 → 470 |
| Partitions processed | 176 → 30 | 518 → 158 |
| Recording-off SROA allocation | 1,965,304 → 940,120 B (−52.16%) | 6,429,568 → 3,984,728 B (−38.02%) |
| Recording-off complete optimizer median allocation | ~10.019 → 8.970 MB | ~50.664 → 47.883 MB |

Admission proof counters include inspected uses of rejected candidates too:
529/1,278 visits are not claims of 529/1,278 admitted accesses. Counters separate
queries, unsupported type/role, required slice analysis, loads/stores, accepted
slots and address dependencies. They live in the existing alloca/function
source-context spans and create no observation state when recording is off.

## Distinguishing controls and output

The maintained `SroaDriverChecks` reports six passing checks. New controls cover:

- exact i64 slot/access: accepted by the direct path;
- double slot with same-width i64 access: rejected by the direct path, while the
  old reconstruction still returns the correct constant;
- self-address store: rejected and the escaped slot remains allocated;
- pointer holder / target processing order: target must be revisited after
  holder promotion. A development counterfactual disabling dependency publication
  leaves the target allocated and fails to fold the result; publication removes
  the target and returns 42.

The development same-driver experiment preserves initial/pop worklist order and
promotion batches and changes only scalar admission. Raw post-SROA checkpoints
naturally differ in temporary instruction names, name uniqueness counters and
linked use-list history. Analysis-only normalization of these three dimensions
makes the complete checkpoint bytes identical, including source/logical/storage
metadata. Production does not normalize or generate dummy names.

More importantly, the unnormalized checkpoints run through the unchanged full
optimizer/HPIR selector and produce byte-identical MSOs. The **formal combined
production DLL** independently reproduces full optimizer/HPIR byte equality:
Set `afb69daed0b6eeb23856384c6741bfe25191b306131c6780d329f43bc7266aae`,
B+ `5f96790962f7647fd41116ee37b63fd9feab23486fbffaae0bc2f73290aeefd7`.
These hashes belong to the fresh lower route's source identity, not to the
original relative-path source compile. Feeding the real benchmark stdin from
`.temp/hpir-root-cause/full/{set-dedup,bplus-inventory}/stdin.utf8` into the exact
817 image gives the independent attribution oracles `a15af5f5…` / `95a6e2e8…`,
exit zero and empty stderr on both paths. Early EOF controls are explicitly not
the benchmark input oracle; details remain in
[the SROA review](../reviews/llvm-performance/sroa-cost.md).

The companion CFG admission independently preserves the known-edge result while
hoisting an existing necessary rejection out of a predecessor loop. Its six
owner checks and actual query counts are documented
[separately](compiler-root817-cfg-admission.md).

## Measurement interpretation

An isolated Optimization project compiled against frozen Core in 24.63 s with
zero warnings/errors. The probe freezes common Compiler/HIR/Core/runtime DLLs,
changes only Optimization, pins CPU 6 and disables managed tiering. Checkpoint
decode occurs outside the measured interval. Raw samples, hashes, probe source,
frozen managed bundles and focused checks are retained in
`artifacts/benchmarks/compiler-root817-scalar-promotion/`.

The initial repeated-decode SROA cohort has substantial collection-position
sensitivity: B+ baseline/candidate process-CPU medians were 41.879/68.461 ms,
although candidate allocation was 38% lower. All samples are retained. A second
**causal pass-only control** performs full collection after decoding, outside
the interval, to establish a comparable starting heap. Its fifteen samples give
Set process-CPU medians 7.156/3.654 ms (−48.94%), B+ 18.350/11.349 ms (−38.15%).
This control isolates the eliminated work from garbage left by previous decodes;
it is not a claim about a product invocation or its natural collection schedule.

The integrated Native comparison is a separate, authoritative full-source
journey: `4a36c44ba8d0b09acdf69235a66150f85a449c5fe4d97cc71e37b98f18403237`
versus `63d6b5c3a60aa417e39cccb4faf9721d6fc78a78e4cca989b9ce587893408480`.
The latter overlays only the three SROA/CFG product files on the former. Exact
source MSO/output equality is checked by the root comparison; its randomized
recording-off timing and Callgrind receipts live under
`artifacts/benchmarks/latency-continuation/unified-cohort-x64-compiler/`.
Do not substitute detailed observer durations or the managed pass-only control
for those end-to-end results.

The exact Native detailed traces confirm the mechanism independently: slices,
partitions and accepted slots match the table; mem2reg does not acquire shifted
rewrite work. Set/B+ observed SROA allocation falls 12.25→4.67 /35.87→18.76 MB,
while full optimizer observation allocation falls 65.67→58.01 /341.68→324.29 MB.
These much larger observer allocations include detailed event construction and
are intentionally kept separate from recording-disabled allocation above.

### Frozen Native AOT CLI results

The two published CLI executables use the same SDK and sources except for
the three hashed Optimization files. Both compile each O2 input at the same
source identity, produce byte-identical `.mso` bytes, and replay the real
fixture stdin with exact independent stdout. Native source-to-output results
include startup, compilation and execution:

| Workload | Paired CPU | Paired wall | Control A/A CPU / wall |
|---|---:|---:|---:|
| Set, 18 blocks, CPU 4 | −4.02% | −3.95% | +0.45% / +0.45% |
| B+, 18 blocks, CPU 4 | +2.19% | +2.35% | +0.55% / +1.47% |
| B+, independent 36 blocks, CPU 5 | +0.48% | −1.76% | −0.99% / +0.22% |

These are separate cohorts, not pooled. The initial B+ increase does not
reproduce as a material source-to-output effect; neither cohort establishes
a B+ end-to-end speedup. In a separate recording-off Callgrind replay of
the actual `compile` command, exact-object Set goes from 486,614,019 to
476,784,234 simulated instruction reads (−2.02%); B+ from 1,904,694,728 to
1,900,379,489 (−0.23%). The pass-only allocation and operation reductions are
real but small compared with the latter journey's overall work.
See `bplus-independent-pairs.json`, `mso-identities.txt` and the four
raw compressed Callgrind profiles in the integrated receipt directory above.

## Integrated recording-disabled result

The root's exact source compilation receipts now provide the production boundary:

| Recording-disabled measure | Set | B+ |
| --- | ---: | ---: |
| Full-source Callgrind instructions, base → candidate | 486,614,019 → 476,784,234 (−2.02%) | 1,904,694,728 → 1,900,379,489 (−0.23%) |
| SROA inclusive instructions | 15,072,719 → 6,360,841 | 42,029,745 → 20,655,124 |
| Conditional threading owner inclusive instructions | 227,382 → 104,278 | 15,223,852 → 547,339 |
| Initial randomized 18-block source CPU paired median | −4.02% | +2.19% |
| Independent randomized 36-block source CPU / wall paired median | — | +0.48% / −1.76% |

Both source MSOs and real stdin/stdout oracles are identical. These images differ
only in the three owned Optimization files; the integrated root comparison owns
the producer-path end-to-end checks.

Inclusive pass symbols include garbage collection and must not be added as
independent exclusive savings. B+ `WKS::gc_heap::gc1` inclusive instructions rise
from 486,725,697 to 504,936,372, approximately 18.2M instructions, absorbing much
of the direct reduction. In particular, the old conditional-owner 15M cost
contains a collection landing there; eliminating a few thousand tiny queries
is not intrinsically a 15M-instruction proof optimization. The unprofiled
independent B+ cohort is near neutral, not a demonstrated significant win.
The useful delivered result is lower repeated compiler work and allocation,
with a measurable Set full-source improvement and preserved B+ behavior.
No tuning flag or collection policy is changed to manufacture an invocation win.

To regenerate symbol attribution without running the workload again:

```sh
gzip -dc artifacts/benchmarks/latency-continuation/unified-cohort-x64-compiler/bplus-inventory-opt.callgrind.gz > .temp/bplus-opt.cg
callgrind_annotate --inclusive=yes --threshold=100 --auto=no .temp/bplus-opt.cg
```

Threshold 95's default report hides the smaller pass-owner symbols. The
full-threshold annotations used here are also retained in the scalar-promotion
artifact's `native/` directory. The remaining limitation is the natural Native
GC/live-set schedule, not missing SROA eligibility: 360 B+ scalar slots already
avoid reconstruction. Further B+ latency work should use full-source GC and
semantic live-set evidence rather than extrapolating the pass-only speedup.
