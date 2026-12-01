using System.Collections.Concurrent;
using Msync.Core;
using Msync.Core.Hpir;
using Msync.Runtime;
using Msync.Runtime.Hpir;
using Msync.Runtime.Native;
using static Msync.Core.Hpir.HpirOp;
using static Msync.Core.Hpir.HpirWidth;

internal static class HpirTextBoolChecks
{
    private static readonly SourceSpan input = new("<repl:bool-input>", 7, 12);
    private static readonly SourceSpan conversion = new("<repl:earlier-bool>", 48, 14);
    private static readonly SourceSpan consumer = new("<repl:later-demand>", 15, 5);

    internal static void Run()
    {
        Require((byte)HpirFutureOperation.ScalarIsNull == 27 && (byte)HpirFutureOperation.TextParseBool == 28,
            "The Bool projection appends its operation without changing existing IDs.");
        HpirProgram program = Build();
        foreach (bool machine in new[] { false, true })
        {
            Check(program, "true", expected: true, machine);
            Check(program, "FALSE", expected: false, machine);
            Check(program, "\u2000TrUe\0", expected: true, machine);
            Check(program, "not-a-boolean", expected: null, machine);
            Check(program, null, expected: null, machine);
            CheckCancellation(program, machine);
        }
        RejectWrongLayout(program);
        Console.WriteLine("Deferred Bool-from-Text: no eager parse, canonical domains/errors/source, cancellation, physical/x64 and ABI roundtrip passed.");
    }

    private static HpirProgram Build()
    {
        var entry = new HpirFunction("text-bool", 32, U8, [],
        [
            new(Call, D: 0, A: 0),
            new(Call, D: 8, A: 1),
            new(AddressOfStatic, D: 16, Immediate: 0),
            new(Call, A: 2),
            new(Call, D: 24, A: 3),
            new(Return, A: 24)
        ], [new(~0, []), new(~1, [0]), new(~2, [16]), new(~3, [8])],
        [new(0, input), new(1, conversion), new(4, consumer)])
        {
            Safepoints = [new(0, []), new(1, [0]), new(4, [8])]
        };
        return RoundTrip(new([entry], 0)
        {
            TextLiterals = ["before Bool demand"], TextLayout = 0,
            Layouts = [new(2, 2, []), HpirTextInputImports.Completion(), HpirTextInputImports.BoolProjection()],
            Imports = [HpirTextInputImports.ReadLine(1), HpirTextInputImports.ParseBool(2),
                HpirScalarImports.OutputCall(HpirTextOutput.PrintLine), HpirFutureImports.Demand(U8)]
        });
    }

    private static HpirProgram RoundTrip(HpirProgram program)
    {
        using var wire = new MemoryStream();
        HpirArtifact.WriteProduced(program, wire);
        wire.Position = 0;
        return HpirArtifact.ReadTrusted(wire);
    }

    private static void Check(HpirProgram program, string? line, bool? expected, bool machine)
    {
        using var reader = new GatedReader();
        using var output = new MarkerWriter();
        var records = new ConcurrentQueue<RuntimeTimelineRecord>();
        var profile = new RuntimeProfile(instructionSites: true);
        var options = new ExecutionOptions(Output: output) { Input = reader, Timeline = new(records.Enqueue, "test"), Profile = profile };
        using HpirMachineImage? image = machine ? HpirMachineImage.Compile(program, observe: true) : null;
        Task<ulong> run = Task.Run(() => image is null ? HpirExecutor.Run(program, options) : HpirExecutor.RunMachineCandidate(image, options));
        BeforeDemand(reader, output, run);
        reader.Line.SetResult(line);
        try
        {
            ulong value = run.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Require(expected.HasValue && value == (expected.Value ? 1UL : 0UL), "Deferred Bool parses the canonical value.");
        }
        catch (MsyncException error) when (!expected.HasValue)
        {
            Require(error.Span == conversion && error.DiagnosticCode == "E0300",
                "Bool conversion failure reports its earlier producer rather than the later demand.");
            Require(line is null ? error.Message.Contains("Cannot cast Null 'null' to Bool", StringComparison.Ordinal)
                : error.Message.Contains("not-a-boolean", StringComparison.Ordinal)
                    && error.Message.Contains("strings are not tested for nonemptiness", StringComparison.Ordinal),
                "The deferred path retains the canonical specific cause and conversion hint.");
        }
        Require(reader.Calls == 1 && output.ToString() == "before Bool demand\n", "Bool projection preserves input identity and output order.");
        RuntimeTimelineRecord parse = records.Single(record => record.Name == "hpir.scalar.parse");
        Require(parse.Attributes["parse.carrier"] == "String" && parse.Attributes["parse.result"] == "Bool"
            && parse.Attributes["source.file"] == conversion.Source && parse.Metrics["source.offset"] == (ulong)conversion.Start,
            "Canonical Bool parse details retain producer source context.");
        if (line is not null) Require(parse.Metrics["parse.utf16_units"] == (ulong)line.Length, "Bool parse records actual UTF16 work.");
        Require(parse.Outcome == (expected.HasValue ? "ok" : "error"), "The parser owns its outcome status.");
        Require(profile.Drain().Any(sample => sample.Attributes.GetValueOrDefault("native.name") == "future.text.parse_bool"),
            "Runtime service census names the actual deferred Bool projection.");
    }

    private static void CheckCancellation(HpirProgram program, bool machine)
    {
        using var reader = new GatedReader();
        using var output = new MarkerWriter();
        using var cancellation = new CancellationTokenSource();
        var options = new ExecutionOptions(Output: output) { Input = reader };
        using HpirMachineImage? image = machine ? HpirMachineImage.Compile(program) : null;
        Task<ulong> run = Task.Run(() => image is null ? HpirExecutor.Run(program, options, cancellation.Token)
            : HpirExecutor.RunMachineCandidate(image, options, cancellation.Token));
        BeforeDemand(reader, output, run);
        cancellation.Cancel();
        try { _ = run.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult(); throw new Exception("Deferred Bool ignored read cancellation."); }
        catch (OperationCanceledException) { }
        Require(reader.Calls == 1, "Cancelled Bool projection does not re-admit input.");
    }

    private static void BeforeDemand(GatedReader reader, MarkerWriter output, Task<ulong> run)
    {
        try
        {
            Task first = Task.WhenAny(output.Marker.Task, run).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            if (first == run) { _ = run.GetAwaiter().GetResult(); throw new Exception("Bool execution returned before the marker."); }
            Require(!reader.Line.Task.IsCompleted && !run.IsCompleted, "Constructing a Bool projection does not demand pending input.");
        }
        catch { reader.Line.TrySetResult("true"); throw; }
    }

    private static void RejectWrongLayout(HpirProgram program)
    {
        HpirLayout[] layouts = [.. program.Layouts];
        layouts[2] = HpirTextInputImports.NullProjection();
        try { _ = RoundTrip(program with { Layouts = layouts }); throw new Exception("A truncated Bool projection layout was accepted."); }
        catch (MsyncException error) when (error.Message.Contains("runtime import ABI", StringComparison.Ordinal)) { }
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
        public override async Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
        {
            await base.WriteLineAsync(buffer, cancellationToken);
            Marker.TrySetResult();
        }
    }
}
