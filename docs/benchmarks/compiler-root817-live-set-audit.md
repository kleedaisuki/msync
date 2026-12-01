# Root817 compiler live-set ownership audit

## Scope and current result

This read-only audit examines Core LLVM context/use/value-handle roots and
optimizer analysis ownership for the whole-source B+ GC follow-up. It makes no
production changes and runs no new profiler. The parent independently ran the
actual candidate optimizer over fresh root817 lower checkpoints and supplied a
module/context-root census that follows operands **and reverse Users**, including
all context IDictionary keys and values:

| Workload | Reachable values before O2 | Reachable values after O2 | Detached instructions (`Parent == null`), both boundaries |
| --- | ---: | ---: | ---: |
| Set | 4,091 | 2,686 | 0 |
| B+ | 17,876 | 11,940 | 0 |

Thus an abandoned temporary instruction still rooted through a live operand's
use list or the context name map is not demonstrated at these real boundaries.
This does not rule out short-lived allocations within a pass or native stack
locals remaining GC-live longer than their logical last use. It prevents
misattributing the observed whole-source GC cost to an unproven orphan-IR leak.

## Ownership paths checked

| Container/path | Actual direction and lifetime | Consequence |
| --- | --- | --- |
| `LlvmContext.ValueNames` | Strong value keys and name entries; ordinary instruction deletion destroys the name | A named detached temporary could remain rooted if its producer never deletes it; the actual census finds none |
| Live operand → `FirstUse` → `LlvmUse.User` | Strong intrusive use-list ownership, including unnamed users | Context-name-only inspection would miss unnamed temporary IR; the parent census explicitly includes this path |
| Value → `LlvmValueHandleNode` → handle | Registry node contains `WeakReference<LlvmValueHandle>` | Live IR does not strongly root a callback handle and its analysis cache through the registry |
| Handle → target value | `WeakReference<LlvmValue>` | Keeping a weak handle does not itself retain its IR target |
| `LlvmHirLoweringResult` metadata | Function/argument/global/type/layout references; source identities are integer IDs/strings | No instruction cache or callback retaining the entire lowering owner was found in the returned metadata |
| Pass state (SCCP, AA, MemorySSA, condition caches) | Strong analysis-to-IR dictionaries within the owning invocation | A still-live owner can retain scratch/dead entries; no IR-to-analysis strong path was found that makes these owners globally persistent |

Normal `LlvmInstruction.EraseFromParent` removes the list node and then calls
`DeleteValue`, which drops every operand reference, sends deletion notifications
and removes the context name. Basic-block deletion similarly detaches all
instruction operands and deletes contained instructions. The inspected normal
path therefore severs both common IR roots. Production searches found no caller
of function removal outside the Core API itself, so retained bodies of removed
module functions are not an evidenced producer here.

## One concrete owner-lifetime discriminator

`LlvmMemorySsa.Dispose` drops MemoryAccess operand references but does not clear
`valueToAccess`, `perBlockAccesses`, `perBlockDefs`, `numbering` or
`numberingValid`. `LlvmMemoryUseOrDef.MemoryInstruction` is also a strong
reference. Consequently, if a disposed MemorySSA **owner remains a GC root**,
calling Dispose alone cannot release those instruction keys/access records.
This is a conditional ownership fact, not evidence that the actual pipeline
keeps the owner across passes. The parent is investigating native helper/local
lifetimes separately.

Proper updater removal does remove the corresponding dictionary entry and
numbering key, unlinks access lists, marks deletion and drops references; there
is no identified permanently growing stale-entry map on that normal path.
A useful counterfactual distinguishes (a) keeping an owner alive after Dispose
from (b) ending its helper lifetime: disposal and root lifetime are different
mechanisms. Blanket clearing or weak conversion of analysis caches is not
justified without an actual surviving owner/path.

## Conclusion

Do not add an orphan sweep, alter constant identity/uniquing, weaken callback
semantics or clear unrelated caches based on this audit. The real boundary
census is negative for detached instruction retention, and the Core handle
registry is already weak in both directions. The remaining discriminating
question is whether a particular analysis owner or original HIR/lowering arena
is kept live by the actual Native AOT call frame while later stages allocate;
that question belongs to the parent lifetime/whole-source counterfactual, not a
new speculative Core collection change.
