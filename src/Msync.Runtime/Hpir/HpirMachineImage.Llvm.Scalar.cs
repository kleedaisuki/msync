using System.Runtime.InteropServices;
using Msync.Core;
using Msync.Core.Hpir;

namespace Msync.Runtime.Hpir;

internal sealed partial class HpirMachineImage
{
    private sealed partial class LlvmEmitter
    {
        private const string TruncateBinary64 = "llvm.x86.sse2.cvttsd2si64";
        private static bool HardwareExactInteger => RuntimeInformation.ProcessArchitecture == Architecture.X64;
        private readonly Dictionary<int, long> scalarNumberConstants = [];

        internal int RemainderIntegerSites { get; private set; }
        internal int RemainderPowerOfTwoSites { get; private set; }
        internal int RemainderSystemSites { get; private set; }
        internal int NumericConstantsScanned { get; private set; }
        internal int HardwareExactIntegerSites { get; private set; }

        private void PrepareRemainders(HpirInstruction[] code)
        {
            scalarNumberConstants.Clear();
            // Producers interleave constant fields and address initialization.
            // These are hints only: each remainder checks its actual divisor.
            foreach (HpirInstruction op in code)
            {
                if (op.Op == HpirOp.ConstU64) scalarNumberConstants[op.D] = op.Immediate;
                else if (op.Op is HpirOp.Call or HpirOp.Branch or HpirOp.Jump or HpirOp.Return) break;
                if (op.Op is HpirOp.ConstU8 or HpirOp.ConstU16 or HpirOp.ConstU32 or HpirOp.ConstU64)
                    NumericConstantsScanned++;
            }
        }

        private void Scalar(HpirInstruction op)
        {
            switch (op.Op)
            {
                case HpirOp.CopyU8: ScalarCopy(op, "i8"); return;
                case HpirOp.CopyU16: ScalarCopy(op, "i16"); return;
                case HpirOp.CopyU32: ScalarCopy(op, "i32"); return;
                case HpirOp.CopyU64: ScalarCopy(op, "i64"); return;
                case HpirOp.ConstU8: Write(op.D, "i8", Number(unchecked((byte)op.Immediate))); return;
                case HpirOp.ConstU16: Write(op.D, "i16", Number(unchecked((ushort)op.Immediate))); return;
                case HpirOp.ConstU32: Write(op.D, "i32", Number(unchecked((uint)op.Immediate))); return;
                case HpirOp.ConstU64: Write(op.D, "i64", Number(op.Immediate)); return;
                case HpirOp.AddressOf:
                    ScalarAddress(op.D, Address(Frame, op.A));
                    return;
                case HpirOp.AddressOfStatic:
                    ScalarBank(op, State.LiteralOffset, checked((int)op.Immediate));
                    return;
                case HpirOp.AddressOfStaticCell:
                    ScalarAddress(op.D, ScalarBankAddress(State.LiteralOffset, checked((int)op.Immediate)));
                    return;
                case HpirOp.AddressOfGlobal:
                    ScalarBank(op, State.GlobalOffset, checked((int)op.Immediate));
                    return;
                case HpirOp.AddressOfTypeCell:
                    ScalarBank(op, State.LiteralOffset, checked(program.TextLiterals.Count + (int)op.Immediate));
                    return;
                case HpirOp.AddressOfConnection:
                    string address = Value($"load i64, ptr {ScalarBankAddress(State.LiteralOffset, HpirConnectionAbi.Text(op.Immediate))}, align 1");
                    Write(op.D, "i64", Value($"or i64 {address}, {Number((long)HpirConnectionAbi.Kind(op.Immediate))}"));
                    return;
                case HpirOp.AddPointer or HpirOp.AddU64: ScalarBinary(op, "i64", "add"); return;
                case HpirOp.OffsetPointer:
                    Write(op.D, "i64", Value($"add i64 {Read(op.A, "i64")}, {Number(op.Immediate)}"));
                    return;
                case HpirOp.SubU64: ScalarBinary(op, "i64", "sub"); return;
                case HpirOp.MulU64: ScalarBinary(op, "i64", "mul"); return;
                case HpirOp.AndU64: ScalarBinary(op, "i64", "and"); return;
                case HpirOp.OrU64: ScalarBinary(op, "i64", "or"); return;
                case HpirOp.XorU64: ScalarBinary(op, "i64", "xor"); return;
                case HpirOp.AndU8: ScalarBinary(op, "i8", "and"); return;
                case HpirOp.OrU8: ScalarBinary(op, "i8", "or"); return;
                case HpirOp.XorU8: ScalarBinary(op, "i8", "xor"); return;
                case HpirOp.ShlU64: ScalarShift(op, "shl"); return;
                case HpirOp.ShrU64: ScalarShift(op, "lshr"); return;
                case HpirOp.SarI64: ScalarShift(op, "ashr"); return;
                case HpirOp.EqU8: ScalarCompare(op, "i8", "icmp eq"); return;
                case HpirOp.EqU64: ScalarCompare(op, "i64", "icmp eq"); return;
                case HpirOp.LtU64: ScalarCompare(op, "i64", "icmp ult"); return;
                case HpirOp.LeU64: ScalarCompare(op, "i64", "icmp ule"); return;
                case HpirOp.LtI64: ScalarCompare(op, "i64", "icmp slt"); return;
                case HpirOp.LeI64: ScalarCompare(op, "i64", "icmp sle"); return;
                case HpirOp.AddF64: ScalarBinary(op, "double", "fadd"); return;
                case HpirOp.SubF64: ScalarBinary(op, "double", "fsub"); return;
                case HpirOp.MulF64: ScalarBinary(op, "double", "fmul"); return;
                case HpirOp.DivF64: ScalarBinary(op, "double", "fdiv"); return;
                case HpirOp.NegF64:
                    Write(op.D, "i64", Value($"xor i64 {Read(op.A, "i64")}, {Number(long.MinValue)}"));
                    return;
                case HpirOp.EqF64: ScalarCompare(op, "double", "fcmp oeq"); return;
                case HpirOp.NeF64: ScalarCompare(op, "double", "fcmp une"); return;
                case HpirOp.LtF64: ScalarCompare(op, "double", "fcmp olt"); return;
                case HpirOp.LeF64: ScalarCompare(op, "double", "fcmp ole"); return;
                case HpirOp.GtF64: ScalarCompare(op, "double", "fcmp ogt"); return;
                case HpirOp.GeF64: ScalarCompare(op, "double", "fcmp oge"); return;
                case HpirOp.SignExtendI8: ScalarConvert(op, "i8", "i64", "sext"); return;
                case HpirOp.SignExtendI16: ScalarConvert(op, "i16", "i64", "sext"); return;
                case HpirOp.SignExtendI32: ScalarConvert(op, "i32", "i64", "sext"); return;
                case HpirOp.ConvertI64ToF64: ScalarConvert(op, "i64", "double", "sitofp"); return;
                case HpirOp.ConvertU8ToF64: ScalarConvert(op, "i8", "double", "uitofp"); return;
                case HpirOp.OrdinalF64ToU64: ScalarOrdinal(op); return;
                case HpirOp.BoolFromF64:
                    ScalarBoolean(op.D, Value($"fcmp one double {Read(op.A, "double")}, 0.000000e+00"));
                    return;
                default:
                    throw new MsyncException($"Unsupported LLVM HPIR scalar operation '{op.Op}'.");
            }
        }

        private void ScalarCopy(HpirInstruction op, string type) => Write(op.D, type, Read(op.A, type));

        private void ScalarAddress(int destination, string pointer) =>
            Write(destination, "i64", Value($"ptrtoint ptr {pointer} to i64"));

        private string ScalarBankAddress(int stateOffset, int index)
        {
            string bank = Value($"load ptr, ptr {Address(StatePointer, stateOffset)}, align 1");
            return Address(bank, checked(index * sizeof(long)));
        }

        private void ScalarBank(HpirInstruction op, int offset, int index) =>
            Write(op.D, "i64", Value($"load i64, ptr {ScalarBankAddress(offset, index)}, align 1"));

        private void ScalarBinary(HpirInstruction op, string type, string operation)
        {
            string left = Read(op.A, type), right = Read(op.B, type);
            Write(op.D, type, Value($"{operation} {type} {left}, {right}"));
        }

        private void ScalarShift(HpirInstruction op, string operation)
        {
            string left = Read(op.A, "i64"), right = Read(op.B, "i64");
            string count = Value($"and i64 {right}, 63");
            Write(op.D, "i64", Value($"{operation} i64 {left}, {count}"));
        }

        private void ScalarCompare(HpirInstruction op, string type, string predicate)
        {
            string left = Read(op.A, type), right = Read(op.B, type);
            ScalarBoolean(op.D, Value($"{predicate} {type} {left}, {right}"));
        }

        private void ScalarBoolean(int destination, string predicate) =>
            Write(destination, "i8", Value($"zext i1 {predicate} to i8"));

        private void ScalarConvert(HpirInstruction op, string source, string destination, string operation) =>
            Write(op.D, destination, Value($"{operation} {source} {Read(op.A, source)} to {destination}"));

        private string ScalarSystemRemainder(string left, string right)
        {
            if (NativeSystemMath.Remainder == 0) throw new PlatformNotSupportedException("binary64 remainder requires system fmod");
            string entry = Helper(FmodSlot);
            return Value($"call double {entry}(double {left}, double {right}) nounwind memory(inaccessiblemem: readwrite)");
        }

        private void EmitRemainder(HpirInstruction op, int pc, int counter)
        {
            string left = Read(op.A, "double"), right = Read(op.B, "double");
            if (!ScalarRemainderDivisor(op.B, out long bits, out ulong divisor))
            {
                RemainderSystemSites++;
                Count(counter + 2);
                Write(op.D, "double", ScalarSystemRemainder(left, right));
                return;
            }

            RemainderIntegerSites++;
            string fast = Label(), system = Label(), done = Label();
            string divisorBits = Value($"bitcast double {right} to i64");
            string sameDivisor = Value($"icmp eq i64 {divisorBits}, {Number(bits)}");
            (string integer, string exact) = ScalarExactInteger(left);
            string eligible = Value($"and i1 {sameDivisor}, {exact}");
            Line($"br i1 {eligible}, label %{fast}, label %{system}");

            Block(fast);
            Count(counter + 1);
            string sign = Value($"ashr i64 {integer}, 63");
            string unsigned = Value($"xor i64 {integer}, {sign}");
            string magnitude = Value($"sub i64 {unsigned}, {sign}");
            bool powerOfTwo = (divisor & (divisor - 1)) == 0;
            if (powerOfTwo) RemainderPowerOfTwoSites++;
            string remainder = powerOfTwo
                ? Value($"and i64 {magnitude}, {Number((long)(divisor - 1))}")
                : Value($"urem i64 {magnitude}, {Number(unchecked((long)divisor))}");
            string number = Value($"sitofp i64 {remainder} to double");
            string numberBits = Value($"bitcast double {number} to i64");
            string inputBits = Value($"bitcast double {left} to i64");
            string signBit = Value($"and i64 {inputBits}, {Number(long.MinValue)}");
            string signedBits = Value($"or i64 {numberBits}, {signBit}");
            string result = Value($"bitcast i64 {signedBits} to double");
            Line($"br label %{done}");

            Block(system);
            Count(counter + 2);
            string ordinary = ScalarSystemRemainder(left, right);
            Line($"br label %{done}");

            Block(done);
            Write(op.D, "double", Value($"phi double [ {result}, %{fast} ], [ {ordinary}, %{system} ]"));
        }

        private (string Integer, string Exact) ScalarExactInteger(string number)
        {
            if (HardwareExactInteger)
            {
                HardwareExactIntegerSites++;
                string lanes = Value($"insertelement <2 x double> zeroinitializer, double {number}, i64 0");
                string integer = Value($"call i64 @{TruncateBinary64}(<2 x double> {lanes})");
                // The hardware's invalid-conversion sentinel only round-trips for the valid -2^63 input.
                return (integer, RoundTrips(number, integer));
            }
            string low = Value($"fcmp oge double {number}, 0xC3E0000000000000");
            string high = Value($"fcmp olt double {number}, 0x43E0000000000000");
            string range = Value($"and i1 {low}, {high}");
            // Generic LLVM conversion would produce poison outside the representable range.
            string bounded = Value($"select i1 {range}, double {number}, double 0.000000e+00");
            string converted = Value($"fptosi double {bounded} to i64");
            return (converted, Value($"and i1 {range}, {RoundTrips(number, converted)}"));
        }

        private string RoundTrips(string number, string integer)
        {
            string restored = Value($"sitofp i64 {integer} to double");
            return Value($"fcmp oeq double {number}, {restored}");
        }

        private bool ScalarRemainderDivisor(int operand, out long bits, out ulong divisor)
        {
            divisor = 0;
            if (!scalarNumberConstants.TryGetValue(operand, out bits)) return false;
            double value = BitConverter.Int64BitsToDouble(bits);
            if (value < 1 || value > 9223372036854775808d || value != Math.Truncate(value)) return false;
            divisor = (ulong)value;
            return true;
        }

        private void ScalarOrdinal(HpirInstruction op)
        {
            string number = Read(op.A, "double");
            if (HardwareExactInteger)
            {
                (string integer, string exact) = ScalarExactInteger(number);
                string natural = Value($"icmp sge i64 {integer}, 0");
                string accepted = Value($"and i1 {natural}, {exact}");
                Write(op.D, "i64", Value($"select i1 {accepted}, i64 {integer}, i64 -1"));
                return;
            }
            string nonnegative = Value($"fcmp oge double {number}, 0.000000e+00");
            string belowLimit = Value($"fcmp olt double {number}, 0x43E0000000000000");
            string inRange = Value($"and i1 {nonnegative}, {belowLimit}");
            // fptoui is undefined outside its domain. Select a representable
            // operand before conversion; only the final result admits integers.
            string bounded = Value($"select i1 {inRange}, double {number}, double 0.000000e+00");
            string ordinal = Value($"fptoui double {bounded} to i64");
            string restored = Value($"uitofp i64 {ordinal} to double");
            string integral = Value($"fcmp oeq double {number}, {restored}");
            string valid = Value($"and i1 {inRange}, {integral}");
            Write(op.D, "i64", Value($"select i1 {valid}, i64 {ordinal}, i64 -1"));
        }
    }
}
