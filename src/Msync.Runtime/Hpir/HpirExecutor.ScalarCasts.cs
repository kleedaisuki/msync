using System.Runtime.CompilerServices;
using Msync.Core;
using Msync.Core.Hpir;

namespace Msync.Runtime.Hpir;

internal static unsafe partial class HpirExecutor
{
    private const string BoolCastHelp = "Use Number or the text 'true' or 'false'; strings are not tested for nonemptiness.";
    private const string NumberCastHelp = "Use invariant numeric text, such as '12.5' or '1e3'.";

    private static void ParseScalarCast(HpirService service, nint source, byte* frame, int destination,
        HpirDiagnostics diagnostics, int function, int pc)
    {
        if (service == HpirService.ParseBool)
        {
            Write(frame, destination, ParseBoolean(source, diagnostics, function, pc));
            return;
        }
        using RuntimeTimelineScope? trace = diagnostics.BeginScalarParse(service, function, pc);
        try { ParseScalarCast(service, source, frame, destination, diagnostics, function, pc, trace); }
        catch (Exception error) when (trace is not null) { trace.Fail(error); throw; }
    }

    private static void ParseScalarCast(HpirService service, nint source, byte* frame, int destination,
        HpirDiagnostics diagnostics, int function, int pc, RuntimeTimelineScope? trace)
    {
        HpirPathValue path = Unsafe.ReadUnaligned<HpirPathValue>((void*)source);
        ReadOnlySpan<char> contents = HpirTextStorage.Read(path.NativeText);
        trace?.SetMetric("parse.utf16_units", contents.Length);
        if (service == HpirService.ParsePathF64)
        {
            NumberTextPath parse = ScalarNumberText.Parse(contents, out double result);
            trace?.SetAttribute("parse.path", parse == NumberTextPath.ShortInteger ? "short-integer" : "general");
            if (parse != NumberTextPath.Invalid)
            {
                Write(frame, destination, result);
                return;
            }
            throw ScalarCastFailure("Path", PathDisplay(path, contents), "Number", NumberCastHelp, diagnostics, function, pc);
        }
        if (bool.TryParse(contents, out bool boolean))
        {
            WriteBool(frame, destination, boolean);
            return;
        }
        throw ScalarCastFailure("Path", PathDisplay(path, contents), "Bool", BoolCastHelp, diagnostics, function, pc);
    }

    internal static byte ParseBoolean(nint source, HpirDiagnostics diagnostics, int function, int pc, HpirDiagnosticOrigin? origin = null)
    {
        using RuntimeTimelineScope? trace = diagnostics.BeginScalarParse(HpirService.ParseBool, function, pc, origin);
        try
        {
            if (source == 0)
                throw new MsyncException("Cannot cast Null 'null' to Bool. Handle Null first or admit Null in the target type.",
                    origin is { } remembered ? remembered.Source : diagnostics.Source(function, pc)) { DiagnosticCode = "E0300" };
            ReadOnlySpan<char> text = HpirTextStorage.Read(source);
            trace?.SetMetric("parse.utf16_units", text.Length);
            if (bool.TryParse(text, out bool result)) return result ? (byte)1 : (byte)0;
            throw ScalarCastFailure("String", text.ToString(), "Bool", BoolCastHelp, diagnostics, function, pc, origin);
        }
        catch (Exception error) when (trace is not null) { trace.Fail(error); throw; }
    }

    private static string PathDisplay(HpirPathValue value, ReadOnlySpan<char> native) =>
        value.Local ? native.ToString() : value.ToHost().ToString();

    private static MsyncException ScalarCastFailure(string source, string value, string target, string help,
        HpirDiagnostics diagnostics, int function, int pc, HpirDiagnosticOrigin? origin = null) =>
        new($"Cannot cast {source} '{value}' to {target}. {help}", origin is { } remembered ? remembered.Source : diagnostics.Source(function, pc))
        { DiagnosticCode = "E0300" };
}
