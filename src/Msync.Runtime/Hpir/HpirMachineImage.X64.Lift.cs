using Msync.Core.Hpir;

namespace Msync.Runtime.Hpir;

internal sealed partial class HpirMachineImage
{
    private sealed partial class X64
    {
        private readonly record struct LiftOperand(HpirFutureInput Mode, int Pointer, int Payload);
        internal int FutureLiftSites { get; private set; }
        internal int FutureLiftRawBailoutSites { get; private set; }

        private bool PublishFutureLift(int pc, HpirImport import, IReadOnlyList<int> arguments, int result, int counter)
        {
            var (operation, leftMode, rightMode, layout) = HpirFutureImports.DecodeLift(import.Binding);
            HpirFutureImports.TryShape(operation, out int arity, out HpirWidth width, out HpirWidth output);
            int index = HpirFutureImports.IsMixedResult(leftMode, rightMode) ? 1 : 0;
            LiftOperand left = LiftInput(leftMode, arguments, ref index);
            LiftOperand right = arity == 2 ? LiftInput(rightMode, arguments, ref index) : default;
            if (HpirFutureImports.IsMixedResult(leftMode, rightMode))
            {
                Emit(0x48, 0x31, 0xd2);
                LiftPending(left);
                if (arity == 2) LiftPending(right);
                Emit(0x48, 0x85, 0xd2);
                boundaries.Add((Conditional(0x84), pc));
                ++FutureLiftRawBailoutSites;
            }
            ReadyAllocationPointer(pc, layout, counter);
            Emit(0x48, 0x89, 0xc2);
            LiftOperandStore(left, width, HpirFuture.DependencyOffset, HpirFuture.LiftOperandOffset(width, output, right: false));
            if (arity == 2)
                LiftOperandStore(right, width, HpirFuture.RightDependencyOffset, HpirFuture.LiftOperandOffset(width, output, right: true));
            Memory(0xc6, 0, 2, HpirFuture.OperationOffset); Emit((byte)operation);
            if (observe)
            {
                CountLiftEdge(counter + 1, HpirFuture.DependencyOffset);
                CountLiftEdge(counter + 2, HpirFuture.RightDependencyOffset);
            }
            // Read operands and initialize the entire cell before publishing an aliased result.
            Emit(0x48, 0x89, 0xd0);
            Store(result, 8);
            ++FutureLiftSites;
            return true;
        }

        private static LiftOperand LiftInput(HpirFutureInput mode, IReadOnlyList<int> arguments, ref int index)
        {
            int pointer = mode == HpirFutureInput.Ready ? 0 : arguments[index++];
            int payload = mode == HpirFutureInput.Deferred ? 0 : arguments[index++];
            return new(mode, pointer, payload);
        }

        private void LiftPending(LiftOperand operand)
        {
            if (operand.Mode == HpirFutureInput.Ready) return;
            Load(operand.Pointer, 8);
            Emit(0x48, 0x09, 0xc2);
        }

        private void LiftOperandStore(LiftOperand operand, HpirWidth width, int dependency, int payload)
        {
            int pending = -1;
            if (operand.Mode != HpirFutureInput.Ready)
            {
                Load(operand.Pointer, 8);
                Memory(0x89, A, 2, dependency, wide: true);
                if (operand.Mode == HpirFutureInput.Deferred) return;
                Emit(0x48, 0x85, 0xc0);
                pending = Conditional(0x85);
            }
            Load(operand.Payload, (int)width);
            Memory(width == HpirWidth.U8 ? 0x88 : 0x89, A, 2, payload, wide: width == HpirWidth.U64);
            if (pending >= 0) Patch(pending, Length);
        }

        private void CountLiftEdge(int counter, int dependency)
        {
            Memory(0x83, 7, 2, dependency, wide: true); Emit(0);
            int empty = Conditional(0x84);
            Count(counter);
            Patch(empty, Length);
        }
    }
}
