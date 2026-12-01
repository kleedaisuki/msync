using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Msync.Cli;

internal static partial class NativeStartup
{
    internal static void ReleaseImage(TelemetrySession? telemetry)
    {
#if MSYNC_NATIVE_STARTUP
        if (RuntimeFeature.IsDynamicCodeSupported) return;
        bool measure = telemetry is { Level: >= TelemetryLevel.Phases };
        Release(measure ? 1 : 0, out ReleaseReceipt receipt);
        if (measure) telemetry!.RecordNativeStartupRelease(receipt);
#endif
    }

#if MSYNC_NATIVE_STARTUP
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Receipt(
        ulong ImageBytes, ulong BitmapWords, ulong PointerSites,
        ulong StreamCommands, ulong CopyNs, ulong RebaseNs,
        ulong MaterializeNs, ulong RelocationLanes);

    [LibraryImport("__Internal", EntryPoint = "msync_native_startup_receipt")]
    internal static partial void Read(out Receipt receipt);

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct ReleaseReceipt(ulong PageBytes, ulong DurationNs, int Error);

    [LibraryImport("__Internal", EntryPoint = "msync_native_startup_release")]
    private static partial void Release(int measure, out ReleaseReceipt receipt);
#endif
}
