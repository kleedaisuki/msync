using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Msync.Core;
using Msync.Core.Hpir;

namespace Msync.Runtime.Hpir;

internal sealed unsafe partial class HpirLlvmJit
{
    private readonly IReadOnlyList<HpirFunction>? functions;
    private string? materializeSpan;
    private RuntimeTimeline? nativeTimeline;
    private string? nativeCompileSpan;
    private Exception? nativeFailure;
    private SourceSpan? nativeOrigin;
    private string? nativeTelemetryFailure;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePhase
    {
        internal ulong Started, Duration, Instructions, Queue, ObjectBytes;
        internal uint Kind, Partition, Functions, Workers, Status;
        internal nint First, Last, Reason;
    }

    private SourceSpan? ReplayNativePhases(RuntimeTimeline? timeline, string? parent, Exception? failure)
    {
        if (api.ReadOrcTelemetry == null) return null;
        nativeTimeline = timeline;
        nativeCompileSpan = parent;
        nativeFailure = failure;
        nativeOrigin = null;
        nativeTelemetryFailure = null;
        try
        {
            api.ReadOrcTelemetry(jit, &ReadNativePhase, GCHandle.ToIntPtr(errorHandle));
            if (nativeTelemetryFailure is { } detail && timeline is not null)
            {
                using RuntimeTimelineScope report = timeline.Begin("hpir.llvm.native_telemetry");
                report.SetAttribute("failure.cause", detail);
                report.Fail(new MsyncException(detail) { DiagnosticCode = "E0402" });
            }
            return nativeOrigin;
        }
        finally
        {
            nativeTimeline = null;
            nativeCompileSpan = null;
            nativeFailure = null;
            nativeOrigin = null;
            nativeTelemetryFailure = null;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ReadNativePhase(nint state, NativePhase* phase)
    {
        var owner = (HpirLlvmJit)GCHandle.FromIntPtr(state).Target!;
        try { owner.RecordNativePhase(*phase); }
        catch (Exception failure) { owner.nativeTelemetryFailure ??= failure.Message; }
    }

    private void RecordNativePhase(NativePhase phase)
    {
        if (nativeTimeline is null && phase.Status == 0) return;
        string first = Text(phase.First), last = Text(phase.Last);
        HpirFunction? function = NativeFunction(first);
        SourceSpan? source = function is { Sources.Count: > 0 } ? function.Sources[0].Source : null;
        if (phase.Status == 1 && first == last && source is not null) nativeOrigin ??= source;
        if (nativeTimeline is not { } timeline || nativeCompileSpan is not { } compileSpan) return;
        string reason = Text(phase.Reason);
        string name = phase.Kind switch
        {
            1 => "hpir.llvm.partition.decision",
            2 => "hpir.llvm.partition.extract",
            3 => "hpir.llvm.partition.codegen",
            4 => "hpir.llvm.executor.task",
            5 => "hpir.llvm.partition.ready",
            _ => "hpir.llvm.native.phase"
        };
        Dictionary<string, string> attributes = new(StringComparer.Ordinal)
        {
            ["backend"] = "llvm.orc",
            ["object.recipe"] = ObjectRecipe,
            ["partition.id"] = phase.Partition.ToString(CultureInfo.InvariantCulture),
            ["function.first_symbol"] = first,
            ["function.last_symbol"] = last,
            ["native.phase.reason"] = reason,
            ["function.first_name"] = function?.Name ?? first
        };
        Dictionary<string, ulong> metrics = new(StringComparer.Ordinal)
        {
            ["functions"] = phase.Functions,
            ["llvm.optimized_instructions"] = phase.Instructions,
            ["executor.workers"] = phase.Workers,
            ["executor.queue_ns"] = phase.Queue,
            ["object.bytes"] = phase.ObjectBytes
        };
        if (source is { } span)
        {
            attributes["source.file"] = span.Source;
            attributes["source.context"] = "function";
            metrics["source.offset"] = (ulong)span.Start;
            metrics["source.length"] = (ulong)span.Length;
        }
        if (NativeFunction(last) is { Sources.Count: > 0 } final)
        {
            SourceSpan end = final.Sources[0].Source;
            attributes["source.last_file"] = end.Source;
            metrics["source.last_offset"] = (ulong)end.Start;
            metrics["source.last_length"] = (ulong)end.Length;
        }
        Exception? error = phase.Status switch
        {
            1 => nativeFailure ?? new MsyncException(reason) { DiagnosticCode = "E0402" },
            2 => nativeFailure ?? new OperationCanceledException(reason),
            _ => null
        };
        string outcome = phase.Status switch { 1 => "error", 2 => "cancelled", _ => "ok" };
        string parent = phase.Kind == 1 ? compileSpan : materializeSpan ?? compileSpan;
        timeline.RecordInterval(name, parent, (long)phase.Started, (long)phase.Duration, outcome, attributes, metrics, error);
    }

    private HpirFunction? NativeFunction(string symbol)
    {
        const string prefix = "hpir_function_";
        if (functions is null || !symbol.StartsWith(prefix, StringComparison.Ordinal)) return null;
        return int.TryParse(symbol.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int id)
            && (uint)id < (uint)functions.Count ? functions[id] : null;
    }
}
