// SPDX-License-Identifier: Apache-2.0 WITH LLVM-exception
// LLVM a55e64432a516fd6507d3ecfba7407cfe425f940: InstructionSimplify.cpp
// simplifyInstruction / simplifyInstructionWithOperands SimplifyQuery dispatch.
using Msync.Core.Llvm;

namespace Msync.Optimization.Llvm;

public static partial class LlvmInstructionSimplify
{
    internal static LlvmValue? SimplifyInstruction(LlvmInstruction instruction, BinaryQuery query)
    {
        if (query.Context is null) query = query with { Context = instruction };
        LlvmValue? result = instruction switch
        {
            LlvmPhiInstruction phi => SimplifyPhiCore(phi, query),
            LlvmBinaryOperator binary => SimplifyBinaryWithQuery(binary, query),
            LlvmICmpInstruction compare => SimplifyIntegerCompare(compare.Predicate, compare.Left, compare.Right, query, 3),
            LlvmFCmpInstruction compare => SimplifyFloatingCompare(compare.Predicate, compare.Left, compare.Right, compare.FastMathFlags, query, 3),
            LlvmCastInstruction cast => SimplifyIntegerCast(cast.Opcode, cast.Operand, cast.Type, query, 3),
            LlvmSelectInstruction select => SimplifyScalarSelect(select.Condition, select.TrueValue, select.FalseValue, select.FastMathFlags, query, 3),
            LlvmUnaryOperator unary => SimplifyFNeg(unary.Operand, query),
            _ => SimplifyInstructionOperands(instruction, query)
        };
        return ReferenceEquals(result, instruction) ? LlvmPoisonValue.Get(instruction.Type) : result;
    }

    private static LlvmValue? SimplifyInstructionOperands(LlvmInstruction instruction, BinaryQuery query)
    {
        Count(query.Metrics, "simplify.operands.instruction_views");
        return SimplifyOtherInstruction(instruction, new InstructionOperandList(instruction), query, 3);
    }

    private readonly struct InstructionOperandList(LlvmInstruction instruction) : IReadOnlyList<LlvmValue>
    {
        public int Count => instruction.OperandCount;
        public LlvmValue this[int index] => instruction.GetOperand(index)!;
        public IEnumerator<LlvmValue> GetEnumerator() => instruction.Operands.Select(static value => value!).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private readonly struct OperandTail<TValues>(TValues values, int first) : IReadOnlyList<LlvmValue>
        where TValues : IReadOnlyList<LlvmValue>
    {
        public int Count => values.Count - first;
        public LlvmValue this[int index] => values[first + index];
        public IEnumerator<LlvmValue> GetEnumerator()
        {
            for (int index = first; index < values.Count; ++index) yield return values[index];
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static LlvmValue? SimplifyBinaryWithQuery(LlvmBinaryOperator instruction, BinaryQuery query) =>
        instruction.Opcode is LlvmOpcode.FAdd or LlvmOpcode.FSub or LlvmOpcode.FMul or LlvmOpcode.FDiv or LlvmOpcode.FRem
            ? SimplifyFloatingBinary(instruction.Opcode, instruction.Left, instruction.Right, instruction.FastMathFlags, query)
            : SimplifyIntegerBinary(instruction.Opcode, instruction.Left, instruction.Right,
                query.UseInstructionInfo && instruction.HasNoSignedWrap, query.UseInstructionInfo && instruction.HasNoUnsignedWrap,
                query.UseInstructionInfo && instruction.IsExact, query, 3);
}
