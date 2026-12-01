using Msync.Core;
using Msync.Core.Hpir;

namespace Msync.Runtime.Hpir;

internal readonly record struct HpirDiagnosticOrigin(SourceSpan? Source, string Function, int Instruction);

internal sealed unsafe partial class HpirSessionState
{
    private Dictionary<HpirDiagnosticOrigin, int>? diagnosticOriginIds;
    private List<HpirDiagnosticOrigin>? diagnosticOrigins;

    internal int RememberOrigin(HpirProgram program, HpirDiagnostics diagnostics, int function, int instruction)
    {
        using RuntimeTimelineScope? trace = diagnostics.BeginSessionOrigin(function, instruction);
        try
        {
            var origin = new HpirDiagnosticOrigin(diagnostics.Source(function, instruction), program.Functions[function].Name, instruction);
            var ids = diagnosticOriginIds ??= [];
            if (ids.TryGetValue(origin, out int token))
            {
                trace?.SetAttribute("origin.cache", "hit");
                trace?.SetMetric("origin.token", token);
                trace?.SetMetric("origin.entries", ids.Count);
                return token;
            }
            var origins = diagnosticOrigins ??= [];
            token = checked(origins.Count + 1);
            origins.Add(origin);
            ids.Add(origin, token);
            trace?.SetAttribute("origin.cache", "insert");
            trace?.SetMetric("origin.token", token);
            trace?.SetMetric("origin.entries", ids.Count);
            return token;
        }
        catch (Exception error) when (trace is not null) { trace.Fail(error); throw; }
    }

    internal HpirDiagnosticOrigin? Origin(int token) => diagnosticOrigins is { } origins && (uint)(token - 1) < (uint)origins.Count
        ? origins[token - 1] : null;
}
