# Native contextual preparation

The legacy plan-shape journey below expects `executionPlans` in
`disassemble --json`. The published 0.9.7 binary and the 0.9.8 Native AOT
build both omit that key and stop at its first assertion. Use the maintained
[HIR artifact journey](../Msync.EndToEnd/hir_artifact_journey.py) for source-free
execution and deleted-source diagnostics on current releases.

The legacy fixture `test_journey.py` compiles `.mso`, binds `.mexe`, inspects its
native plans, removes source/object inputs and runs from another working
directory. O0 and O2 cover dead failed transfers, frozen
metadata/control and regex membership, opaque writes, publication dependencies,
known source wrappers, preservation of captured mutation, demanded Bool results,
iterator membership, directory-merge survivors, and physical symlink aliases. Changed filesystem
state after binding distinguishes recorded observations from runtime replay.

`python3 scripts/test.py --journey bound-fusion` checks that the detached
`.mso` binds to actual fused handlers in `.mexe`, including a capture address
with nonadjacent uses. Running the executable without its source or portable
input checks shared captured mutation, independent escaped objects, continued
scalar replacement of local scopes, and dead-transfer elimination in the same
bound job. Both interpreter-only and forced tier execution use the original
binding directory while reading current file content.

Run the machine-call journey with the packaged CLI on Linux and Windows x64:

```console
python tests/NativePreparation/test_machine_call_journey.py --binary <path-to-msync>
```

It runs detached bound artifacts with JIT off, Auto and Force. On both x64
platforms it requires native calls with no managed bridge in the scalar
fixture and native captured calls after replacing a callable through an alias.

`dotnet run --project tests/NativePreparation -c Release` also exercises an
accepted native IR program whose transfer result already has an address alias.
The observed failed Bool must survive dead-write analysis, binary round-trip and
execution; actual failure accounting and concrete diagnostics are checked. The
same journey checks cancellation and strict executable no-replanning after
artifact decode, including empty-plan encoding.

The semantic equivalence property covers 126 explicit/implicit scalar conversion
cases through contextual preparation and binary round-trip, comparing exact
values, failures and source spans with direct execution. Two callable metadata
controls distinguish public reflection signatures from physical pointer ABIs.
These guard shared semantics, not a second evaluator or runtime validation layer.

Native AOT contract acceptance:

```console
dotnet publish tests/NativePreparation -c Release -r linux-x64 --self-contained -p:PublishAot=true -o artifacts/native-preparation-contracts/linux-x64
artifacts/native-preparation-contracts/linux-x64/Msync.NativePreparation.Tests
```
