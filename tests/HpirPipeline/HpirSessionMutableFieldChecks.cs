using Msync.Compiler;
using Msync.Core;
using Msync.Core.Hpir;
using Msync.Runtime;
using Msync.Runtime.Hpir;
using Msync.Runtime.Native;

internal static class HpirSessionMutableFieldChecks
{
    internal static void Run()
    {
        foreach (int optimization in new[] { 0, 2 }) Check(optimization);
        Console.WriteLine("Session mutable fields: stable scalar tails, Bool-before-Number selection, aliases, lazy host handoff and repeated reads passed.");
    }

    private static void Check(int optimization)
    {
        using var reader = new GatedReader();
        using var output = new MarkerWriter();
        using var execution = new HpirExecutionSession(new(Output: output) { Input = reader });
        var compiler = new CompilerSession("<mutable-session-field>", optimization);
        _ = Submit("let state = object { n: 1, b: false }; let alias = state;");
        var ready = output.ToString();
        Store("alias::b", "Bool", "true");
        if (!Submit("state::b").Boolean || !Submit("alias::b").Boolean)
            throw new Exception("A retained Bool field lost its pending result or object identity.");
        Store("state::n", "Number", "42");
        if (Submit("alias::n").Number != 42 || Submit("state::n").Number != 42 || !Submit("state::b").Boolean)
            throw new Exception("Adding ordinal zero changed the already-selected Bool tail ordinal.");
        HpirSessionValue scope = Submit("state");
        if (scope.Scope is not { } shown || shown.Members.Single(member => member.Name == "n").Value.Number != 42
            || !shown.Members.Single(member => member.Name == "b").Value.Boolean)
            throw new Exception("Scope presentation read stale raw scalar payloads.");
        _ = Submit("state::n = 9; state::b = false;");
        if (Submit("alias::n").Number != 9 || Submit("state::b").Boolean)
            throw new Exception("A ready field reassignment did not clear its completion tail.");
        if (!output.ToString().StartsWith(ready, StringComparison.Ordinal)) throw new Exception("Prior output was replayed.");

        HpirSessionValue Submit(string source)
        {
            HpirSessionValue value = execution.Execute(compiler.CompilePhysical(source));
            compiler.AcceptPhysicalSubmission(execution.ObserveBinding);
            return value;
        }

        void Store(string field, string type, string text)
        {
            reader.Reset();
            output.Reset();
            var image = compiler.CompilePhysical($"{field} = $std::io::read_stdin() as {type}; $std::io::println(\"after-store\");");
            if (image.Program.Imports.Any(import => import.Service is HpirService.FutureDemand or HpirService.DemandText))
                throw new Exception("A stored field introduced an eager scalar demand.");
            Task<HpirSessionValue> run = Task.Run(() => execution.Execute(image));
            try
            {
                _ = Task.WhenAny(output.Marker.Task, run).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                if (!output.Marker.Task.IsCompleted)
                {
                    _ = run.GetAwaiter().GetResult();
                    throw new Exception("A field store waited for input before its later effect.");
                }
            }
            finally { reader.Line.TrySetResult(text); }
            _ = run.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            compiler.AcceptPhysicalSubmission(execution.ObserveBinding);
        }
    }

    private sealed class GatedReader : TextReader, IAsyncLineInput
    {
        internal TaskCompletionSource<string> Line { get; private set; } = NewLine();
        internal void Reset() => Line = NewLine();
        private static TaskCompletionSource<string> NewLine() => new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override Task<string> ReadToEndAsync(CancellationToken cancellationToken) => Line.Task.WaitAsync(cancellationToken);
    }

    private sealed class MarkerWriter : StringWriter
    {
        internal TaskCompletionSource Marker { get; private set; } = NewMarker();
        internal MarkerWriter() => NewLine = "\n";
        internal void Reset() => Marker = NewMarker();
        private static TaskCompletionSource NewMarker() => new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
        {
            Task write = base.WriteLineAsync(buffer, cancellationToken);
            if (buffer.Span.SequenceEqual("after-store")) Marker.TrySetResult();
            return write;
        }
    }
}
