using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Msync.Core.Hpir;

namespace Msync.Runtime.Hpir;

internal sealed partial class HpirLlvmObjectCache(string directory, byte[] secret, byte[] identity,
    HpirLlvmHash? hash = null)
{
    internal const int MaxBytes = 8 * 1024 * 1024;
    private const int Slots = 128, DigestBytes = 32;
    private const int PrefixBytes = 8 + DigestBytes, HeaderBytes = PrefixBytes + sizeof(int);
    private const UnixFileMode PrivateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private static ReadOnlySpan<byte> Magic => "MSORC\0\x01\0"u8;

    internal static HpirLlvmObjectCache? Open(HpirProgram program, HpirLlvmJit jit, bool observe,
        RuntimeTimeline? timeline)
    {
        using RuntimeTimelineScope? trace = timeline?.Begin("hpir.llvm.cache.open");
        try
        {
            string? configured = Environment.GetEnvironmentVariable("MSYNC_JIT_CACHE");
            if (string.Equals(configured, "off", StringComparison.OrdinalIgnoreCase))
                return Disabled(trace, "configured-off");
            Guid runtime = typeof(HpirMachineImage).Module.ModuleVersionId;
            Guid core = typeof(HpirProgram).Module.ModuleVersionId;
            if (runtime == Guid.Empty || core == Guid.Empty) return Disabled(trace, "build-identity-unavailable");
            string? directory = string.IsNullOrWhiteSpace(configured) ? DefaultDirectory() : Path.GetFullPath(configured);
            if (directory is null) return Disabled(trace, "no-user-cache-directory");
            CreatePrivateDirectory(directory);
            byte[] secret = GetSecret(directory);
            byte[] identity = Identify(program, jit, observe, runtime, core, timeline, out bool nativeHash);
            trace?.SetAttribute("cache.outcome", "available");
            trace?.SetAttribute("cache.directory", directory);
            trace?.SetMetric("cache.slots", Slots);
            trace?.SetMetric("cache.max_entry_bytes", MaxBytes);
            return new(directory, secret, identity, nativeHash ? jit.Hash : null);
        }
        catch (Exception failure) when (StorageFailure(failure))
        {
            trace?.Fail(failure);
            return Disabled(trace, "store-unavailable");
        }
    }

    private static HpirLlvmObjectCache? Disabled(RuntimeTimelineScope? trace, string reason)
    {
        trace?.SetAttribute("cache.outcome", "disabled");
        trace?.SetAttribute("cache.reason", reason);
        return null;
    }

    internal byte[] Key(int first, int count, RuntimeTimeline? timeline = null)
    {
        using RuntimeTimelineScope? trace = timeline?.Begin("hpir.llvm.cache.key");
        Span<byte> data = stackalloc byte[DigestBytes + 2 * sizeof(int)];
        identity.AsSpan().CopyTo(data);
        BinaryPrimitives.WriteInt32LittleEndian(data[DigestBytes..], first);
        BinaryPrimitives.WriteInt32LittleEndian(data[(DigestBytes + sizeof(int))..], count);
        byte[] result = new byte[DigestBytes];
        bool native = hash?.TryHash(data, result) == true;
        if (!native) SHA256.HashData(data, result);
        trace?.SetAttribute("cache.digest.backend", native ? HpirLlvmHash.Name : "platform-sha256");
        trace?.SetAttribute("cache.digest.reason", native ? "bounded-native-input"
            : hash is null ? "identity-selected-platform" : "bridge-declined");
        trace?.SetMetric("input.bytes", data.Length);
        return result;
    }

    internal byte[][]? Read(ReadOnlySpan<byte> key, RuntimeTimeline? timeline)
    {
        using RuntimeTimelineScope? trace = timeline?.Begin("hpir.llvm.cache.read");
        trace?.SetMetric("cache.slot", Slot(key));
        try
        {
            using FileStream file = ReadFile(EntryPath(key));
            long size = file.Length;
            if (size < HeaderBytes + DigestBytes + sizeof(int) + 1 || size > MaxBytes)
                return Miss(trace, "entry-size");
            Span<byte> prefix = stackalloc byte[PrefixBytes];
            file.ReadExactly(prefix);
            if (!prefix[..Magic.Length].SequenceEqual(Magic)) return Miss(trace, "entry-format");
            if (!prefix[Magic.Length..].SequenceEqual(key)) return Miss(trace, "different-key");
            byte[] record = GC.AllocateUninitializedArray<byte>((int)size);
            prefix.CopyTo(record);
            file.ReadExactly(record.AsSpan(PrefixBytes));
            Span<byte> tag = stackalloc byte[DigestBytes];
            Authenticate(record.AsSpan(..^DigestBytes), tag, timeline);
            if (!CryptographicOperations.FixedTimeEquals(tag, record.AsSpan(^DigestBytes)))
                return Miss(trace, "entry-authentication");
            byte[][]? objects = Decode(record.AsSpan(PrefixBytes, record.Length - PrefixBytes - DigestBytes));
            if (objects is null) return Miss(trace, "object-layout");
            trace?.SetAttribute("cache.outcome", "hit");
            trace?.SetMetric("cache.entry_bytes", size);
            trace?.SetMetric("cache.objects", objects.Length);
            return objects;
        }
        catch (Exception failure) when (failure is FileNotFoundException or DirectoryNotFoundException)
        {
            return Miss(trace, "empty-slot");
        }
        catch (Exception failure) when (StorageFailure(failure))
        {
            trace?.Fail(failure);
            return Miss(trace, "read-failed");
        }
    }

    private static byte[][]? Miss(RuntimeTimelineScope? trace, string reason)
    {
        trace?.SetAttribute("cache.outcome", "miss");
        trace?.SetAttribute("cache.reason", reason);
        return null;
    }

    internal void Write(ReadOnlySpan<byte> key, byte[][] objects, RuntimeTimeline? timeline)
    {
        using RuntimeTimelineScope? trace = timeline?.Begin("hpir.llvm.cache.write");
        trace?.SetMetric("cache.slot", Slot(key));
        if (objects.Length == 0)
        {
            trace?.SetAttribute("cache.outcome", "no-object");
            return;
        }
        long length = HeaderBytes + DigestBytes + (long)sizeof(int) * objects.Length;
        foreach (byte[] part in objects) length += part.Length;
        if (length > MaxBytes)
        {
            trace?.SetAttribute("cache.outcome", "entry-too-large");
            trace?.SetMetric("cache.entry_bytes", length);
            return;
        }
        byte[] record = GC.AllocateUninitializedArray<byte>((int)length);
        Magic.CopyTo(record);
        key.CopyTo(record.AsSpan(Magic.Length));
        BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(PrefixBytes), objects.Length);
        int at = HeaderBytes;
        foreach (byte[] part in objects)
        {
            BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(at), part.Length);
            at += sizeof(int);
            part.AsSpan().CopyTo(record.AsSpan(at));
            at += part.Length;
        }
        Authenticate(record.AsSpan(0, at), record.AsSpan(at), timeline);
        try
        {
            WriteAtomically(EntryPath(key), record, replace: true);
            trace?.SetAttribute("cache.outcome", "stored");
            trace?.SetMetric("cache.entry_bytes", length);
            trace?.SetMetric("cache.objects", objects.Length);
        }
        catch (Exception failure) when (StorageFailure(failure))
        {
            trace?.Fail(failure);
            trace?.SetAttribute("cache.outcome", "write-failed");
        }
    }

    private void Authenticate(ReadOnlySpan<byte> data, Span<byte> destination, RuntimeTimeline? timeline)
    {
        using RuntimeTimelineScope? trace = timeline?.Begin("hpir.llvm.cache.authenticate");
        bool native = hash is not null && data.Length <= HpirLlvmHash.MaximumBytes
            && hash.TryAuthenticate(secret, data, destination);
        if (!native) HMACSHA256.HashData(secret, data, destination);
        trace?.SetAttribute("cache.digest.backend", native ? HpirLlvmHash.Name : "platform-sha256");
        trace?.SetAttribute("cache.digest.reason", native ? "bounded-native-input"
            : hash is null ? "identity-selected-platform"
            : data.Length > HpirLlvmHash.MaximumBytes ? "message-size" : "bridge-declined");
        trace?.SetAttribute("algorithm", "hmac-sha256");
        trace?.SetMetric("input.bytes", data.Length);
        trace?.SetMetric("native.max_bytes", HpirLlvmHash.MaximumBytes);
    }

    private static byte[][]? Decode(ReadOnlySpan<byte> data)
    {
        int count = BinaryPrimitives.ReadInt32LittleEndian(data);
        data = data[sizeof(int)..];
        if (count < 1 || count > data.Length / (sizeof(int) + 1)) return null;
        var result = new byte[count][];
        for (int i = 0; i < count; i++)
        {
            if (data.Length < sizeof(int)) return null;
            int size = BinaryPrimitives.ReadInt32LittleEndian(data);
            data = data[sizeof(int)..];
            if (size < 1 || size > data.Length) return null;
            result[i] = data[..size].ToArray();
            data = data[size..];
        }
        return data.IsEmpty ? result : null;
    }

    private static string? DefaultDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return local.Length == 0 ? null : Path.Combine(local, "msync", "llvm-cache");
        }
        string? system = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        if (system is not null && Path.IsPathFullyQualified(system))
            return Path.Combine(system, "msync", "llvm-cache");
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return home.Length == 0 ? null : Path.Combine(home, ".cache", "msync", "llvm-cache");
    }

    private static void CreatePrivateDirectory(string path)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path);
        else Directory.CreateDirectory(path, PrivateDirectory);
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 ||
            !OperatingSystem.IsWindows() && (File.GetUnixFileMode(path) & ~PrivateDirectory) != 0)
            throw new UnauthorizedAccessException($"LLVM cache directory must be private and not a link: '{path}'.");
    }

    private static byte[] GetSecret(string directory)
    {
        string path = Path.Combine(directory, "local-key");
        try { return ReadSecret(path); }
        catch (FileNotFoundException)
        {
            byte[] key = RandomNumberGenerator.GetBytes(DigestBytes);
            try
            {
                WriteAtomically(path, key, replace: false);
                return key;
            }
            catch (IOException) when (File.Exists(path)) { return ReadSecret(path); }
        }
    }

    private static byte[] ReadSecret(string path)
    {
        using FileStream file = OperatingSystem.IsLinux() ? Linux.OpenSecret(path) : OpenSecret(path);
        if (file.Length != DigestBytes) throw new InvalidDataException("Invalid LLVM cache key size.");
        var key = new byte[DigestBytes];
        file.ReadExactly(key);
        return key;
    }

    private static FileStream OpenSecret(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new UnauthorizedAccessException($"LLVM cache key must not be a link: '{path}'.");
        return ReadFile(path);
    }

    private static FileStream ReadFile(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

    private static void WriteAtomically(string path, ReadOnlySpan<byte> data, bool replace)
    {
        string temporary = path + "." + Path.GetRandomFileName();
        FileStreamOptions options = new() { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = PrivateFile;
        bool owned = false;
        try
        {
            using (var file = new FileStream(temporary, options))
            {
                owned = true;
                file.Write(data);
            }
            File.Move(temporary, path, overwrite: replace);
            owned = false;
        }
        finally
        {
            if (owned)
            {
                try { File.Delete(temporary); }
                catch (Exception failure) when (StorageFailure(failure)) { }
            }
        }
    }

    private static bool StorageFailure(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException
        or NotSupportedException or ArgumentException or System.Security.SecurityException;

    private static byte[] Identify(HpirProgram program, HpirLlvmJit jit, bool observe, Guid runtime, Guid core,
        RuntimeTimeline? timeline, out bool nativeHash)
    {
        using RuntimeTimelineScope? trace = timeline?.Begin("hpir.llvm.cache.identity");
        trace?.SetAttribute("object.recipe", jit.ObjectRecipe);
        using var content = new DigestStream(jit.Hash);
        using var buffer = new BufferedStream(content, 32 * 1024);
        using var writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true);
        writer.Write(Magic);
        Span<byte> id = stackalloc byte[16];
        runtime.TryWriteBytes(id);
        writer.Write(id);
        core.TryWriteBytes(id);
        writer.Write(id);
        writer.Write(jit.Version);
        writer.Write(jit.Triple);
        writer.Write(jit.DataLayout);
        writer.Write(jit.Cpu);
        writer.Write(jit.Features);
        writer.Write(HpirLlvmJit.Pipeline);
        writer.Write(HpirLlvmJit.CodegenOptimization);
        writer.Write(jit.ObjectRecipe);
        writer.Write(observe);
        HpirArtifact.WriteExecutionIdentity(program, buffer);
        buffer.Flush();
        trace?.SetMetric("cache.identity_bytes", content.Length);
        trace?.SetMetric("hpir.functions", program.Functions.Count);
        trace?.SetAttribute("profile.counters", observe ? "enabled" : "off");
        byte[] result = content.Finish();
        nativeHash = content.UsesNative;
        trace?.SetAttribute("cache.digest.backend", nativeHash ? HpirLlvmHash.Name : "platform-sha256");
        trace?.SetAttribute("cache.digest.reason", content.Reason);
        trace?.SetMetric("native.max_bytes", HpirLlvmHash.MaximumBytes);
        return result;
    }

    private string EntryPath(ReadOnlySpan<byte> key) => Path.Combine(directory, $"object-{Slot(key):x2}");
    private static int Slot(ReadOnlySpan<byte> key) => key[0] & (Slots - 1);

    private sealed class DigestStream(HpirLlvmHash? native) : Stream
    {
        private IncrementalHash? hash = native is null ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
        private byte[]? pending = native is null ? null : ArrayPool<byte>.Shared.Rent(HpirLlvmHash.MaximumBytes);
        private int buffered;
        private long bytes;
        internal bool UsesNative => hash is null;
        internal string Reason { get; private set; } = native is null ? "platform-provider" : "bounded-native-input";
        internal byte[] Finish()
        {
            if (hash is not null) return hash.GetHashAndReset();
            byte[] result = new byte[DigestBytes];
            if (native!.TryHash(pending.AsSpan(0, buffered), result)) return result;
            UsePlatform("bridge-declined");
            return hash!.GetHashAndReset();
        }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => bytes;
        public override long Position { get => bytes; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (hash is null && buffer.Length <= HpirLlvmHash.MaximumBytes - buffered)
            {
                buffer.CopyTo(pending.AsSpan(buffered));
                buffered += buffer.Length;
            }
            else
            {
                if (hash is null) UsePlatform("message-size");
                hash!.AppendData(buffer);
            }
            bytes += buffer.Length;
        }
        private void UsePlatform(string reason)
        {
            Reason = reason;
            hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(pending.AsSpan(0, buffered));
            ReturnBuffer();
        }
        private void ReturnBuffer()
        {
            if (pending is null) return;
            ArrayPool<byte>.Shared.Return(pending);
            pending = null;
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                hash?.Dispose();
                ReturnBuffer();
            }
            base.Dispose(disposing);
        }
    }
}
