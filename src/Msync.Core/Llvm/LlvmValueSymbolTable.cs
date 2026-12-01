// SPDX-License-Identifier: Apache-2.0 WITH LLVM-exception
// LLVM a55e64432a516fd6507d3ecfba7407cfe425f940: ValueSymbolTable.h/.cpp.
using System.Buffers.Text;

namespace Msync.Core.Llvm;

public sealed class LlvmValueSymbolTable
{
    private readonly Dictionary<ReadOnlyMemory<byte>, LlvmValueName> values = new(new NameComparer());
    private readonly int maxNameSize;
    private readonly LlvmContext? context;
    internal uint LastUnique { get; set; }

    public LlvmValueSymbolTable(int maxNameSize = -1) => this.maxNameSize = maxNameSize;
    internal LlvmValueSymbolTable(LlvmContext context, int maxNameSize = -1) : this(maxNameSize) => this.context = context;
    public IEnumerable<LlvmValueName> Entries => values.Values;

    private sealed class NameComparer : IEqualityComparer<ReadOnlyMemory<byte>>,
        IAlternateEqualityComparer<ReadOnlySpan<byte>, ReadOnlyMemory<byte>>
    {
        public bool Equals(ReadOnlyMemory<byte> first, ReadOnlyMemory<byte> second) => first.Span.SequenceEqual(second.Span);
        public bool Equals(ReadOnlySpan<byte> first, ReadOnlyMemory<byte> second) => first.SequenceEqual(second.Span);
        public int GetHashCode(ReadOnlyMemory<byte> name) => GetHashCode(name.Span);
        public int GetHashCode(ReadOnlySpan<byte> name) { HashCode hash = new(); hash.AddBytes(name); return hash.ToHashCode(); }
        public ReadOnlyMemory<byte> Create(ReadOnlySpan<byte> name) => name.ToArray();
    }

    public LlvmValue? Lookup(ReadOnlySpan<byte> name)
    {
        context?.NameTrace?.AddMetric("llvm.names.lookups");
        return values.GetAlternateLookup<ReadOnlySpan<byte>>().TryGetValue(Truncate(name), out var entry) ? entry.Value : null;
    }

    private ReadOnlySpan<byte> Truncate(ReadOnlySpan<byte> name) =>
        maxNameSize > -1 && name.Length > maxNameSize ? name[..Math.Max(1, maxNameSize)] : name;

    internal LlvmValueName CreateValueName(ReadOnlySpan<byte> name, LlvmValue value)
    {
        name = Truncate(name);
        if (!values.GetAlternateLookup<ReadOnlySpan<byte>>().ContainsKey(name)) return Insert(name, value);
        context?.NameTrace?.AddMetric("llvm.names.collisions");
        return MakeUniqueName(value, name);
    }

    private LlvmValueName Insert(ReadOnlySpan<byte> name, LlvmValue value)
    {
        var entry = new LlvmValueName(name, value);
        values.Add(entry.Key, entry);
        context?.NameTrace?.AddMetric("llvm.names.created");
        context?.NameTrace?.AddMetric("llvm.names.owned_bytes", name.Length);
        return entry;
    }

    private LlvmValueName MakeUniqueName(LlvmValue value, ReadOnlySpan<byte> name)
    {
        int baseSize = name.Length;
        bool appendDot = value is LlvmGlobalValue global &&
            !(global.Parent is { } module && module.TargetTriple.IsNVPTX());
        Span<byte> suffix = stackalloc byte[11];
        int capacity = checked(baseSize + suffix.Length);
        Span<byte> candidate = capacity <= 256 ? stackalloc byte[capacity] : new byte[capacity];
        var lookup = values.GetAlternateLookup<ReadOnlySpan<byte>>();
        while (true)
        {
            context?.NameTrace?.AddMetric("llvm.names.unique_attempts");
            int prefix = appendDot ? 1 : 0;
            if (appendDot) suffix[0] = (byte)'.';
            _ = Utf8Formatter.TryFormat(++LastUnique, suffix[prefix..], out int digits);
            int length = prefix + digits;
            if (maxNameSize > -1 && baseSize + length > maxNameSize)
            {
                baseSize -= baseSize + length - maxNameSize;
                System.Diagnostics.Debug.Assert(baseSize >= 0);
                context?.NameTrace?.AddMetric("llvm.names.unique_truncations");
                continue;
            }
            var bytes = candidate[..(baseSize + length)];
            name[..baseSize].CopyTo(bytes);
            suffix[..length].CopyTo(bytes[baseSize..]);
            if (!lookup.ContainsKey(bytes)) return Insert(bytes, value);
            context?.NameTrace?.AddMetric("llvm.names.unique_collisions");
        }
    }

    internal void ReinsertValue(LlvmValue value)
    {
        var entry = value.GetValueName()!;
        if (values.TryAdd(entry.Key, entry))
        {
            context?.NameTrace?.AddMetric("llvm.names.reinserted");
            return;
        }
        context?.NameTrace?.AddMetric("llvm.names.reinsert_collisions");
        value.SetValueName(MakeUniqueName(value, entry.Key.Span));
    }

    internal void RemoveValueName(LlvmValueName entry)
    {
        bool removed = values.Remove(entry.Key);
        context?.NameTrace?.AddMetric(removed ? "llvm.names.removed" : "llvm.names.remove_missing");
    }
}
