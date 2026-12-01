using System.Collections.Concurrent;
using Msync.Compiler;
using Msync.Core;
using Msync.Core.Hpir;
using Msync.Runtime;
using Msync.Runtime.Hpir;
using Msync.Runtime.Native;

internal static class HpirSessionScopeRetentionChecks
{
    internal static void Run()
    {
        foreach (int optimization in new[] { 0, 2 })
        {
            Check(optimization, captured: false);
            Check(optimization, captured: true);
        }
        Console.WriteLine("Session scope/capture retention: existing-object and captured-only Number input across handoff then later observation O0/O2 passed.");
    }

    internal static void RunCapturedScalar()
    {
        foreach (int optimization in new[] { 0, 2 }) Check(optimization, captured: true, scalarCapture: true);
        Console.WriteLine("Session captured-only scalar retention: shared mutable Number survives input handoff and later closure observation O0/O2 passed.");
    }

    private static void Check(int optimization, bool captured, bool scalarCapture = false)
    {
        var events = new ConcurrentQueue<RuntimeTimelineRecord>();
        var handoff = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reader = new GatedReader();
        using var output = new MarkerWriter();
        using var execution = new HpirExecutionSession(new(Output: output)
        {
            Input = reader, Timeline = new(record =>
            {
                events.Enqueue(record);
                if (record.Name == "runtime.dependency" && record.Attributes.GetValueOrDefault("dependency.kind") == "work.submit")
                    handoff.TrySetResult();
            }, "scope-retention")
        });
        var compiler = new CompilerSession("<scope-retention>", optimization);
        string setup = Setup(captured, scalarCapture);
        _ = execution.Execute(compiler.CompilePhysical(setup, sourceIdentity: "<repl:scope-create>"));
        compiler.AcceptPhysicalSubmission(execution.ObserveBinding);
        string update = captured ? "access::set(); $std::io::println(\"after-store\"); null"
            : "state::n = $std::io::read_stdin() as Number; $std::io::println(\"after-store\"); null";
        HpirSessionSubmission image = compiler.CompilePhysical(update, sourceIdentity: "<repl:scope-update>");
        Task<HpirSessionValue> run = Task.Run(() => execution.Execute(image));
        try
        {
            Task first = Task.WhenAny(output.Marker.Task, run).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            if (first == run) { _ = run.GetAwaiter().GetResult(); throw new Exception("A scope-field store blocked the later guest output."); }
            Task second = Task.WhenAny(handoff.Task, run).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            if (second == run) { _ = run.GetAwaiter().GetResult(); throw new Exception("Scope-only retained input was discarded instead of handed off."); }
            Require(!reader.Line.Task.IsCompleted && !run.IsCompleted,
                "Only the owning terminal handoff waits for the scope/captured scalar's input dependency.");
            Require(!events.Any(record => record.Name == "hpir.scalar.parse"), "Object/capture retention must not parse a deferred Number.");
        }
        finally { reader.Line.TrySetResult("41"); }
        Require(run.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult().Kind == TypeKind.Null,
            "Unused scalar-field assignment retains its Null result.");
        Require(events.Any(record => record.Name == "hpir.session.retain_scope_dependencies"
            && record.Metrics.GetValueOrDefault("roots.pending_fields") > 0),
            "The real scope/captured field must be found through physical reachability descriptors.");
        compiler.AcceptPhysicalSubmission(execution.ObserveBinding);
        HpirSessionValue value = execution.Execute(compiler.CompilePhysical(captured ? "access::get()" : "state::n",
            sourceIdentity: "<repl:scope-observe>"));
        Require(value.Kind == TypeKind.Number && value.Number == 41,
            "A later submission observes the exact Number through the same retained object/captured cell.");
        compiler.AcceptPhysicalSubmission(execution.ObserveBinding);
        if (!captured)
        {
            HpirSessionValue displayed = execution.Execute(compiler.CompilePhysical("state"));
            Require(displayed.Scope is { } scope && scope.Members.Single(field => field.Name == "n").Value.Number == 41
                && scope.Members.Single(field => field.Name == "neighbor").Value.Number == 7,
                "Reserved completion tails neither corrupt a ready neighbor nor lose the physical scope presentation.");
            compiler.AcceptPhysicalSubmission(execution.ObserveBinding);
        }
    }

    private static string Setup(bool captured, bool scalar)
    {
        if (!captured) return "let state = object { n: 1, neighbor: 7 }; null";
        if (scalar) return """
            let access = {
                let n = 1;
                object {
                    set: fn { n = $std::io::read_stdin() as Number; null },
                    get: fn { n }
                }
            }; null
            """;
        return """
            let access = {
                let state = object { n: 1 };
                object {
                    set: fn { state::n = $std::io::read_stdin() as Number; null },
                    get: fn { state::n }
                }
            }; null
            """;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private sealed class GatedReader : TextReader, IAsyncLineInput
    {
        internal readonly TaskCompletionSource<string?> Line = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken) => new(Line.Task.WaitAsync(cancellationToken));
        public override async Task<string> ReadToEndAsync(CancellationToken cancellationToken) => await Line.Task.WaitAsync(cancellationToken) ?? "";
    }

    private sealed class MarkerWriter : StringWriter
    {
        internal readonly TaskCompletionSource Marker = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal MarkerWriter() => NewLine = "\n";
        public override Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
        {
            Task written = base.WriteLineAsync(buffer, cancellationToken);
            if (buffer.Span.SequenceEqual("after-store")) Marker.TrySetResult();
            return written;
        }
    }
}
