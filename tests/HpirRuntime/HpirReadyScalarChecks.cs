using System.Globalization;
using System.Runtime.InteropServices;
using Msync.Core;
using Msync.Core.Hpir;
using Msync.Runtime;
using Msync.Runtime.Hpir;

internal static unsafe class HpirReadyScalarChecks
{
    internal static void Run()
    {
        double[] values = [0, -0d, 1, -1, 0.5, -0.5, double.Epsilon, -double.Epsilon, 31, 32,
            2147483648, uint.MaxValue, 4294967296, double.MaxValue, double.MinValue,
            double.PositiveInfinity, double.NegativeInfinity,
            BitConverter.Int64BitsToDouble(0x7ff8000000000042), BitConverter.Int64BitsToDouble(unchecked((long)0xfff8000000000024)),
            9007199254740991, 9007199254740992];
        foreach (NumericIntrinsic operation in Enum.GetValues<NumericIntrinsic>().Where(operation => operation is >= NumericIntrinsic.And and <= NumericIntrinsic.ReverseBytes))
            foreach (double first in values)
                foreach (double second in values)
                    CheckWord(operation, first, second);
        foreach (HpirMathOp operation in Enum.GetValues<HpirMathOp>().Where(operation => operation is >= HpirMathOp.IsFinite and <= HpirMathOp.SignBit))
            foreach (double value in values)
            {
                HpirImport import = HpirScalarImports.MathCall(operation);
                ulong actual = Call(import, Bits(value), 0);
                ulong expected = ScalarMath.Predicate(operation, value) ? 1UL : 0;
                if (actual != expected || HpirReadyScalar.MayReject(import))
                    throw new InvalidOperationException($"Scalar native predicate {operation} changed {value:R}.");
            }
        CheckParsing();
        Console.WriteLine("PASS ready Number/Bool/Word32 C ABI leaves: raw bits, exact word/count domains and canonical slow admission");
    }

    private static void CheckWord(NumericIntrinsic operation, double first, double second)
    {
        bool count = operation is NumericIntrinsic.ShiftLeft or NumericIntrinsic.ShiftRight or NumericIntrinsic.ShiftRightSigned
            or NumericIntrinsic.RotateLeft or NumericIntrinsic.RotateRight;
        bool binary = operation is NumericIntrinsic.And or NumericIntrinsic.Or or NumericIntrinsic.Xor;
        bool firstValid = first >= 0 && first <= uint.MaxValue && first == Math.Truncate(first);
        bool secondValid = !count && !binary || second >= 0 && second <= (count ? 31 : uint.MaxValue) && second == Math.Truncate(second);
        HpirImport import = new(HpirService.Word32, (int)operation, HpirWidth.U64,
            binary || count ? [HpirWidth.U64, HpirWidth.U64] : [HpirWidth.U64]);
        ulong actual = Call(import, Bits(first), Bits(second));
        ulong expected = firstValid && secondValid ? Bits(Word32.Apply(operation, (uint)first, count || binary ? (uint)second : 0))
            : HpirReadyScalar.Unavailable;
        if (actual != expected || !HpirReadyScalar.MayReject(import)
            || Word32.TryOperand(first, out uint word) != firstValid || !firstValid && word != 0)
            throw new InvalidOperationException($"Native Word32 {operation}({first:R}, {second:R}) changed its exact domain or result.");
    }

    private static void CheckParsing()
    {
        HpirImport number = HpirScalarImports.ParseCall(HpirService.ParseF64);
        foreach (string text in new[] { "0", "-0", "+0", "-000", "42", "+999999999999999", "-999999999999999" })
            if (TextCall(number, text) != Bits(double.Parse(text, CultureInfo.InvariantCulture)))
                throw new InvalidOperationException($"Native Number short parse changed '{text}'.");
        foreach (string text in new[] { "", "+", "-", "1.5", "1e3", " 42 ", "0x2a", "NaN", "Infinity", "9999999999999999", "12x" })
            if (TextCall(number, text) != HpirReadyScalar.Unavailable)
                throw new InvalidOperationException($"Native Number parse admitted general syntax '{text}'.");
        HpirImport boolean = HpirScalarImports.ParseCall(HpirService.ParseBool);
        foreach (string text in new[] { "true", "FALSE", "TrUe", " false ", "\0true\0", "\u2003true\u3000", "1", "", "tru", "false x" })
        {
            ulong expected = bool.TryParse(text, out bool parsed) ? parsed ? 1UL : 0 : HpirReadyScalar.Unavailable;
            if (TextCall(boolean, text) != expected)
                throw new InvalidOperationException($"Native Bool parse changed '{text}'.");
        }
        if (Call(number, 0, 0) != HpirReadyScalar.Unavailable || Call(boolean, 0, 0) != HpirReadyScalar.Unavailable
            || !HpirReadyScalar.MayReject(number) || !HpirReadyScalar.MayReject(boolean)
            || HpirReadyScalar.Entry(HpirScalarImports.MathCall(HpirMathOp.Sqrt)) != 0)
            throw new InvalidOperationException("Scalar leaf admission lost canonical ownership for null/general/error inputs.");
    }

    private static ulong TextCall(HpirImport import, string text)
    {
        nint address = (nint)NativeMemory.Alloc((nuint)(sizeof(int) + text.Length * sizeof(char)));
        try { HpirTextStorage.Write(address, text); return Call(import, (ulong)address, 0); }
        finally { NativeMemory.Free((void*)address); }
    }

    private static ulong Call(HpirImport import, ulong first, ulong second) =>
        ((delegate* unmanaged[Cdecl]<nint, nint, ulong>)HpirReadyScalar.Entry(import))(unchecked((nint)first), unchecked((nint)second));

    private static ulong Bits(double value) => BitConverter.DoubleToUInt64Bits(value);
}
