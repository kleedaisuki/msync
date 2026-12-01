using Msync.Core.Hpir;

namespace Msync.Runtime.Hpir;

internal sealed partial class HpirMachineImage
{
    private sealed partial class X64
    {
        internal int ReadyLeafSites { get; private set; }

        private bool ReadyLeaf(int pc, HpirImport import, IReadOnlyList<int> arguments, int result)
        {
            bool text = import.Service == HpirService.String;
            nint target = text ? HpirReadyText.Entry((HpirStringOp)import.Binding) : HpirReadyScalar.Entry(import);
            if (target == 0) return false;
            Load(arguments[0], 8);
            Emit(0x48, 0x89, windows ? (byte)0xc1 : (byte)0xc7); // first C ABI argument
            if (arguments.Count == 2)
            {
                Load(arguments[1], 8);
                Emit(0x48, 0x89, windows ? (byte)0xc2 : (byte)0xc6);
            }
            else Emit(0x31, windows ? (byte)0xd2 : (byte)0xf6);
            Emit(0x48, 0xb8); Qword(target); Emit(0xff, 0xd0);
            bool mayReject = text ? HpirReadyText.MayReject((HpirStringOp)import.Binding) : HpirReadyScalar.MayReject(import);
            if (mayReject)
            {
                Emit(0x48, 0x83, 0xf8, 0xff); // sentinel: canonical import, with no guest write or hit
                boundaries.Add((Conditional(0x84), pc));
            }
            Store(result, (int)import.Result);
            ReadyLeafSites++;
            return true;
        }

        private bool ReadyString(int pc, HpirImport import, IReadOnlyList<int> arguments, int result)
        {
            HpirStringOp operation = (HpirStringOp)import.Binding;
            if (operation == HpirStringOp.Empty)
            {
                Load(arguments[0], 8);
                Memory(0x83, 7, A, 0); Emit(0);
                Emit(0x0f, 0x94, 0xc0);
                Store(result, 1);
                return true;
            }
            return CompareShortText(pc, operation, arguments, result) || ReadyLeaf(pc, import, arguments, result);
        }
    }
}
