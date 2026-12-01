using System.Runtime.InteropServices;
using System.Text;
using Msync.Core;
using Msync.Core.Hpir;
using Msync.Runtime.Hpir;

internal static unsafe class HpirReadyTextChecks
{
    private static readonly HpirStringOp[] operations =
    [
        HpirStringOp.Contains, HpirStringOp.StartsWith, HpirStringOp.EndsWith, HpirStringOp.Equal,
        HpirStringOp.NotEqual, HpirStringOp.Less, HpirStringOp.LessEqual, HpirStringOp.Greater,
        HpirStringOp.GreaterEqual, HpirStringOp.IsAscii, HpirStringOp.Empty, HpirStringOp.Length,
        HpirStringOp.Utf8Size, HpirStringOp.Compare, HpirStringOp.LineFeedCount, HpirStringOp.WordCount
    ];

    internal static void Run()
    {
        string[] samples = ["", "a", "ABC xyz\n", "0123456789", "𐀀", "", "a🧪b", "é", "é",
            "\ud800x", "\udc00", "\ud800\ud800\udc00", "\0\t\r\n\u2003x\u3000", new('λ', 8193)];
        foreach (string left in samples)
            foreach (string right in samples)
                Check(left, right);
        foreach (HpirStringOp operation in Enum.GetValues<HpirStringOp>())
            if ((HpirReadyText.Entry(operation) != 0) != operations.Contains(operation)
                || HpirReadyText.MayReject(operation) != (operation == HpirStringOp.Utf8Size))
                throw new InvalidOperationException($"Ready String leaf admission changed for {operation}.");

        nint large = (nint)NativeMemory.Alloc(sizeof(int));
        try
        {
            *(int*)large = int.MaxValue;
            if (Call(HpirStringOp.Utf8Size, large, 0) != HpirReadyText.Unavailable)
                throw new InvalidOperationException("UTF-8 overflow must resume the canonical source-attributed service before payload access.");
        }
        finally { NativeMemory.Free((void*)large); }
        Console.WriteLine("PASS ready String C ABI leaves: Unicode/scalar/ordinal/UTF-8, long spans and canonical overflow admission");
    }

    private static void Check(string left, string right)
    {
        nint a = Allocate(left), b = Allocate(right);
        try
        {
            foreach (HpirStringOp operation in operations)
            {
                ulong actual = Call(operation, a, b), expected = Expected(operation, left, right);
                if (actual != expected)
                    throw new InvalidOperationException($"Ready String {operation}: expected 0x{expected:x16}, got 0x{actual:x16}.");
            }
        }
        finally { NativeMemory.Free((void*)a); NativeMemory.Free((void*)b); }
    }

    private static ulong Call(HpirStringOp operation, nint first, nint second) =>
        ((delegate* unmanaged[Cdecl]<nint, nint, ulong>)HpirReadyText.Entry(operation))(first, second);

    private static nint Allocate(string text)
    {
        nint address = (nint)NativeMemory.Alloc((nuint)(sizeof(int) + text.Length * sizeof(char)));
        HpirTextStorage.Write(address, text);
        return address;
    }

    private static ulong Expected(HpirStringOp operation, string left, string right) => operation switch
    {
        HpirStringOp.Contains => Bool(left.Contains(right, StringComparison.Ordinal)),
        HpirStringOp.StartsWith => Bool(left.StartsWith(right, StringComparison.Ordinal)),
        HpirStringOp.EndsWith => Bool(left.EndsWith(right, StringComparison.Ordinal)),
        HpirStringOp.Equal => Bool(left == right),
        HpirStringOp.NotEqual => Bool(left != right),
        HpirStringOp.Less => Bool(TextSemantics.CompareOrdinal(left, right) < 0),
        HpirStringOp.LessEqual => Bool(TextSemantics.CompareOrdinal(left, right) <= 0),
        HpirStringOp.Greater => Bool(TextSemantics.CompareOrdinal(left, right) > 0),
        HpirStringOp.GreaterEqual => Bool(TextSemantics.CompareOrdinal(left, right) >= 0),
        HpirStringOp.IsAscii => Bool(left.All(static code => code <= 127)),
        HpirStringOp.Empty => Bool(left.Length == 0),
        HpirStringOp.Length => Number(left.EnumerateRunes().Count()),
        HpirStringOp.Utf8Size => Number(Encoding.UTF8.GetByteCount(left)),
        HpirStringOp.Compare => Number(Math.Sign(TextSemantics.CompareOrdinal(left, right))),
        HpirStringOp.LineFeedCount => Number(left.Count(static code => code == '\n')),
        HpirStringOp.WordCount => Number(Words(left)),
        _ => throw new ArgumentOutOfRangeException(nameof(operation))
    };

    private static int Words(string text)
    {
        int words = 0;
        bool separated = true;
        foreach (Rune rune in text.EnumerateRunes())
        {
            bool whitespace = Rune.IsWhiteSpace(rune);
            if (separated && !whitespace) words++;
            separated = whitespace;
        }
        return words;
    }

    private static ulong Number(int value) => BitConverter.DoubleToUInt64Bits(value);
    private static ulong Bool(bool value) => value ? 1UL : 0;
}
