using System.Security.Cryptography;

namespace Msync.Runtime;

internal static partial class PrivateCacheFiles
{
    private const UnixFileMode PrivateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const int DigestBytes = 32;

    internal static string? DefaultDirectory(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return local.Length == 0 ? null : Path.Combine(local, "msync", name);
        }
        string? system = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        if (system is not null && Path.IsPathFullyQualified(system))
            return Path.Combine(system, "msync", name);
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return home.Length == 0 ? null : Path.Combine(home, ".cache", "msync", name);
    }

    internal static void CreatePrivateDirectory(string path)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path);
        else Directory.CreateDirectory(path, PrivateDirectory);
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 ||
            !OperatingSystem.IsWindows() && (File.GetUnixFileMode(path) & ~PrivateDirectory) != 0)
            throw new UnauthorizedAccessException($"local cache directory must be private and not a link: '{path}'.");
    }

    internal static byte[] GetSecret(string directory)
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
        if (file.Length != DigestBytes) throw new InvalidDataException("Invalid local cache key size.");
        var key = new byte[DigestBytes];
        file.ReadExactly(key);
        return key;
    }

    private static FileStream OpenSecret(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new UnauthorizedAccessException($"local cache key must not be a link: '{path}'.");
        return ReadFile(path);
    }

    internal static FileStream ReadFile(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

    internal static void WriteAtomically(string path, ReadOnlySpan<byte> data, bool replace)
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

    internal static bool StorageFailure(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException
        or NotSupportedException or ArgumentException or System.Security.SecurityException;
}
