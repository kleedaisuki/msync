// SPDX-License-Identifier: Apache-2.0 WITH LLVM-exception
// LLVM a55e64432a516fd6507d3ecfba7407cfe425f940:
// InstructionSimplify.cpp simplifyInsertValueInst/simplifyExtractValueInst,
// simplifyFreezeInst, simplifyCall and default instruction dispatch.
using Msync.Core.Llvm;

namespace Msync.Optimization.Llvm;

public static partial class LlvmInstructionSimplify
{
    private static LlvmValue? SimplifyOtherInstruction(LlvmInstruction instruction, IReadOnlyList<LlvmValue> operands,
        BinaryQuery q, uint depth)
        => SimplifyOtherInstruction<IReadOnlyList<LlvmValue>>(instruction, operands, q, depth);

    private static LlvmValue? SimplifyOtherInstruction<TValues>(LlvmInstruction instruction, TValues operands,
        BinaryQuery q, uint depth) where TValues : IReadOnlyList<LlvmValue>
    {
        return instruction switch
        {
            LlvmAllocaInstruction => null,
            LlvmInsertValueInstruction insert => SimplifyAggregateInsert(operands[0], operands[1], insert.Indices, q),
            LlvmExtractValueInstruction extract => SimplifyAggregateExtract(operands[0], extract.Indices, q),
            LlvmFreezeInstruction => LlvmValueTracking.IsGuaranteedNotToBeUndefOrPoison(operands[0], q.Tree, q.Context, q.Metrics, assumptions: q.Assumptions, allowEphemerals: q.AllowEphemerals, conditions: q.DC)
                ? operands[0] : null,
            LlvmCallInstruction call => SimplifyScalarCall(call, operands, q),
            LlvmGetElementPtrInstruction gep => SimplifyGepInst(gep.SourceElementType, operands[0],
                new OperandTail<TValues>(operands, 1), gep.NoWrapFlags, q),
            LlvmLoadInstruction load => SimplifyScalarLoad(load, operands[0], q),
            _ => FoldBitwiseReplacedOperands(instruction, operands, q)
        };
    }

    private static LlvmValue? SimplifyAggregateInsert(LlvmValue aggregate, LlvmValue value,
        IReadOnlyList<uint> indices, BinaryQuery q)
    {
        Count(q.Metrics, "simplify.aggregate.insert_queries");
        if (aggregate is LlvmConstant a && value is LlvmConstant v)
            return LlvmConstantFolding.ConstantFoldInsertValueInstruction(a, v, indices, q.Metrics);
        if (value is LlvmPoisonValue || q.IsUndef(value) && LlvmValueTracking.IsGuaranteedNotToBePoison(aggregate)) return aggregate;
        if (value is not LlvmExtractValueInstruction extract || extract.AggregateOperand.Type != aggregate.Type ||
            !extract.Indices.SequenceEqual(indices)) return null;
        if (aggregate is LlvmPoisonValue || q.IsUndef(aggregate) && LlvmValueTracking.IsGuaranteedNotToBePoison(extract.AggregateOperand))
            return extract.AggregateOperand;
        return aggregate == extract.AggregateOperand ? aggregate : null;
    }

    private static LlvmValue? SimplifyAggregateExtract(LlvmValue aggregate, IReadOnlyList<uint> indices, BinaryQuery q)
    {
        Count(q.Metrics, "simplify.aggregate.extract_queries");
        if (aggregate is LlvmConstant constant)
            return LlvmConstantFolding.ConstantFoldExtractValueInstruction(constant, indices, q.Metrics);
        HashSet<LlvmInsertValueInstruction> visited = [];
        for (var insert = aggregate as LlvmInsertValueInstruction; insert is not null;
            insert = insert.AggregateOperand as LlvmInsertValueInstruction)
        {
            if (!visited.Add(insert)) break;
            int common = Math.Min(indices.Count, insert.Indices.Count);
            bool equal = true;
            for (int index = 0; index < common; ++index)
                if (indices[index] != insert.Indices[index]) { equal = false; break; }
            if (!equal) continue;
            if (indices.Count == insert.Indices.Count) return insert.InsertedValueOperand;
            break;
        }
        // The umul.with.overflow shortcut has no represented intrinsic ID.
        return null;
    }

    private static LlvmValue? SimplifyScalarCall<TValues>(LlvmCallInstruction call, TValues operands, BinaryQuery q)
        where TValues : IReadOnlyList<LlvmValue> =>
        SimplifyCallCore(call, operands[^1], operands, q);

    private static LlvmValue? SimplifyCallCore(LlvmCallInstruction call, LlvmValue callee, IReadOnlyList<LlvmValue> operands, BinaryQuery q)
        => SimplifyCallCore<IReadOnlyList<LlvmValue>>(call, callee, operands, q);

    private static LlvmValue? SimplifyCallCore<TArguments>(LlvmCallInstruction call, LlvmValue callee,
        TArguments operands, BinaryQuery q) where TArguments : IReadOnlyList<LlvmValue>
    {
        Count(q.Metrics, "simplify.call.queries");
        if (call.TailCallKind == LlvmTailCallKind.MustTail) return null;
        if (callee is LlvmUndefValue or LlvmConstantPointerNull) return LlvmPoisonValue.Get(call.Type);
        if (callee is LlvmFunction { IntrinsicDescriptor: { } descriptor })
        {
            LlvmValue[] arguments = call.ArgumentCount == 0 ? [] : new LlvmValue[call.ArgumentCount];
            for (int index = 0; index < arguments.Length; ++index) arguments[index] = operands[index];
            Count(q.Metrics, "simplify.call.arguments.materialized");
            return SimplifyScalarIntrinsic(descriptor.Kind, call.Type, arguments, q);
        }
        Count(q.Metrics, "simplify.call.arguments.deferred");
        if (q.Metrics is not null && call.CalledFunction is not null)
        {
            bool constantArgs = true;
            for (int index = 0; index < call.ArgumentCount; ++index)
                if (operands[index] is not LlvmConstant) { constantArgs = false; break; }
            if (constantArgs) Count(q.Metrics, "simplify.call.unrepresented_tli_intrinsic");
        }
        return null;
    }

    private readonly struct CallArgumentList(LlvmCallInstruction call) : IReadOnlyList<LlvmValue>
    {
        public int Count => call.ArgumentCount;
        public LlvmValue this[int index] => call.GetArgument(index);
        public IEnumerator<LlvmValue> GetEnumerator() => call.Arguments.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
