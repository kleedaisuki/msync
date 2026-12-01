using Msync.Core;
using Msync.Core.Hpir;
using Msync.Core.Llvm;

namespace Msync.Hir;

public static partial class LlvmHpirLowerer
{
    private sealed partial class Geometry
    {
        internal (bool Text, bool Null)? TextTypePredicate(LlvmCallInstruction call)
        {
            if (call.ArgumentCount != 2 || RepresentationOperation(call) != LlvmRuntimeConversionOperation.IsType
                || call.GetArgument(1) is not LlvmLoadInstruction { IsSimple: true, PointerOperand: LlvmGlobalVariable witness }
                || TypeLiteral(witness) is not { } expected) return null;
            bool text = expected.Accepts(TypeRef.String);
            bool nullable = (ReflectedType(call, 0)?.Kind & TypeKind.Null) != 0;
            return (text, nullable ? expected.Accepts(TypeRef.Null) : text);
        }
    }

    private sealed partial class Body
    {
        private int textTypePredicates;
        private Dictionary<int, int>? textPredicateRoots;

        private bool TryTextTypePredicate(LlvmCallInstruction call)
        {
            if (!TextCell(call.GetArgument(0)) || geometry.TextTypePredicate(call) is not { } accepts) return false;
            int payload = Payload(call);
            int absent = Location(call);
            var value = call.GetArgument(0);
            if (accepts.Text == accepts.Null)
            {
                Add(new(HpirOp.ConstU64, absent), call.Source);
                Add(new(HpirOp.ConstU8, payload, Immediate: accepts.Text ? 1 : 0), call.Source);
            }
            else if (geometry.StoredText(value) || geometry.MixedTextResult(value))
                SelectTextCarrier(call, value, Emit);
            else Emit(pending: true);
            ++textTypePredicates;
            return true;

            void Emit(bool pending)
            {
                if (!pending)
                {
                    int zero = FormatImmediate(call, 0);
                    if (accepts.Null) Add(new(HpirOp.EqU64, payload, Location(value), zero), call.Source);
                    else Add(new(HpirOp.LtU64, payload, zero, Location(value)), call.Source);
                    Add(new(HpirOp.ConstU64, absent), call.Source);
                    return;
                }
                int isNull = accepts.Null ? absent : Reserve(8, 8);
                EmitCall(call, ~geometry.TextInputImport(HpirService.TextIsNull), isNull, [Location(value)]);
                if (accepts.Text)
                {
                    (textPredicateRoots ??= [])[code.Count] = isNull;
                    EmitCall(call, ~geometry.LiftImport(HpirFutureOperation.Not, HpirFutureInput.Deferred, HpirFutureInput.Ready),
                        absent, [isNull]);
                }
            }
        }
    }
}
