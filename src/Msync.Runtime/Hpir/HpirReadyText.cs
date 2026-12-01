using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Msync.Core;
using Msync.Core.Hpir;

namespace Msync.Runtime.Hpir;

internal static unsafe class HpirReadyText
{
    internal const ulong Unavailable = ulong.MaxValue;
    private static readonly Encoding utf8;

    // Resolve BCL state on the managed emission owner, before native leaf calls.
    static HpirReadyText() => utf8 = Encoding.UTF8;

    internal static bool MayReject(HpirStringOp operation) => operation == HpirStringOp.Utf8Size;

    internal static nint Entry(HpirStringOp operation) => (nint)(operation switch
    {
        HpirStringOp.Contains => (delegate* unmanaged[Cdecl]<nint, nint, ulong>)&Contains,
        HpirStringOp.StartsWith => &StartsWith,
        HpirStringOp.EndsWith => &EndsWith,
        HpirStringOp.Equal => &Equal,
        HpirStringOp.NotEqual => &NotEqual,
        HpirStringOp.Less => &Less,
        HpirStringOp.LessEqual => &LessEqual,
        HpirStringOp.Greater => &Greater,
        HpirStringOp.GreaterEqual => &GreaterEqual,
        HpirStringOp.IsAscii => &IsAscii,
        HpirStringOp.Empty => &Empty,
        HpirStringOp.Length => &Length,
        HpirStringOp.Utf8Size => &Utf8Size,
        HpirStringOp.Compare => &Compare,
        HpirStringOp.LineFeedCount => &LineFeedCount,
        HpirStringOp.WordCount => &WordCount,
        _ => null
    });

    private static ReadOnlySpan<char> Text(nint address) => HpirTextStorage.Read(address);
    private static ulong Number(double value) => BitConverter.DoubleToUInt64Bits(value);
    private static ulong Bool(bool value) => value ? 1UL : 0;
    private static int Order(nint left, nint right) => TextSemantics.CompareOrdinal(Text(left), Text(right));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong Contains(nint left, nint right) => Bool(Text(left).Contains(Text(right), StringComparison.Ordinal));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong StartsWith(nint left, nint right) => Bool(Text(left).StartsWith(Text(right), StringComparison.Ordinal));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong EndsWith(nint left, nint right) => Bool(Text(left).EndsWith(Text(right), StringComparison.Ordinal));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong Equal(nint left, nint right) => Bool(Text(left).SequenceEqual(Text(right)));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong NotEqual(nint left, nint right) => Bool(!Text(left).SequenceEqual(Text(right)));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong Less(nint left, nint right) => Bool(Order(left, right) < 0);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong LessEqual(nint left, nint right) => Bool(Order(left, right) <= 0);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong Greater(nint left, nint right) => Bool(Order(left, right) > 0);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong GreaterEqual(nint left, nint right) => Bool(Order(left, right) >= 0);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong IsAscii(nint first, nint unused) => Bool(Ascii.IsValid(Text(first)));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong Empty(nint first, nint unused) => Bool(Text(first).IsEmpty);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong Length(nint first, nint unused) => Number(ScalarText.ScalarLength(Text(first)));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong Utf8Size(nint first, nint unused)
    {
        ReadOnlySpan<char> text = Text(first);
        // BCL's count is Int32; the canonical service owns overflow and its source diagnostic.
        return text.Length > int.MaxValue / 3 ? Unavailable : Number(utf8.GetByteCount(text));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong Compare(nint left, nint right) => Number(Math.Sign(Order(left, right)));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong LineFeedCount(nint first, nint unused) => Number(Text(first).Count('\n'));

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ulong WordCount(nint first, nint unused) => Number(ScalarText.WordCount(Text(first)));
}
