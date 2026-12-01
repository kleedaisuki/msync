using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Msync.Runtime.Hpir;

internal sealed unsafe class HpirLlvmHash
{
    // LLVM avoids a second provider's cold initialization; larger messages
    // benefit from the platform provider's faster steady-state compression.
    internal const int MaximumBytes = 256 * 1024;
    internal const string Name = "llvm-sha256-v1";
    private readonly delegate* unmanaged[Cdecl]<nint> create;
    private readonly delegate* unmanaged[Cdecl]<nint, byte*, nuint, int> update;
    private readonly delegate* unmanaged[Cdecl]<nint, byte*, void> finish;
    private readonly delegate* unmanaged[Cdecl]<nint, void> dispose;

    private HpirLlvmHash(nint create, nint update, nint finish, nint dispose)
    {
        this.create = (delegate* unmanaged[Cdecl]<nint>)create;
        this.update = (delegate* unmanaged[Cdecl]<nint, byte*, nuint, int>)update;
        this.finish = (delegate* unmanaged[Cdecl]<nint, byte*, void>)finish;
        this.dispose = (delegate* unmanaged[Cdecl]<nint, void>)dispose;
    }

    internal static HpirLlvmHash? Load(nint library)
    {
        if (!OperatingSystem.IsLinux()) return null;
        if (!NativeLibrary.TryGetExport(library, "LLVMMsyncSHA256V1Create", out nint create)
            || !NativeLibrary.TryGetExport(library, "LLVMMsyncSHA256V1Update", out nint update)
            || !NativeLibrary.TryGetExport(library, "LLVMMsyncSHA256V1Finish", out nint finish)
            || !NativeLibrary.TryGetExport(library, "LLVMMsyncSHA256V1Dispose", out nint dispose)) return null;
        return new(create, update, finish, dispose);
    }

    internal bool TryHash(ReadOnlySpan<byte> data, Span<byte> destination)
        => TryHash([], data, destination);

    private bool TryHash(ReadOnlySpan<byte> prefix, ReadOnlySpan<byte> data, Span<byte> destination)
    {
        nint context = create();
        if (context == 0) return false;
        try
        {
            if (!Update(context, prefix) || !Update(context, data)) return false;
            fixed (byte* output = destination) finish(context, output);
            return true;
        }
        finally { dispose(context); }
    }

    private bool Update(nint context, ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) return true;
        fixed (byte* input = data) return update(context, input, (nuint)data.Length) == 0;
    }

    internal bool TryAuthenticate(ReadOnlySpan<byte> key, ReadOnlySpan<byte> data, Span<byte> destination)
    {
        Span<byte> pad = stackalloc byte[64];
        Span<byte> inner = stackalloc byte[32];
        pad.Clear();
        try
        {
            if (key.Length <= pad.Length) key.CopyTo(pad);
            else if (!TryHash(key, pad)) return false;
            for (int i = 0; i < pad.Length; i++) pad[i] ^= 0x36;
            if (!TryHash(pad, data, inner)) return false;
            for (int i = 0; i < pad.Length; i++) pad[i] ^= 0x36 ^ 0x5c;
            return TryHash(pad, inner, destination);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pad);
            CryptographicOperations.ZeroMemory(inner);
        }
    }
}
