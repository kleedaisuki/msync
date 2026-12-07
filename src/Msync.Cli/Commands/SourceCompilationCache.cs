using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Msync.Core;
using Msync.Core.Hpir;
using Msync.Hir;
using Msync.Optimization.Llvm;
using Msync.Runtime;

namespace Msync.Cli;

// Only the pure source-to-relocatable boundary is shared between processes.
internal sealed class SourceCompilationCache(string directory, string source, string file, int optimization, ulong route)
{
    private const int DigestBytes = 32, MaxBytes = 8 * 1024 * 1024, Slots = 128;

    private const int PrefixBytes = sizeof(ulong) + DigestBytes;
    private readonly string entry = Path.Combine(directory, $"source-{route & (Slots - 1):x2}");
    private byte[]? key, secret;

    internal static SourceCompilationCache? Open(string source, string file, int optimization, TelemetrySession? telemetry)
    {
        using var span = telemetry?.Begin("compiler.source_cache.lookup");
        span?.SetAttribute("source.file", file);
        try
        {
            string? configured = Environment.GetEnvironmentVariable("MSYNC_SOURCE_CACHE");
            if (string.Equals(configured, "off", StringComparison.OrdinalIgnoreCase))
                return Skip(span, "configured-off");
            string? directory = string.IsNullOrWhiteSpace(configured)
                ? PrivateCacheFiles.DefaultDirectory("source-cache") : Path.GetFullPath(configured);
            if (directory is null) return Skip(span, "no-user-cache-directory");
            ulong route = Route(Path.GetFullPath(file), source.Length, optimization);
            var result = new SourceCompilationCache(directory, source, file, optimization, route);
            span?.SetMetric("cache.slot", (long)(route & (Slots - 1)));
            span?.SetMetric("source.utf16_units", source.Length);
            span?.SetAttribute("cache.outcome", "available");
            span?.Complete();
            return result;
        }
        catch (Exception error) when (Unavailable(error))
        {
            span?.SetAttribute("cache.outcome", "unavailable");
            span?.Fail(error);
            return null;
        }
    }

    // This fingerprint selects an expendable slot; it never authenticates an input.
    private static ulong Route(string path, int length, int optimization)
    {
        ulong value = 14695981039346656037UL;
        foreach (char c in path) value = (value ^ c) * 1099511628211UL;
        value = (value ^ (uint)length) * 1099511628211UL;
        return (value ^ (uint)optimization) * 1099511628211UL;
    }

    private bool Prepare(TelemetrySpan? span)
    {
        if (key is null)
        {
            using var identity = span?.Begin("compiler.source_cache.key", TelemetryLevel.Phases);
            identity?.SetMetric("source.utf16_units", source.Length);
            key = identity is null ? Key(source, file, optimization) :
                identity.Measure((source, file, optimization), static input => Key(input.source, input.file, input.optimization));
            if (key is null) return false;
        }
        if (secret is null)
        {
            using var store = span?.Begin("compiler.source_cache.private_store", TelemetryLevel.Phases);
            secret = store is null ? OpenStore(directory) : store.Measure(directory, OpenStore);
        }
        return true;
    }

    private static byte[] OpenStore(string directory)
    {
        PrivateCacheFiles.CreatePrivateDirectory(directory);
        return PrivateCacheFiles.GetSecret(directory);
    }

    private static SourceCompilationCache? Skip(TelemetrySpan? span, string reason)
    {
        span?.SetAttribute("cache.outcome", "disabled");
        span?.SetAttribute("cache.reason", reason);
        span?.Complete();
        return null;
    }

    private static byte[]? Key(string source, string file, int optimization)
    {
        // Standard modules are compiler assembly resources. The binder reads no external module tree.
        Span<Guid> modules = [typeof(Program).Module.ModuleVersionId, typeof(Compiler.Compiler).Module.ModuleVersionId,
            typeof(HirArtifact).Module.ModuleVersionId, typeof(LlvmSimplifyCfgPass).Module.ModuleVersionId,
            typeof(HpirArtifact).Module.ModuleVersionId];
        if (modules.Contains(Guid.Empty)) return null;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("msync-source-mso-v1"u8);
        hash.AppendData(MemoryMarshal.AsBytes(modules));
        Span<byte> size = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(size, optimization);
        hash.AppendData(size);
        Append(file);
        Append(Path.GetFullPath(file));
        Append(source);
        return hash.GetHashAndReset();

        void Append(string value)
        {
            Span<byte> length = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(length, value.Length);
            hash.AppendData(length);
            hash.AppendData(MemoryMarshal.AsBytes(value.AsSpan()));
        }
    }

    internal bool TryRead(bool check, TelemetrySession? telemetry, out HpirProgram? program)
    {
        program = null;
        using var span = telemetry?.Begin("compiler.source_cache.read");
        span?.SetAttribute("source.file", file);
        try
        {
            if (!File.Exists(entry)) return Miss(span, "empty-slot");
            PrivateCacheFiles.CreatePrivateDirectory(directory);
            using var input = PrivateCacheFiles.ReadFile(entry);
            long length = input.Length;
            if (length <= PrefixBytes + DigestBytes || length > MaxBytes) return Miss(span, "entry-size");
            Span<byte> prefix = stackalloc byte[PrefixBytes];
            input.ReadExactly(prefix);
            if (BinaryPrimitives.ReadUInt64LittleEndian(prefix) != route) return Miss(span, "slot-collision");
            if (!Prepare(span)) return Miss(span, "no-build-identity");
            if (!prefix[sizeof(ulong)..].SequenceEqual(key)) return Miss(span, "different-input");
            byte[] record = GC.AllocateUninitializedArray<byte>((int)length);
            prefix.CopyTo(record);
            input.ReadExactly(record.AsSpan(PrefixBytes));
            int end = record.Length - DigestBytes;
            Span<byte> digest = stackalloc byte[DigestBytes];
            HMACSHA256.HashData(secret!, record.AsSpan(0, end), digest);
            if (!CryptographicOperations.FixedTimeEquals(digest, record.AsSpan(end)))
                return Miss(span, "entry-authentication");
            if (!check)
            {
                using var payload = new MemoryStream(record, PrefixBytes, end - PrefixBytes, writable: false);
                var decoded = HpirArtifact.ReadTrusted(payload, span?.CompilerTrace);
                if (decoded.Stage != HpirStage.Relocatable) return Miss(span, "entry-stage");
                program = decoded;
                span?.SetMetric("hpir.functions", decoded.Functions.Count);
            }
            span?.SetAttribute("cache.use", check ? "successful-check" : "relocatable");
            span?.SetMetric("cache.entry_bytes", length);
            span?.SetAttribute("cache.outcome", "hit");
            span?.Complete();
            return true;
        }
        catch (FileNotFoundException) { return Miss(span, "empty-slot"); }
        catch (Exception error) when (Unavailable(error) || error is MsyncException)
        {
            span?.SetAttribute("cache.outcome", "read-failed");
            span?.Fail(error);
            return false;
        }
    }

    private static bool Miss(TelemetrySpan? span, string reason)
    {
        span?.SetAttribute("cache.outcome", "miss");
        span?.SetAttribute("cache.reason", reason);
        span?.Complete();
        return false;
    }

    internal void Store(HpirProgram program, TimeSpan compileCost, TelemetrySession? telemetry)
    {
        using var span = telemetry?.Begin("compiler.source_cache.store");
        span?.SetAttribute("source.file", file);
        try
        {
            span?.SetMetric("compile.duration_us", (long)compileCost.TotalMicroseconds);
            if (compileCost < TimeSpan.FromMilliseconds(20))
            {
                span?.SetAttribute("cache.outcome", "direct-compile-cheaper");
                span?.Complete();
                return;
            }
            if (!Prepare(span))
            {
                span?.SetAttribute("cache.outcome", "no-build-identity");
                span?.Complete();
                return;
            }
            using var buffer = new EntryBuffer();
            Span<byte> slot = stackalloc byte[sizeof(ulong)];
            BinaryPrimitives.WriteUInt64LittleEndian(slot, route);
            buffer.Write(slot);
            buffer.Write(key!);
            HpirArtifact.WriteProduced(program, buffer, span?.CompilerTrace);
            Span<byte> digest = stackalloc byte[DigestBytes];
            HMACSHA256.HashData(secret!, buffer.Written, digest);
            buffer.Write(digest);
            PrivateCacheFiles.WriteAtomically(entry, buffer.Written, true);
            span?.SetAttribute("cache.outcome", "stored");
            span?.SetMetric("cache.entry_bytes", buffer.Length);
            span?.Complete();
        }
        catch (EntryTooLargeException)
        {
            span?.SetAttribute("cache.outcome", "entry-too-large");
            span?.SetMetric("cache.max_entry_bytes", MaxBytes);
            span?.Complete();
        }
        catch (Exception error) when (Unavailable(error) || error is MsyncException)
        {
            span?.SetAttribute("cache.outcome", "write-failed");
            span?.Fail(error);
        }
    }

    private static bool Unavailable(Exception error) => PrivateCacheFiles.StorageFailure(error) || error is CryptographicException;

    private sealed class EntryTooLargeException : IOException;

    private sealed class EntryBuffer : Stream
    {
        private readonly MemoryStream data = new();
        internal ReadOnlySpan<byte> Written => data.GetBuffer().AsSpan(0, (int)data.Length);
        public override bool CanWrite => true;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override long Length => data.Length;
        public override long Position { get => data.Position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void WriteByte(byte value) { Reserve(1); data.WriteByte(value); }
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> buffer) { Reserve(buffer.Length); data.Write(buffer); }
        private void Reserve(int count)
        {
            if (count > MaxBytes - data.Length) throw new EntryTooLargeException();
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) data.Dispose();
            base.Dispose(disposing);
        }
    }
}
