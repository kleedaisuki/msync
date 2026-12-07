using Msync.Core;
using Msync.Core.Hpir;
using Msync.Runtime;
using Msync.Runtime.Hpir;
using Msync.Runtime.Native;
using static Msync.Core.Hpir.HpirOp;
using static Msync.Core.Hpir.HpirWidth;

internal static class HpirTextInputChecks
{
    private static readonly SourceSpan conversion = new("hpir-text.msync", 48, 14);

    internal static void Run()
    {
        HpirProgram program = Build();
        RunWithInput(program, "0x2a", 42);
        RunWithInput(program, null, 0);
        RunWithInput(program, "invalid-number", expected: null);
        Console.WriteLine("HPIR typed line input: deferred output order, EOF, exact parse and released work passed.");
    }

    internal static void CheckNumberProbe(bool llvm = false)
    {
        if (llvm && !HpirLlvmJit.IsSupported) throw new PlatformNotSupportedException("LLVM Number probe requires LLVM.");
        foreach (bool machine in HpirMachineImage.IsSupported ? new[] { false, true } : [false])
        {
            foreach (var (line, expected) in new (string?, double?)[]
                     { ("-0", -0d), (" 0x2a ", 42), ("NaN", double.NaN), ("bad-number", null), (null, null) })
                Check(line, expected, machine, numberReady: false);
            Check("-0", -0d, machine, numberReady: true);
        }
        Console.WriteLine("PASS Number carrier probe: pending input, raw payload bits, invalid/EOF fallback and shared completion identity");

        void Check(string? line, double? expected, bool machine, bool numberReady)
        {
            HpirProgram program = ProbeProgram(expected, numberReady);
            using var reader = new GatedReader();
            using var output = new MarkerWriter();
            using HpirMachineImage? image = machine ? HpirMachineImage.Compile(program, useLlvm: llvm) : null;
            var records = new System.Collections.Concurrent.ConcurrentQueue<RuntimeTimelineRecord>();
            var options = new ExecutionOptions(Output: output) { Input = reader, Timeline = new(records.Enqueue, "probe") };
            Task<ulong> result = Task.Run(() => image is null ? HpirExecutor.Run(program, options)
                : HpirExecutor.RunMachineCandidate(image, options));
            try
            {
                Task first = Task.WhenAny(output.Marker.Task, result).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
                if (first == result) throw new InvalidOperationException($"Pending probe completed early: {result.GetAwaiter().GetResult()}.");
            }
            finally { reader.Line.TrySetResult(line); }
            ulong ok = result.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            string outcome = numberReady ? "Ready" : line switch
            {
                null => "NullText", "bad-number" => "InvalidText", "-0" => "ShortInteger", _ => "General"
            };
            var outcomes = records.Where(record => record.Name == "hpir.future.try_number")
                .Select(record => record.Attributes["probe.outcome"]);
            if (!outcomes.SequenceEqual(["PendingText", outcome]))
                throw new InvalidOperationException($"Number probe observed {string.Join(", ", outcomes)}, expected PendingText, {outcome}.");
            if (ok != 1 || reader.Calls != 1 || output.ToString() != "probe returned\n")
                throw new InvalidOperationException($"Number probe changed output or payload: {line}, ready={numberReady}, machine={machine}.");
        }
    }

    private static HpirProgram ProbeProgram(double? expected, bool numberReady)
    {
        const long sentinel = 0x1122334455667788;
        var program = new HpirProgram([new("number-probe", 104, U8, [],
        [
            new(Call, D: 0, A: 0), new(Call, D: 8, A: 1), new(AddressOf, D: 16, A: 24),
            new(ConstU64, D: 24, Immediate: sentinel), new(Call, D: 32, A: 2),
            new(ConstU64, D: 40, Immediate: sentinel), new(EqU64, D: 48, A: 24, B: 40),
            new(ConstU8, D: 49, Immediate: 1), new(XorU8, D: 32, A: 32, B: 49), new(AndU8, D: 48, A: 48, B: 32),
            new(AddressOfStatic, D: 56), new(Call, A: 3),
            new(Call, D: 64, A: numberReady ? 5 : 4), new(Call, D: 72, A: 2),
            new(ConstU8, D: 73, Immediate: expected.HasValue ? 1 : 0), new(EqU8, D: 72, A: 72, B: 73),
            new(AndU8, D: 48, A: 48, B: 72),
            new(ConstU64, D: 80, Immediate: expected.HasValue ? BitConverter.DoubleToInt64Bits(expected.Value) : sentinel),
            new(EqU64, D: 88, A: 24, B: 80), new(AndU8, D: 48, A: 48, B: 88),
            new(OffsetPointer, D: 96, A: 8, Immediate: HpirFuture.OperationOffset),
            new(ConstU8, D: 88, Immediate: (byte)(numberReady ? HpirFutureOperation.Ready : HpirFutureOperation.TextParseNumber)),
            new(EqU8, D: 88, A: ~96, B: 88), new(AndU8, D: 48, A: 48, B: 88), new(Return, A: 48)
        ], [new(~0, []), new(~1, [0]), new(~2, [8, 16]), new(~3, [56]), new(~4, [0]), new(~5, [8])],
        [new(1, conversion)])
        {
            Safepoints = [new(0, []), new(1, [0]), new(4, [0, 8]), new(11, [0, 8]), new(12, [0, 8]), new(13, [8])]
        }], 0)
        {
            TextLiterals = ["probe returned"], TextLayout = 0,
            Layouts = [new(2, 2, []), HpirTextInputImports.Completion(), HpirTextInputImports.NumberProjection()],
            Imports = [HpirTextInputImports.ReadLine(1), HpirTextInputImports.ParseNumber(2), HpirFutureImports.TryNumber(),
                HpirScalarImports.OutputCall(HpirTextOutput.PrintLine), HpirTextInputImports.Demand(), HpirFutureImports.Demand(U64)]
        };
        using var wire = new MemoryStream();
        HpirArtifact.WriteProduced(program, wire);
        wire.Position = 0;
        return HpirArtifact.ReadTrusted(wire);
    }

    private static HpirProgram Build()
    {
        var entry = new HpirFunction("input", 48, U64, [],
        [
            new(Call, D: 0, A: 0),
            new(Call, D: 8, A: 1),
            new(AddressOfStatic, D: 16, Immediate: 0),
            new(Call, A: 2),
            new(Call, D: 24, A: 3),
            new(Branch, D: 6, A: 24, B: 9),
            new(Call, D: 32, A: 4),
            new(Call, D: 40, A: 5),
            new(Return, A: 40),
            new(ConstU64, D: 40),
            new(Return, A: 40)
        ],
        [
            new(~0, []), new(~1, [0]), new(~2, [16]),
            new(~3, [8]), new(~4, [0]), new(~5, [32])
        ], [new(6, conversion)])
        {
            Safepoints = [new(0, []), new(1, [0]), new(4, [0, 8]), new(6, [0]), new(7, [32])]
        };
        var program = new HpirProgram([entry], 0)
        {
            TextLiterals = ["before input demand"],
            TextLayout = 0,
            Layouts = [new(2, 2, []), HpirTextInputImports.Completion(), HpirTextInputImports.NullProjection(),
                HpirTextInputImports.NumberProjection()],
            Imports = [HpirTextInputImports.ReadLine(1), HpirTextInputImports.IsNull(2),
                HpirScalarImports.OutputCall(HpirTextOutput.PrintLine), HpirFutureImports.Demand(U8),
                HpirTextInputImports.ParseNumber(3), HpirFutureImports.Demand(U64)]
        };
        using var image = new MemoryStream();
        HpirArtifact.WriteProduced(program, image);
        image.Position = 0;
        return HpirArtifact.ReadTrusted(image);
    }

    private static void RunWithInput(HpirProgram program, string? input, double? expected)
    {
        using var reader = new GatedReader();
        using var output = new MarkerWriter();
        var records = new System.Collections.Concurrent.ConcurrentQueue<RuntimeTimelineRecord>();
        var options = new ExecutionOptions(Output: output)
        {
            Input = reader, Timeline = new(records.Enqueue, "test")
        };
        Task<ulong> run = Task.Run(() => HpirExecutor.Run(program, options));
        try
        {
            Task first = Task.WhenAny(output.Marker.Task, run).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            if (first == run)
            {
                _ = run.GetAwaiter().GetResult();
                throw new Exception("HPIR entry returned before signalling the gated input output.");
            }
            if (run.IsCompleted || reader.Line.Task.IsCompleted) throw new Exception("HPIR observed pending input before explicit demand.");
        }
        finally { reader.Line.TrySetResult(input); }
        try
        {
            double actual = BitConverter.UInt64BitsToDouble(run.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult());
            if (actual != expected) throw new Exception($"HPIR input expected {expected}, got {actual}.");
        }
        catch (MsyncException failure) when (expected is null && failure.Span == conversion
            && failure.Message.Contains("invalid-number", StringComparison.Ordinal)) { }
        if (reader.Calls != 1 || output.ToString() != "before input demand\n")
            throw new Exception("HPIR re-read the typed text cell or reordered stdout.");
        RuntimeTimelineRecord settle = records.Single(record => record.Name == "hpir.work.settle");
        if (settle.Metrics["work.outstanding"] != 0)
            throw new Exception("The materialized text completion retained its host job.");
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
        internal MarkerWriter() => NewLine = "\n";
        internal readonly TaskCompletionSource Marker = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async Task WriteLineAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
        {
            await base.WriteLineAsync(buffer, cancellationToken).ConfigureAwait(false);
            Marker.TrySetResult();
        }
    }
}
