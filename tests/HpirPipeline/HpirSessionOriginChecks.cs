using System.Collections.Concurrent;
using Msync.Compiler;
using Msync.Core;
using Msync.Core.Hpir;
using Msync.Runtime;
using Msync.Runtime.Hpir;
using Msync.Runtime.Native;

internal static class HpirSessionOriginChecks
{
    internal static void Run()
    {
        foreach (int optimization in new[] { 0, 2 })
            foreach (bool boolean in new[] { false, true })
            {
                Check(optimization, boolean, boolean ? "not-a-boolean" : "not-a-number");
                Check(optimization, boolean, null);
            }
        Console.WriteLine("Retained scalar parse origins: Number/Bool invalid and EOF-text failures retain earlier producer source/telemetry across different session programs O0/O2 passed.");
    }

    private static void Check(int optimization, bool boolean, string? reply)
    {
        var records = new ConcurrentQueue<RuntimeTimelineRecord>();
        using var input = new GatedReader();
        using var output = new MarkerWriter();
        using var execution = new HpirExecutionSession(new(Output: output)
        {
            Input = input, Timeline = new(records.Enqueue, "retained-origin")
        });
        var compiler = new CompilerSession("<retained-origin>", optimization);
        string target = boolean ? "Bool" : "Number";
        HpirService service = boolean ? HpirService.TextParseBool : HpirService.TextParseNumber;
        HpirSessionSubmission first = compiler.CompilePhysical(
            $"let parsed = $std::io::read_stdin() as {target}; $std::io::println(\"after-store\"); null",
            sourceIdentity: "<repl:origin1>");
        Origin original = Find(first.Program, service);
        Task<HpirSessionValue> run = Task.Run(() => execution.Execute(first));
        try
        {
            Task completed = Task.WhenAny(output.Marker.Task, run).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            if (completed == run) { _ = run.GetAwaiter().GetResult(); throw new Exception("A retained parse blocked its later guest effect."); }
            Require(!records.Any(record => record.Name == "hpir.scalar.parse"), "Constructing a retained scalar must not parse pending input.");
        }
        finally { input.Line.TrySetResult(reply); }
        Require(run.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult().Kind == TypeKind.Null,
            "The undemanded scalar is accepted without performing its future conversion.");
        Require(!records.Any(record => record.Name == "hpir.scalar.parse"), "Input handoff must not perform the scalar conversion.");
        compiler.AcceptPhysicalSubmission(execution.ObserveBinding);
        HpirSessionSubmission second = compiler.CompilePhysical("parsed", sourceIdentity: "<repl:origin2>");
        Origin demand = Find(second.Program, HpirService.FutureDemand);
        try { _ = execution.Execute(second); throw new Exception("The invalid retained scalar unexpectedly became ready."); }
        catch (MsyncException error)
        {
            Require(error.Span == original.Source && error.DiagnosticCode == "E0300",
                "A later demand must blame the earlier producer range, not a same-index instruction in the later program.");
            Require(error.Message.Contains(reply ?? "String ''", StringComparison.Ordinal),
                "The retained parse keeps its specific invalid or EOF-empty-text cause.");
            Require(error.Message.Contains(boolean ? "strings are not tested for nonemptiness" : "Use invariant numeric text", StringComparison.Ordinal),
                "The earlier conversion retains its canonical target-specific hint.");
        }
        RuntimeTimelineRecord parse = records.Last(record => record.Name == "hpir.scalar.parse");
        Require(parse.Outcome == "error" && parse.Attributes["source.file"] == original.Source.Source
            && parse.Metrics["source.offset"] == (ulong)original.Source.Start && parse.Metrics["source.length"] == (ulong)original.Source.Length,
            "Parser telemetry retains the full original source identity and range.");
        Require(parse.Attributes["parse.origin.function"] == original.Function && parse.Metrics["parse.origin.instruction"] == (ulong)original.Instruction
            && parse.Attributes["function.name"] == demand.Function && parse.Metrics["instruction"] == (ulong)demand.Instruction,
            "The parser distinguishes original producer attribution from its actual executing owner.");
        compiler.ReconcilePhysicalSubmission(execution.IsInitialized, execution.ObserveFailedBinding);
        Require(execution.Execute(compiler.CompilePhysical("123", sourceIdentity: "<repl:origin3>")).Number == 123,
            "The same session recovers after observing the retained conversion failure.");
        compiler.AcceptPhysicalSubmission(execution.ObserveBinding);
    }

    private static Origin Find(HpirProgram program, HpirService service)
    {
        var diagnostics = new HpirDiagnostics(program, null, null);
        for (int function = 0; function < program.Functions.Count; ++function)
        {
            HpirFunction body = program.Functions[function];
            for (int pc = 0; pc < body.Instructions.Length; ++pc)
            {
                HpirInstruction instruction = body.Instructions[pc];
                if (instruction.Op != HpirOp.Call) continue;
                int target = body.Calls[instruction.A].Target;
                if (target >= 0 || program.Imports[~target].Service != service) continue;
                return new(diagnostics.Source(function, pc) ?? throw new Exception("A source-backed projection lost its source."), body.Name, pc);
            }
        }
        throw new Exception($"Missing expected retained scalar service {service}.");
    }

    private readonly record struct Origin(SourceSpan Source, string Function, int Instruction);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private sealed class GatedReader : TextReader, IAsyncLineInput
    {
        internal readonly TaskCompletionSource<string?> Line = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken) => new(Line.Task.WaitAsync(cancellationToken));
        public override async Task<string> ReadToEndAsync(CancellationToken cancellationToken) =>
            await Line.Task.WaitAsync(cancellationToken) ?? "";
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
