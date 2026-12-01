using System.Collections.Concurrent;
using Msync.Compiler;
using Msync.Core;
using Msync.Core.Hpir;
using Msync.Runtime;
using Msync.Runtime.Hpir;
using Msync.Runtime.Native;

internal static class HpirSessionInputChecks
{
    internal static void Run()
    {
        for (int optimization = 0; optimization <= 3; optimization++)
        {
            Check(optimization, "实际输入🙂\ttext");
            Check(optimization, null);
        }
        FullInput();
        ScalarInput("Number", "42", 42);
        ScalarInput("Bool", "false", 0);
        Console.WriteLine("Session named input: undemanded nullable publication, terminal handoff, typed observation and EOF O0–O3 passed.");
    }

    private static void Check(int optimization, string? reply)
    {
        var records = new ConcurrentQueue<RuntimeTimelineRecord>();
        using var reader = new GatedReader();
        using var output = new MarkerWriter();
        using var execution = new HpirExecutionSession(new(Output: output)
        {
            Input = reader, Timeline = new(records.Enqueue, "session-input")
        });
        var compiler = new CompilerSession("<session-input>", optimization);
        var image = compiler.CompilePhysical("""
            fn pass(text: String?) -> String? { text };
            let value? = $std::io::prompt($std::string::concat("DATA", "? "));
            let forwarded? = pass(value);
            $std::io::println("after-store");
            """, sourceIdentity: "<repl:input>");
        if (image.Program.Imports.Any(import => import.Service == HpirService.DemandText))
            throw new Exception("A named input declaration introduced eager Text demand.");
        Task<HpirSessionValue> run = Task.Run(() => execution.Execute(image));
        try
        {
            Task.WhenAny(output.Marker.Task, run).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            if (!output.Marker.Task.IsCompleted) { _ = run.GetAwaiter().GetResult(); throw new Exception("Guest store waited before its later effect."); }
            if (run.IsCompleted || reader.Line.Task.IsCompleted) throw new Exception("Input handoff did not wait for pending host completion.");
        }
        finally { reader.Line.TrySetResult(reply); }
        if (run.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult().Kind != TypeKind.Null)
            throw new Exception("The declaration changed its Null result.");
        if (reader.Calls != 1 || output.ToString() != "DATA? after-store\n")
            throw new Exception("The named wrapper replayed input/output or reordered publication.");
        var cells = image.CellRelocations.Values.Where(cell => cell.Kind == (TypeKind.String | TypeKind.Null)).DistinctBy(cell => cell.Slot).ToArray();
        if (cells.Length != 2 || cells.Any(cell => execution.ObserveBinding(cell.Slot) is not { RequiresDemand: false } value
            || value.Kind != (reply is null ? TypeKind.Null : TypeKind.String) || value.Text != reply))
            throw new Exception("Completed Input was not published exactly at its owning handoff.");
        if (records.Any(record => record.Name == "hpir.future.text_demand"))
            throw new Exception("Host handoff materialized Text before a language observer.");
        compiler.AcceptPhysicalSubmission(execution.ObserveBinding);
        string next = reply is null ? "if value is null { \"eof\" } else { \"bad\" }"
            : "match value { <^实际输入🙂\\ttext$> => { \"matched\" }, _ => { \"bad\" } }";
        HpirSessionValue observed = execution.Execute(compiler.CompilePhysical(next, sourceIdentity: "<repl:observe>"));
        if (observed.Text != (reply is null ? "eof" : "matched")) throw new Exception("Nullable Text observation lost its exact pending result.");
        compiler.AcceptPhysicalSubmission(execution.ObserveBinding);
        if (!records.Any(record => record.Name == "hpir.session.input_handoff" && record.Outcome == "ok"))
            throw new Exception("The input owner did not report its terminal handoff.");
        if (reply is not null)
        {
            _ = execution.Execute(compiler.CompilePhysical("let alias? = value; value = \"ready\";"));
            compiler.AcceptPhysicalSubmission(execution.ObserveBinding);
            HpirSessionValue alias = execution.Execute(compiler.CompilePhysical("if alias is null { \"bad\" } else { alias }"));
            if (alias.Text != reply) throw new Exception("An aliased input cell was replaced by a later ready store.");
            compiler.AcceptPhysicalSubmission(execution.ObserveBinding);
        }
    }

    private static void FullInput()
    {
        using var reader = new GatedReader();
        using var output = new MarkerWriter();
        using var execution = new HpirExecutionSession(new(Output: output) { Input = reader });
        var compiler = new CompilerSession("<session-full-input>", 2);
        var image = compiler.CompilePhysical("let full = $std::io::read_stdin(); $std::io::println(\"after-store\");");
        if (image.Program.Imports.Any(import => import.Service == HpirService.DemandText))
            throw new Exception("read_stdin publication introduced eager demand.");
        Task<HpirSessionValue> run = Task.Run(() => execution.Execute(image));
        try
        {
            Task.WhenAny(output.Marker.Task, run).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            if (!output.Marker.Task.IsCompleted) { _ = run.GetAwaiter().GetResult(); throw new Exception("Full input blocked a later guest effect."); }
        }
        finally { reader.Line.TrySetResult("all\r\nbytes"); }
        _ = run.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        compiler.AcceptPhysicalSubmission(execution.ObserveBinding);
        var result = execution.Execute(compiler.CompilePhysical("full"));
        if (result.Text != "all\r\nbytes") throw new Exception("Full input was canceled or changed during session handoff.");
        compiler.AcceptPhysicalSubmission(execution.ObserveBinding);
    }

    private static void ScalarInput(string type, string reply, double expected)
    {
        using var reader = new GatedReader();
        using var output = new MarkerWriter();
        using var execution = new HpirExecutionSession(new(Output: output) { Input = reader });
        var compiler = new CompilerSession("<session-scalar-input>", 2);
        var image = compiler.CompilePhysical($"let parsed = $std::io::read_stdin() as {type}; $std::io::println(\"after-store\");",
            sourceIdentity: "<repl:scalar-origin>");
        if (image.Program.Imports.Any(import => import.Service == HpirService.FutureDemand || import.Service == HpirService.DemandText))
            throw new Exception("A derived scalar publication introduced eager demand.");
        Task<HpirSessionValue> run = Task.Run(() => execution.Execute(image));
        try
        {
            Task.WhenAny(output.Marker.Task, run).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            if (!output.Marker.Task.IsCompleted) { _ = run.GetAwaiter().GetResult(); throw new Exception("Scalar publication waited before a later effect."); }
        }
        finally { reader.Line.TrySetResult(reply); }
        _ = run.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        var root = image.CellRelocations.Values.Single(cell => cell.Kind == (type == "Number" ? TypeKind.Number : TypeKind.Bool));
        if (execution.ObserveBinding(root.Slot) is not { RequiresDemand: true })
            throw new Exception("Input publication speculatively parsed a dependent scalar.");
        compiler.AcceptPhysicalSubmission(execution.ObserveBinding);
        HpirSessionValue value = execution.Execute(compiler.CompilePhysical("parsed", sourceIdentity: "<repl:scalar-demand>"));
        if (type == "Number" ? value.Kind != TypeKind.Number || value.Number != expected
            : value.Kind != TypeKind.Bool || value.Boolean != (expected != 0)) throw new Exception("Persisted scalar result mismatch.");
        compiler.AcceptPhysicalSubmission(execution.ObserveBinding);
        value = execution.Execute(compiler.CompilePhysical("parsed"));
        if (type == "Number" ? value.Number != expected : value.Boolean != (expected != 0))
            throw new Exception("A ready scalar completion did not survive the next accepted submission.");
        compiler.AcceptPhysicalSubmission(execution.ObserveBinding);
    }

    private sealed class GatedReader : TextReader, IAsyncLineInput
    {
        internal readonly TaskCompletionSource<string?> Line = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Calls;
        public override async Task<string> ReadToEndAsync(CancellationToken cancellationToken)
        {
            Calls++;
            return await Line.Task.WaitAsync(cancellationToken) ?? "";
        }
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
