using Msync.Core;
using Msync.Core.Hpir;
using Msync.Runtime;
using Msync.Runtime.Hpir;

internal static unsafe class HpirSessionOriginTableChecks
{
    private static readonly SourceSpan producer = new("<repl:origin-before>", 33, 12);
    private static readonly SourceSpan consumer = new("<repl:origin-after>", 5, 6);

    internal static void Run()
    {
        HpirLayout[] layouts = [new(2, 2, []), HpirTextInputImports.Completion(),
            HpirTextInputImports.NumberProjection(), HpirTextInputImports.BoolProjection()];
        var old = new HpirProgram([Body("older-entry", []), Body("original-parser", [new(0, producer)])], 0) { Layouts = layouts, TextLayout = 0 };
        var current = new HpirProgram([Body("executing-consumer", [new(0, consumer)])], 0) { Layouts = layouts, TextLayout = 0 };
        var events = new List<RuntimeTimelineRecord>();
        var timeline = new RuntimeTimeline(events.Add, "origin-test");
        var originalDiagnostics = new HpirDiagnostics(old, null, timeline);
        var currentDiagnostics = new HpirDiagnostics(current, null, timeline);
        using var state = new HpirSessionState(null);
        using var heap = new HpirHeap(layouts);
        Require(heap.RememberOrigin(old, originalDiagnostics, 1, 0) == 0 && events.Count == 0,
            "Standalone capture returns before any table, source, or telemetry work.");
        heap.AdoptSessionLayouts(layouts, state);
        int token = heap.RememberOrigin(old, originalDiagnostics, 1, 0);
        Require(token > 0 && heap.RememberOrigin(old, originalDiagnostics, 1, 0) == token,
            "The session interns an immutable producer record rather than a per-cell address.");
        Require(events.Count(record => record.Name == "hpir.session.diagnostic_origin" && record.Attributes["origin.cache"] == "insert") == 1
            && events.Count(record => record.Name == "hpir.session.diagnostic_origin" && record.Attributes["origin.cache"] == "hit") == 1,
            "Origin capture records actual interning outcomes.");
        var frame = new HpirStack.Frame { Function = 0 };
        var context = new HpirTextDemandContext(current, heap, &frame, 0, currentDiagnostics, null);
        nint text = heap.Allocate(1).Address;
        *(HpirTextCompletion*)text = new(0);
        nint number = heap.Allocate(2).Address, boolean = heap.Allocate(3).Address;
        HpirFuture.PublishTextNumber(number, text, 1, 0, token);
        HpirFuture.PublishTextBool(boolean, text, 1, 0, token);
        try { _ = HpirFuture.Demand<double>(number, null, default, default, context); throw new Exception("Null Number projection became ready."); }
        catch (MsyncException error) when (error.Span == producer && error.DiagnosticCode == "E0300"
            && error.Message == "Cannot cast Null to Number. Handle Null first.") { }
        try { _ = HpirFuture.Demand<byte>(boolean, null, default, default, context); throw new Exception("Null Bool projection became ready."); }
        catch (MsyncException error) when (error.Span == producer && error.DiagnosticCode == "E0300"
            && error.Message == "Cannot cast Null 'null' to Bool. Handle Null first or admit Null in the target type.") { }
        Require(events.Where(record => record.Name == "hpir.scalar.parse").All(record =>
            record.Attributes["source.file"] == producer.Source && record.Attributes["parse.origin.function"] == "original-parser"
            && record.Attributes["function.name"] == "executing-consumer"),
            "The original source/function and actual consumer stay distinct even when the old function index no longer exists.");
        var unknown = new HpirProgram([Body("unknown-parser", [])], 0) { Layouts = layouts, TextLayout = 0 };
        int unknownToken = heap.RememberOrigin(unknown, new(unknown, null, timeline), 0, 0);
        nint unknownBool = heap.Allocate(3).Address;
        HpirFuture.PublishTextBool(unknownBool, text, 0, 0, unknownToken);
        try { _ = HpirFuture.Demand<byte>(unknownBool, null, default, default, context); throw new Exception("Unknown-origin Null Bool projection became ready."); }
        catch (MsyncException error) when (error.Span is null && error.DiagnosticCode == "E0300") { }
        RuntimeTimelineRecord last = events.Last(record => record.Name == "hpir.scalar.parse");
        Require(!last.Attributes.ContainsKey("source.file") && last.Attributes["parse.origin.function"] == "unknown-parser"
            && last.Attributes["function.name"] == "executing-consumer",
            "An unknown original source is not silently replaced by the later consumer's source.");
        Console.WriteLine("Session diagnostic origins: positive interning, standalone no-op, removed producer index, Null hints and unknown-source ownership passed.");
    }

    private static HpirFunction Body(string name, HpirSource[] sources) =>
        new(name, 0, HpirWidth.Void, [], [new(HpirOp.Return)], [], sources);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
