using Msync.Core.Hpir;

namespace Msync.Runtime.Hpir;

internal sealed partial class HpirMachineImage
{
    private sealed partial class X64
    {
        private bool CompareShortText(int pc, HpirStringOp operation, IReadOnlyList<int> arguments, int result)
        {
            if (operation is not (HpirStringOp.Equal or HpirStringOp.NotEqual or HpirStringOp.StartsWith)) return false;
            bool prefix = operation == HpirStringOp.StartsWith;
            var (leftRegister, leftOffset) = Operand(arguments[0]);
            Memory(0x8b, 8, leftRegister, leftOffset, wide: true);
            var (rightRegister, rightOffset) = Operand(arguments[1]);
            Memory(0x8b, 9, rightRegister, rightOffset, wide: true);
            Memory(0x8b, 1, 9, 0); // ecx = right length, in UTF-16 code units
            Memory(0x3b, 1, 8, 0); // cmp ecx, [r8]
            int wrongSize = Conditional(prefix ? (byte)0x87 : (byte)0x85);

            // Longer equal-length comparisons and prefixes belong to the vectorized host path.
            Emit(0x83, 0xf9, 0x08); // cmp ecx,8
            boundaries.Add((Conditional(0x87), pc));
            Emit(0x85, 0xc9); // test ecx,ecx
            int empty = Conditional(0x84);
            int next = Length;
            Memory(0x8b, 2, 8, HpirScalarImports.TextHeaderBytes, prefix: 0x66);
            Memory(0x3b, 2, 9, HpirScalarImports.TextHeaderBytes, prefix: 0x66);
            int mismatch = Conditional(0x85);
            Emit(0x49, 0x83, 0xc0, 0x02, 0x49, 0x83, 0xc1, 0x02, 0xff, 0xc9);
            Patch(Conditional(0x85), next);

            Patch(wrongSize, Length);
            Patch(empty, Length);
            Patch(mismatch, Length);
            // ZF is set only for an empty comparison or an exhausted matching prefix.
            Emit(0x0f, operation == HpirStringOp.NotEqual ? (byte)0x95 : (byte)0x94, 0xc0);
            Store(result, 1);
            return true;
        }
    }
}
