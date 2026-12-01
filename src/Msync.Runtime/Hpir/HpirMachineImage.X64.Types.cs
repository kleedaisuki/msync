using Msync.Core.Hpir;

namespace Msync.Runtime.Hpir;

internal sealed partial class HpirMachineImage
{
    private sealed partial class X64
    {
        private int typeTable = -1;
        internal int TypeSelectionSites { get; private set; }
        internal int TypeDescriptorsEmbedded { get; private set; }

        private bool ReadyTypeName(HpirImport import, IReadOnlyList<int> arguments, int result)
        {
            Load(arguments[0], 4);
            Emit(0x05); Dword(import.Binding - 1);
            Memory(0x8b, 2, Context, State.LiteralOffset, wide: true);
            Emit(0x48, 0x8b, 0x04, 0xc2); // mov rax,[rdx+rax*8]
            Store(result, 8);
            ++TypeSelectionSites;
            return true;
        }

        private bool ReadyTypeAccepts(IReadOnlyList<int> arguments, int result)
        {
            if (typeTable < 0)
            {
                int skip = Jump();
                typeTable = Length;
                foreach (HpirTypeLiteral type in program.TypeLiterals)
                {
                    Dword((int)type.Kinds);
                    Dword(type.Element);
                }
                TypeDescriptorsEmbedded += program.TypeLiterals.Count;
                Patch(skip, Length);
            }
            Load(arguments[0], 4);
            Emit(0x41, 0x89, 0xc0); // mov r8d,eax
            Load(arguments[1], 4);
            Emit(0x41, 0x89, 0xc1, 0x41, 0xff, 0xc8, 0x41, 0xff, 0xc9);
            Emit(0x48, 0x8d, 0x15); // lea rdx,[rip+typeTable]
            Patch(Rel32(), typeTable);
            int loop = Length;
            Emit(0x45, 0x39, 0xc8); // cmp r8d,r9d
            int identical = Conditional(0x84);
            Emit(0x46, 0x8b, 0x14, 0xc2, 0x46, 0x8b, 0x1c, 0xca);
            Emit(0x45, 0x21, 0xda, 0x45, 0x39, 0xda); // target kinds include subject kinds
            int rejected = Conditional(0x85);
            Emit(0x46, 0x8b, 0x44, 0xc2, 0x04, 0x46, 0x8b, 0x4c, 0xca, 0x04);
            Emit(0x44, 0x89, 0xc0, 0x44, 0x09, 0xc8); // either element terminates the comparison
            int terminal = Conditional(0x88);
            Patch(Jump(), loop);
            Patch(identical, Length);
            Patch(terminal, Length);
            Emit(0xb0, 0x01);
            int done = Jump();
            Patch(rejected, Length);
            Emit(0x31, 0xc0);
            Patch(done, Length);
            Store(result, 1);
            ++TypeSelectionSites;
            return true;
        }
    }
}
