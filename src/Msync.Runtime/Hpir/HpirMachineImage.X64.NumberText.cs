using Msync.Core.Hpir;

namespace Msync.Runtime.Hpir;

internal sealed partial class HpirMachineImage
{
    private sealed partial class X64
    {
        private void ParseShortInteger(int pc, int argument, int result)
        {
            // Match ScalarNumberText's exact-in-binary64 path. Every miss
            // resumes the original service before writing any guest state.
            Load(argument, 8);
            Emit(0x48, 0x85, 0xc0); // test rax,rax
            boundaries.Add((Conditional(0x84), pc));
            Emit(0x49, 0x89, 0xc0); // mov r8,rax
            Memory(0x8b, 9, 8, 0); // mov r9d,[r8]
            Emit(0x41, 0x83, 0xf9, 0x10); // cmp r9d,16
            boundaries.Add((Conditional(0x87), pc));
            Memory(0x8d, 8, 8, HpirScalarImports.TextHeaderBytes, wide: true);
            Emit(0x45, 0x31, 0xd2); // xor r10d,r10d (sign)
            Emit(0x45, 0x85, 0xc9); // test r9d,r9d
            boundaries.Add((Conditional(0x84), pc));
            Memory(0xb7, 2, 8, 0, extended: true); // movzx edx,word [r8]
            Emit(0x83, 0xfa, 0x2d); // cmp edx,'-'
            int positive = Conditional(0x85);
            Emit(0x41, 0xba); Dword(1); // mov r10d,1
            int signed = Jump();
            Patch(positive, Length);
            Emit(0x83, 0xfa, 0x2b); // cmp edx,'+'
            int unsigned = Conditional(0x85);
            Patch(signed, Length);
            Emit(0x49, 0x83, 0xc0, 0x02, 0x41, 0xff, 0xc9); // add r8,2; dec r9d
            Patch(unsigned, Length);
            Emit(0x41, 0x8d, 0x41, 0xff, 0x83, 0xf8, 0x0e); // lea eax,[r9-1]; cmp eax,14
            boundaries.Add((Conditional(0x87), pc));
            Emit(0x31, 0xc0); // xor eax,eax
            int digit = Length;
            Memory(0xb7, 2, 8, 0, extended: true);
            Emit(0x83, 0xea, 0x30, 0x83, 0xfa, 0x09); // sub edx,'0'; cmp edx,9
            boundaries.Add((Conditional(0x87), pc));
            Emit(0x48, 0x6b, 0xc0, 0x0a, 0x48, 0x01, 0xd0); // imul rax,rax,10; add rax,rdx
            Emit(0x49, 0x83, 0xc0, 0x02, 0x41, 0xff, 0xc9);
            Patch(Conditional(0x85), digit);
            Emit(0xf2, 0x48, 0x0f, 0x2a, 0xc0); // cvtsi2sd xmm0,rax
            Emit(0x45, 0x85, 0xd2); // test r10d,r10d
            int done = Conditional(0x84);
            Emit(0x48, 0xb8); Qword(long.MinValue);
            Emit(0x66, 0x48, 0x0f, 0x6e, 0xc8, 0x66, 0x0f, 0x57, 0xc1); // movq xmm1,rax; xorpd xmm0,xmm1
            Patch(done, Length);
            FloatMemory(0x11, 0, result);
        }
    }
}
