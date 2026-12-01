using Msync.Core.Hpir;

namespace Msync.Runtime.Hpir;

internal sealed partial class HpirMachineImage
{
    private sealed partial class X64
    {
        private readonly Dictionary<int, long> numberConstants = [];
        internal int RemainderIntegerSites { get; private set; }
        internal int RemainderSignSplitSites { get; private set; }
        internal int RemainderPowerOfTwoSites { get; private set; }
        internal int RemainderSystemSites { get; private set; }
        internal int NumericConstantsScanned { get; private set; }

        private void PrepareNumericConstants(HpirInstruction[] instructions)
        {
            numberConstants.Clear();
            foreach (HpirInstruction op in instructions)
            {
                if (op.Op == HpirOp.ConstU64) numberConstants[op.D] = op.Immediate;
                else if (op.Op is not (HpirOp.ConstU8 or HpirOp.ConstU16 or HpirOp.ConstU32)) break;
                NumericConstantsScanned++;
            }
        }

        private void Remainder(HpirInstruction op, int counter)
        {
            nint entry = NativeSystemMath.Remainder;
            if (entry == 0) throw new PlatformNotSupportedException("binary64 remainder requires system fmod");
            FloatMemory(0x10, 0, op.A);
            FloatMemory(0x10, 1, op.B);
            List<int> general = [];
            int store = -1;
            if (numberConstants.TryGetValue(op.B, out long bits))
            {
                double value = BitConverter.Int64BitsToDouble(bits);
                if (value >= 1 && value <= 9223372036854775808d && value == Math.Truncate(value))
                {
                    RemainderIntegerSites++;
                    store = IntegerRemainder((ulong)value, bits, counter, general);
                }
            }
            if (store < 0) RemainderSystemSites++;
            foreach (int patch in general) Patch(patch, Length);
            Count(counter + 2);
            Emit(0x48, 0xb8); Qword(entry); Emit(0xff, 0xd0);
            if (store >= 0) Patch(store, Length);
            FloatMemory(0x11, 0, op.D);
        }

        private int IntegerRemainder(ulong divisor, long bits, int counter, List<int> general)
        {
            // Prologue literals suggest a specialization, not an alias proof.
            // Validate the actual divisor before touching either FP operand.
            Emit(0x66, 0x49, 0x0f, 0x7e, 0xc9); // movq r9,xmm1
            Emit(0x49, 0xb8); Qword(bits);
            Emit(0x4d, 0x39, 0xc1); // cmp r9,r8
            general.Add(Conditional(0x85));
            Emit(0xf2, 0x48, 0x0f, 0x2c, 0xc0); // cvttsd2si rax,xmm0
            Emit(0xf2, 0x48, 0x0f, 0x2a, 0xd0); // cvtsi2sd xmm2,rax
            Emit(0x66, 0x0f, 0x2e, 0xc2); // ucomisd xmm0,xmm2
            general.Add(Conditional(0x8a));
            general.Add(Conditional(0x85));
            Count(counter + 1);
            RemainderSignSplitSites++;
            return SignSplitRemainder(divisor);
        }

        private int SignSplitRemainder(ulong divisor)
        {
            if ((divisor & (divisor - 1)) == 0) RemainderPowerOfTwoSites++;
            Emit(0x66, 0x49, 0x0f, 0x7e, 0xc0); // movq r8,xmm0
            Emit(0x4d, 0x85, 0xc0); // test r8,r8 (original sign includes -0)
            int positive = Conditional(0x89);
            Emit(0x48, 0x89, 0xc1, 0x48, 0xc1, 0xf9, 0x3f);
            Emit(0x48, 0x31, 0xc8, 0x48, 0x29, 0xc8);
            UnsignedRemainder(divisor);
            Emit(0xf2, 0x48, 0x0f, 0x2a, 0xc0);
            Emit(0x49, 0xc1, 0xe8, 0x3f, 0x49, 0xc1, 0xe0, 0x3f);
            Emit(0x66, 0x49, 0x0f, 0x6e, 0xc8, 0x66, 0x0f, 0x56, 0xc1);
            int signedComplete = Jump();
            Patch(positive, Length);
            UnsignedRemainder(divisor);
            Emit(0xf2, 0x48, 0x0f, 0x2a, 0xc0);
            Patch(signedComplete, Length);
            return Jump();
        }

        private void UnsignedRemainder(ulong divisor)
        {
            if ((divisor & (divisor - 1)) != 0)
            {
                ConstantRemainder(divisor);
                return;
            }
            if (divisor - 1 <= uint.MaxValue) { Emit(0x25); Dword((int)(divisor - 1)); }
            else { Emit(0x48, 0xb9); Qword((long)(divisor - 1)); Emit(0x48, 0x21, 0xc8); }
        }

        private void ConstantRemainder(ulong divisor)
        {
            // floor(2^64 / d) underestimates the quotient by at most one;
            // q*d <= magnitude, and one subtraction restores the remainder.
            ulong reciprocal = (ulong)(((UInt128)1 << 64) / divisor);
            Emit(0x49, 0x89, 0xc1); // mov r9,rax
            Emit(0x48, 0xb9); Qword((long)reciprocal);
            Emit(0x48, 0xf7, 0xe1, 0x48, 0x89, 0xd0); // mul rcx; mov rax,rdx
            Emit(0x48, 0xb9); Qword((long)divisor);
            Emit(0x48, 0x0f, 0xaf, 0xc1, 0x49, 0x29, 0xc1); // imul rax,rcx; sub r9,rax
            Emit(0x49, 0x39, 0xc9); // cmp r9,rcx
            int corrected = Conditional(0x82);
            Emit(0x49, 0x29, 0xc9); // sub r9,rcx
            Patch(corrected, Length);
            Emit(0x4c, 0x89, 0xc8); // mov rax,r9
        }
    }
}
