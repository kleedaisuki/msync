using System.Collections.Concurrent;
using Msync.Compiler;
using Msync.Core;
using Msync.Core.Hpir;
using Msync.Runtime;
using Msync.Runtime.Hpir;
using Msync.Runtime.Native;

internal static class HpirSessionInputPublicationChecks
{
    internal static void Run()
    {
        for (int optimization = 0; optimization <= 3; optimization++)
        {
            Check(optimization, "true", reassign: false);
            Check(optimization, null, reassign: false);
            Check(optimization, "input-alias", reassign: true);
        }
        CheckFailedPrefix();
        Console.WriteLine("Completed session input publication: gated owner completion, shared aliases, EOF, ready reassignment and failed prefix O0–O3 passed.");
    }

    private static void Check(int optimization, string? reply, bool reassign)
    {
        var records = new ConcurrentQueue<RuntimeTimelineRecord>();
        using var input = new GatedReader();
        using var output = new MarkerWriter();
        using var execution = new HpirExecutionSession(new(Output: output)
        {
            Input = input, Timeline = new(records.Enqueue, "input-publication")
        });
        var compiler = new CompilerSession("<input-publication>", optimization);
        string source = "let value? = $std::io::prompt($std::string::concat(\"DATA\", \"? \")); "
            + "let alias? = value; " + (reassign ? "value = \"ready\"; " : "")
            + "$std::io::println(\"after-store\");";
        HpirSessionSubmission image = compiler.CompilePhysical(source, sourceIdentity: "<repl:publication>");
        Require(image.Program.Imports.All(import => import.Service != HpirService.DemandText),
            "A guest declaration or alias must not demand input.");
        Task<HpirSessionValue> run = Task.Run(() => execution.Execute(image));
        try
        {
            Task first = Task.WhenAny(output.Marker.Task, run).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            if (first == run) { _ = run.GetAwaiter().GetResult(); throw new Exception("Input execution returned before the later guest effect."); }
            Require(!run.IsCompleted && !input.Line.Task.IsCompleted,
                "A later guest effect runs while input is pending, then the owner holds terminal handoff.");
            Require(!records.Any(record => record.Name == "hpir.future.text_demand" || record.Name == "hpir.scalar.parse"),
                "Neither the guest store nor handoff demands a dependent scalar.");
        }
        finally { input.Line.TrySetResult(reply); }
        Require(run.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult().Kind == TypeKind.Null,
            "The declaration retains its Null result.");
        Require(input.Calls == 1 && output.ToString() == "DATA? after-store\n", "Input or output was replayed.");
        var slots = image.CellRelocations.Values.Where(cell => cell.Kind == (TypeKind.String | TypeKind.Null))
            .Select(cell => cell.Slot).Distinct().ToArray();
        Require(slots.Length == 2, "The fixture publishes the value and one independent alias slot.");
        HpirSessionValue?[] observations = slots.Select(slot => execution.ObserveBinding(slot)).ToArray();
        Require(observations.All(value => value is { RequiresDemand: false }),
            "Owner-completed input has ordinary ready storage before compiler acceptance.");
        if (reassign)
            Require(observations.Any(value => value?.Text == "ready") && observations.Any(value => value?.Text == reply),
                "Input publication must not clobber a later ready slot reassignment.");
        else
            Require(observations.All(value => reply is null ? value?.Kind == TypeKind.Null : value?.Text == reply),
                "Aliases share the completed input result including EOF.");
        Require(!records.Any(record => record.Name == "hpir.future.text_demand" || record.Name == "hpir.scalar.parse"),
            "Owner publication must not perform an eager language demand or scalar parse.");
        RuntimeTimelineRecord[] published = records.Where(record => record.Name == "hpir.session.input_publish").ToArray();
        Require(published.Count(record => record.Attributes.GetValueOrDefault("input.publication") is "completed_text" or "completed_null") == 1,
            "Aliases materialize the one input completion only once.");
        if (!reassign)
            Require(published.Count(record => record.Attributes.GetValueOrDefault("input.publication") == "reuse_ready") == 1,
                "The second alias reuses the same already-updated completion and actual text pointer.");
        compiler.AcceptPhysicalSubmission(execution.ObserveBinding);
        string next = reassign ? "if alias is null { \"bad\" } else { alias }"
            : reply is null ? "if value is null { \"eof\" } else { \"bad\" }"
            : "if value is null { false } else { value as Bool }";
        HpirSessionSubmission observed = compiler.CompilePhysical(next, sourceIdentity: "<repl:after-publication>");
        HpirSessionValue result = execution.Execute(observed);
        Require(reassign ? result.Text == reply : reply is null ? result.Text == "eof" : result.Kind == TypeKind.Bool && result.Boolean,
            "Later submissions use the original ready String/Bool/nullable ABI.");
        compiler.AcceptPhysicalSubmission(execution.ObserveBinding);
    }

    private static void CheckFailedPrefix()
    {
        using var input = new GatedReader();
        input.Line.SetResult("ready-prefix");
        using var execution = new HpirExecutionSession(new() { Input = input });
        var compiler = new CompilerSession("<input-failed-prefix>", 2);
        HpirSessionSubmission image = compiler.CompilePhysical("let value? = $std::io::read_line(); let fail = \"not-a-number\" as Number;",
            sourceIdentity: "<repl:input-prefix>");
        try { _ = execution.Execute(image); throw new Exception("The later scalar failure disappeared."); }
        catch (MsyncException error) when (error.DiagnosticCode == "E0300" && error.Span?.Source == "<repl:input-prefix>"
            && error.Message.Contains("not-a-number", StringComparison.Ordinal)) { }
        int slot = image.CellRelocations.Values.Single(cell => cell.Kind == (TypeKind.String | TypeKind.Null)).Slot;
        Require(execution.ObserveBinding(slot) is { Text: "ready-prefix", RequiresDemand: false },
            "The failure path publishes the initialized ready input prefix without masking its primary cause.");
        compiler.ReconcilePhysicalSubmission(execution.IsInitialized, execution.ObserveFailedBinding);
        Require(execution.Execute(compiler.CompilePhysical("if value is null { \"bad\" } else { value }")).Text == "ready-prefix",
            "The same session can use the accepted prefix after the unrelated failure.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private sealed class GatedReader : TextReader, IAsyncLineInput
    {
        internal readonly TaskCompletionSource<string?> Line = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Calls;
        public override ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            Calls++;
            return new(Line.Task.WaitAsync(cancellationToken));
        }
    }

    private sealed class MarkerWriter : StringWriter
    {
        internal readonly TaskCompletionSource Marker = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal MarkerWriter() => NewLine = "\n";
        public override Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
        {
            Task write = base.WriteLineAsync(buffer, cancellationToken);
            if (buffer.Span.SequenceEqual("after-store")) Marker.TrySetResult();
            return write;
        }
    }
}
