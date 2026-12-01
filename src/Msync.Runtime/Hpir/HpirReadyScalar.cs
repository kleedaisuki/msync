using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Msync.Core;
using Msync.Core.Hpir;

namespace Msync.Runtime.Hpir;

internal static unsafe class HpirReadyScalar
{
    internal const ulong Unavailable = HpirReadyText.Unavailable;

    internal static bool MayReject(HpirImport import) => import.Service is HpirService.ParseF64 or HpirService.ParseBool or HpirService.Word32;

    internal static nint Entry(HpirImport import)
    {
        delegate* unmanaged[Cdecl]<nint, nint, ulong> entry = import.Service switch
        {
            HpirService.ParseF64 => &ParseNumber,
            HpirService.ParseBool => &ParseBool,
            HpirService.MathF64 => (HpirMathOp)import.Binding switch
            {
                HpirMathOp.IsFinite => &IsFinite,
                HpirMathOp.IsNaN => &IsNaN,
                HpirMathOp.IsInfinite => &IsInfinite,
                HpirMathOp.IsInteger => &IsInteger,
                HpirMathOp.IsSafeInteger => &IsSafeInteger,
                HpirMathOp.SignBit => &SignBit,
                _ => null
            },
            HpirService.Word32 => (NumericIntrinsic)import.Binding switch
            {
                NumericIntrinsic.And => &And,
                NumericIntrinsic.Or => &Or,
                NumericIntrinsic.Xor => &Xor,
                NumericIntrinsic.Not => &Not,
                NumericIntrinsic.ShiftLeft => &ShiftLeft,
                NumericIntrinsic.ShiftRight => &ShiftRight,
                NumericIntrinsic.ShiftRightSigned => &ShiftRightSigned,
                NumericIntrinsic.RotateLeft => &RotateLeft,
                NumericIntrinsic.RotateRight => &RotateRight,
                NumericIntrinsic.PopCount => &PopCount,
                NumericIntrinsic.LeadingZeroCount => &LeadingZeroCount,
                NumericIntrinsic.TrailingZeroCount => &TrailingZeroCount,
                NumericIntrinsic.ReverseBytes => &ReverseBytes,
                _ => null
            },
            _ => null
        };
        return (nint)entry;
    }

    private static double Number(nint bits) => BitConverter.Int64BitsToDouble(bits);
    private static ulong Bits(double value) => BitConverter.DoubleToUInt64Bits(value);
    private static ulong Predicate(HpirMathOp operation, nint first) => ScalarMath.Predicate(operation, Number(first)) ? 1UL : 0;

    private static ulong Word(NumericIntrinsic operation, nint first, nint second)
    {
        if (!Word32.TryOperand(Number(first), out uint left) || !Word32.TryRightOperand(operation, Number(second), out uint right))
            return Unavailable;
        return Bits(Word32.Apply(operation, left, right));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong ParseNumber(nint first, nint unused) => first != 0 && ScalarNumberText.TryShortInteger(HpirTextStorage.Read(first), out double number)
        ? Bits(number) : Unavailable;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong ParseBool(nint first, nint unused) => first != 0 && bool.TryParse(HpirTextStorage.Read(first), out bool value)
        ? value ? 1UL : 0 : Unavailable;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong IsFinite(nint first, nint unused) => Predicate(HpirMathOp.IsFinite, first);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong IsNaN(nint first, nint unused) => Predicate(HpirMathOp.IsNaN, first);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong IsInfinite(nint first, nint unused) => Predicate(HpirMathOp.IsInfinite, first);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong IsInteger(nint first, nint unused) => Predicate(HpirMathOp.IsInteger, first);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong IsSafeInteger(nint first, nint unused) => Predicate(HpirMathOp.IsSafeInteger, first);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong SignBit(nint first, nint unused) => Predicate(HpirMathOp.SignBit, first);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong And(nint first, nint second) => Word(NumericIntrinsic.And, first, second);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong Or(nint first, nint second) => Word(NumericIntrinsic.Or, first, second);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong Xor(nint first, nint second) => Word(NumericIntrinsic.Xor, first, second);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong Not(nint first, nint second) => Word(NumericIntrinsic.Not, first, second);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong ShiftLeft(nint first, nint second) => Word(NumericIntrinsic.ShiftLeft, first, second);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong ShiftRight(nint first, nint second) => Word(NumericIntrinsic.ShiftRight, first, second);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong ShiftRightSigned(nint first, nint second) => Word(NumericIntrinsic.ShiftRightSigned, first, second);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong RotateLeft(nint first, nint second) => Word(NumericIntrinsic.RotateLeft, first, second);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong RotateRight(nint first, nint second) => Word(NumericIntrinsic.RotateRight, first, second);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong PopCount(nint first, nint second) => Word(NumericIntrinsic.PopCount, first, second);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong LeadingZeroCount(nint first, nint second) => Word(NumericIntrinsic.LeadingZeroCount, first, second);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong TrailingZeroCount(nint first, nint second) => Word(NumericIntrinsic.TrailingZeroCount, first, second);
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong ReverseBytes(nint first, nint second) => Word(NumericIntrinsic.ReverseBytes, first, second);
}
