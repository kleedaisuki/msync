using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Msync.Runtime.Hpir;

internal sealed partial class HpirLlvmObjectCache
{
    private static partial class Linux
    {
        private const int NoFollow = 0x20000, CloseOnExec = 0x80000, NonBlock = 0x800;
        private const int EmptyPath = 0x1000, TypeModeOwner = 0x000B, Regular = 0x8000;

        internal static FileStream OpenSecret(string path)
        {
            int fd = Open(path, NoFollow | CloseOnExec | NonBlock);
            if (fd < 0)
            {
                int error = Marshal.GetLastPInvokeError();
                if (error == 2) throw new FileNotFoundException("LLVM cache key not found.", path);
                throw IoError(path, error);
            }
            SafeFileHandle handle = new(fd, ownsHandle: true);
            try
            {
                if (Stat(handle, "", EmptyPath, TypeModeOwner, out LinuxStat entry) != 0)
                    throw IoError(path, Marshal.GetLastPInvokeError());
                if ((entry.Mask & TypeModeOwner) != TypeModeOwner || entry.Uid != User()
                    || (entry.Mode & 0xF000) != Regular || (entry.Mode & 0x3F) != 0)
                    throw new UnauthorizedAccessException($"LLVM cache key must be a private regular file owned by this user: '{path}'.");
                return new(handle, FileAccess.Read);
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }

        [StructLayout(LayoutKind.Explicit, Size = 256)]
        private struct LinuxStat
        {
            [FieldOffset(0)] internal uint Mask;
            [FieldOffset(20)] internal uint Uid;
            [FieldOffset(28)] internal ushort Mode;
        }

        private static IOException IoError(string path, int code)
            => new($"Could not open private LLVM cache key '{path}': {new Win32Exception(code).Message}");

        [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
        private static partial int Open(string path, int flags);

        [LibraryImport("libc", EntryPoint = "statx", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
        private static partial int Stat(SafeFileHandle directory, string path, int flags, uint mask, out LinuxStat data);

        [LibraryImport("libc", EntryPoint = "geteuid")]
        private static partial uint User();
    }
}
