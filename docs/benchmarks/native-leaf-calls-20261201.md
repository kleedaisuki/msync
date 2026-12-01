# Direct scalar leaf calls without guest-frame publication

The residual Number/Bool/Function controls already execute most calls as native
frame transitions. Removing another interpreter dispatch would not address the
remaining work. This change instead executes a short, straight-line, nonyielding
callee in its ordinary would-be guest payload area without publishing a header,
advancing the stack cursor, consulting a return table, or entering a managed
helper. It preserves the same cancellation/capacity boundary and parameter copies.

## State and admission

`HpirMachineImage.X64.Leaf.cs` caches a structural decision per target during
emission. Eligible bodies end in Return, have at most 24 physical instructions,
carry no safepoints, and contain no other Call, branch, frame-address creation or
remainder helper. The size bound controls code expansion; none of these decisions
is repeated while executing a call. Rejected calls retain the existing direct
native/late-target behavior, not a new execution fallback.

The caller's frame base and pre-call result address are kept in R10 and R8;
admitted scalar temporaries do not use those registers. Parameters occupy exactly
the payload addresses the ordinary call would use. The callee cannot take an
address of that temporary frame, allocate, collect, suspend, or enter a host
helper. Captured pointers still address their original objects and mutations
remain visible. Return widths preserve the destination's untouched bytes.

Capturing the result address is essential: a callee can change the pointer-bearing
cell used by an indirect result operand. Re-reading that cell on return writes to
the wrong destination. The rejected prototype fails the physical byte oracle;
the retained emitter captures the original address before argument copying.
Capacity overflow returns the original caller PC before copying or accounting for
a call, allowing the ordinary segmented-stack owner to grow and execute it once.

The existing per-instruction counter storage supplies actual inline calls in the
otherwise unused guest Call auxiliary slot. Recording also publishes the
callee's exact logical work when that callee has no standalone machine entry.
The extra function bitmap exists only with recording enabled. Owning function
and emission spans record targets examined, cached decisions, instructions
examined, positive sites and concrete size/effect/frame-address/helper rejections.
There is no new guest ABI, artifact version, public option or per-call proof.

## Exact Native AOT counterfactual

Linux x64, SDK 10.0.403/runtime 10.0.14, one independently linked Native AOT CLI
`5226c0f14d7fbcc0142db5721918ee06f23cc9a8cc5e6725aa9186fec5efd5a5`.
The original frozen `817585…` CLI/Core inputs are held fixed and only Runtime is
replaced. An experiment-only emission selector compares off/on in that same
executable; the product source removes that selector. Source compilation and
binding are outside timing. Each fresh process replays exactly the same detached
HPIR artifact with a runtime-fed iteration count and exact independent output.
Timing is recording off, pinned CPU9. These are type controls, not app-wide gains.

Twenty-five randomly ordered three-arm blocks include two identical disabled
arms and one enabled arm at eight million operations:

| Control | CPU p50 before/after ms | Median paired CPU / wall | A/A paired CPU / wall |
| --- | ---: | ---: | ---: |
| Bool flip | 129.456 / 96.699 | −26.32% / −25.61% | −1.05% / −1.27% |
| Captured Function update | 152.377 / 117.489 | −24.85% / −24.59% | −2.77% / −1.48% |
| Number remainder, intentionally not admitted | 225.573 / 229.091 | −0.71% / −0.87% | −3.12% / −3.14% |

P50 ratios and medians of paired ratios are distinct statistics. These thresholds
are magnitude observations, not confidence intervals. Separate 19-pair
one-million-operation controls give −11.79% Bool CPU and −6.75% Function CPU;
32,768-operation end-to-end effects are small or mixed because startup dominates.
No universal short-call improvement is claimed.

The first one-million Number no-hit window was +21.38% CPU/+21.97% wall. A
separate 48-block three-arm repeat gives +1.20%/+1.32%, with A/A −3.22%/−4.43%.
Recording-off Callgrind at one million operations reads 147,521,814 →147,541,604
instructions (+0.0134%). The initial timing increase is not reproduced and is
not explained by additional loop work; its samples remain separate. On the final
Bool/Function 32,768-operation controls, total simulated instruction reads drop
42,285,544 →41,454,031 and 42,685,295 →41,872,172 respectively.

## Checks, alternatives and receipts

Actual native CLI execution passes detached byte-oracle artifacts for four return
widths, caller aliases, the adversarial indirect result destination, a 128 KiB
frame forcing canonical segment growth, a local frame address and a remainder
helper. Native telemetry positively distinguishes an emitted inline site from a
successful inline execution and from a capacity fallback. The ordinary source
fixtures retain exact instruction, edge, call and import census in both modes.
Focused Runtime checks also preserve IEEE bits, host failure ownership and
cancellation while no-helper admission excludes the host-helper-bearing bodies.
This is Linux execution evidence, not native Windows acceptance.

An earlier local/cached-target-only rule did not run at all in automatic CLI mode:
the caller was compiled before its target had an entry. Its apparent performance
changes were actually A/A variation; those receipts are explicitly named
`not-selected-*` and do not support the result. A helper-capable leaf variant
required host scratch/shadow-space ownership, showed no convincing whole-signal
gain at 1,048,576 samples (−0.68% CPU versus +1.60% A/A), and was rejected in
favor of the simpler register-only admission.

Primary engineering references are LLVM's [inline-cost model](https://github.com/llvm/llvm-project/blob/main/llvm/lib/Analysis/InlineCost.cpp)
and V8's [call-frame simplification](https://v8.dev/blog/adaptor-frame).
[IBM's empirical JIT inlining study](https://www.usenix.org/legacy/publications/library/proceedings/javavm02/suganuma/suganuma.pdf)
separates tiny-body call removal from profile-directed expansion costs; the
[WebAssembly inlining study](https://weihang-wang.github.io/papers/FSE2023.pdf)
shows why fewer calls alone do not prove a tiered engine got faster. In msync,
positive emission/execution evidence and the initially unselected counterfactual
make that distinction concrete.

`artifacts/benchmarks/native-leaf-calls/` contains the exact CLI, source capsule,
ILC/reference/link receipt, port manifest, independent paired cohorts, A/A
controls, raw native profiles, detached oracle artifacts, rejected alias output,
Callgrind recordings, and reproduction scripts in their original `.temp/leaf-call`
execution layout. This isolated receipt does not stand in for the root's newer
combined CLI/source/application matrix.

## Integrated product replay without an experiment switch

The frozen production CLI `7c9c0ab79934…` overlays only the four leaf
product files on `5288ccc9821f…`. It passes all eight detached width,
adversarial indirect-result alias, frame-address, helper and capacity
oracles. The alias case itself records a real native leaf execution, not
just a matching fallback result.

In 18 randomized recording-off blocks with the same bound artifact and
the previous binary repeated as an A/A control, 8M Bool operations improve
**29.21% CPU / 29.02% wall**, and captured Function operations improve
**24.19% CPU / 23.24% wall** (both 18/18 faster). Bool/Function A/A CPU
changes are −0.44% and −2.15%. Positive separate runtime census reports
7,998,787 and 7,998,512 inline leaf calls respectively. These are isolated
type workloads, not app-wide speedups.

Source and raw CLI receipts:
`artifacts/benchmarks/latency-continuation/unified-cohort-llvm-leaf/`.
