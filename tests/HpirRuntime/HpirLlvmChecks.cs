using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Msync.Core;
using Msync.Core.Hpir;
using Msync.Runtime;
using Msync.Runtime.Hpir;
using static Msync.Core.Hpir.HpirOp;
using static Msync.Core.Hpir.HpirWidth;

internal static class HpirLlvmChecks
{
    internal static void Run()
    {
        foreach (HpirWidth width in new[] { U8, U16, U32, U64 }) Widths(width);
        Numerical();
        IntegralBoundaries();
        DeepCalls();
        HostFailure();
        HpirCollectionChecks.Run(useLlvm: true);
        Cancellation();
        Console.WriteLine("PASS LLVM ORC: exact width/alias/return ABI, binary64 bits, logical flow, repeated image, roots, host failure and cancellation");
    }

    private static void Widths(HpirWidth width)
    {
        const ulong first = 0x8877665544332211, second = 0xffeeddccbbaa0099;
        const ulong replacement = 0xfff80000ddeebbaa, returnSentinel = 0x1020304050607080;
        HpirOp write = width switch { U8 => ConstU8, U16 => ConstU16, U32 => ConstU32, _ => ConstU64 };
        HpirOp copy = width switch { U8 => CopyU8, U16 => CopyU16, U32 => CopyU32, _ => CopyU64 };
        List<HpirInstruction> code =
        [
            Raw(0, first), Raw(8, second), new(AddressOf, D: 16, A: 0),
            new(OffsetPointer, D: 24, A: 16, Immediate: 3), new(CopyU64, D: 48, A: 0),
            new(Call, A: 0), new(CopyU64, D: 32, A: 0), new(CopyU64, D: 40, A: 8),
            new(copy, D: 80, A: ~24), Raw(88, returnSentinel), new(Call, D: 88, A: 1)
        ];
        Span<byte> expected = stackalloc byte[16];
        BinaryPrimitives.WriteUInt64LittleEndian(expected, first);
        BinaryPrimitives.WriteUInt64LittleEndian(expected[8..], second);
        for (int i = 0; i < (int)width; i++) expected[3 + i] = (byte)(replacement >> (8 * i));
        ulong mask = width == U64 ? ulong.MaxValue : (1UL << ((int)width * 8)) - 1;
        Check(code, 48, first, 1);
        Check(code, 32, BinaryPrimitives.ReadUInt64LittleEndian(expected), 2);
        Check(code, 40, BinaryPrimitives.ReadUInt64LittleEndian(expected[8..]), 3);
        Check(code, 88, returnSentinel & ~mask | replacement & mask, 4);
        code.Add(Raw(120, 0));
        code.Add(new(Return, A: 120));
        SourceSpan site = new("llvm-widths.msync", 32, 12);
        HpirProgram program = Reload(new([
            new("entry", 128, U64, [], code.ToArray(), [new(1, [24]), new(2, [80])], [new(5, site), new(10, site)]),
            new("alias-write", 16, HpirWidth.Void, [new(0, U64)], [new(write, D: ~0, Immediate: unchecked((long)replacement)), new(Return)], [], [new(0, site)]),
            new("narrow-return", 16, width, [new(0, width)], [new(Return, A: 0)], [], [new(0, site)])
        ], 0));
        Differential(program, width.ToString());
    }

    private static void Numerical()
    {
        const ulong sign = 1UL << 63;
        (ulong Left, ulong Right)[] operands =
        [
            (0, sign), (sign, Bits(7)), (Bits(double.Epsilon), Bits(7)), (Bits(-double.Epsilon), Bits(7)),
            (Bits(double.MaxValue), Bits(2)), (Bits(double.PositiveInfinity), Bits(3)),
            (0x7ff8000000000042, Bits(7)), (Bits(7), 0xfff8000000000024),
            (0x7ff0000000000042, Bits(7)), (Bits(7), 0x7ff0000000000042)
        ];
        List<HpirInstruction> code = [];
        int index = 0;
        foreach (HpirOp operation in new[] { AddF64, SubF64, MulF64, DivF64, RemF64 })
        {
            foreach (var (left, right) in operands)
            {
                double a = BitConverter.UInt64BitsToDouble(left), b = BitConverter.UInt64BitsToDouble(right);
                double expected = operation switch { AddF64 => a + b, SubF64 => a - b, MulF64 => a * b, DivF64 => a / b, _ => a % b };
                code.Add(Raw(0, left));
                code.Add(Raw(8, right));
                code.Add(new(operation, D: 16, A: 0, B: 8));
                Check(code, 16, Bits(expected), ++index);
            }
        }
        code.Add(Raw(120, 0));
        code.Add(new(Return, A: 120));
        HpirProgram program = Reload(new([new("binary64", 128, U64, [], code.ToArray(), [], [])], 0));
        Differential(program, "binary64 signed zero, finite extremes, subnormal and signaling/quiet NaN payloads");
    }

    private static void DeepCalls()
    {
        List<HpirInstruction> entry = [Number(0, 5), Number(8, 20000), new(AddressOf, D: 16, A: 0),
            new(CopyU64, D: 24, A: 0), new(Call, D: 32, A: 0)];
        Check(entry, 32, Bits(20007), 1);
        Check(entry, 24, Bits(5), 2);
        Check(entry, 0, Bits(7), 3);
        entry.Add(Raw(120, 0));
        entry.Add(new(Return, A: 120));
        SourceSpan site = new("llvm-deep-call.msync", 81, 13);
        HpirProgram program = Reload(new([
            new("entry", 128, U64, [], entry.ToArray(), [new(1, [16, 8])], [new(4, site)]),
            new("descend", 64, U64, [new(0, U64), new(8, U64)],
            [
                Number(16, 0), Number(40, 1), new(GtF64, D: 24, A: 8, B: 16),
                new(Branch, D: 8, A: 24, B: 4), new(SubF64, D: 32, A: 8, B: 40),
                new(Call, D: 48, A: 0), new(AddF64, D: 56, A: 48, B: 40), new(Return, A: 56),
                Number(~0, 7), new(CopyU64, D: 48, A: ~0), new(Return, A: 48)
            ], [new(1, [0, 32])], [new(5, site)])
        ], 0));
        Differential(program, "20000 direct guest calls crossing native segments with a parent alias and pre-call snapshot");
    }

    private static void IntegralBoundaries()
    {
        const double limit = 9223372036854775808d;
        double[] inputs = [0d, -0d, 1, -1, 0.125, -0.125, Math.BitDecrement(limit), limit, Math.BitIncrement(limit),
            -limit, Math.BitIncrement(-limit), Math.BitDecrement(-limit), double.MaxValue, double.MinValue,
            double.Epsilon, -double.Epsilon, double.NegativeInfinity, double.PositiveInfinity,
            BitConverter.UInt64BitsToDouble(0x7ff0000000000042), BitConverter.UInt64BitsToDouble(0xfff8000000000035)];
        double[] divisors = [7d, -7, 7.5, 0, double.PositiveInfinity];
        List<HpirInstruction> root = [];
        int test = 0;
        foreach (double input in inputs)
        {
            root.Add(Number(0, input));
            foreach (double divisor in divisors)
            {
                root.Add(Number(8, divisor));
                root.Add(new(Call, D: 16, A: 0));
                Check(root, 16, Bits(input % divisor), ++test);
            }
            root.Add(new(Call, D: 16, A: 1));
            ulong ordinal = input >= 0d && input < limit && input == Math.Truncate(input) ? (ulong)input : ulong.MaxValue;
            Check(root, 16, ordinal, ++test);
        }
        root.Add(Raw(120, 0));
        root.Add(new(Return, A: 120));
        HpirProgram program = Reload(new([
            new("runtime-input", 128, U64, [], root.ToArray(), [new(1, [0, 8]), new(2, [0])], []),
            new("runtime-remainder", 32, U64, [new(0, U64), new(16, U64)],
                [Number(8, 7), new(CopyU64, D: 8, A: 16), new(RemF64, D: 24, A: 0, B: 8), new(Return, A: 24)], [], []),
            new("runtime-ordinal", 16, U64, [new(0, U64)],
                [new(OrdinalF64ToU64, D: 8, A: 0), new(Return, A: 8)], [], [])
        ], 0));
        Differential(program, "runtime-fed binary64 remainder and ordinal boundaries", exactConversionSites: 2);
    }

    private static void Differential(HpirProgram program, string name, int? exactConversionSites = null)
    {
        var control = new RuntimeProfile(instructionSites: true);
        Require(HpirExecutor.Run(program, new() { Profile = control }) == 0, $"{name}: independent physical byte oracle");
        string[] flow = Flow(control.Drain());
        List<RuntimeTimelineRecord> emission = [];
        using var machine = HpirMachineImage.Compile(program, observe: true, timeline: new(emission.Add, "llvm-widths"), useLlvm: true);
        Require(machine.Backend == "llvm" && emission.Any(row => row.Attributes.GetValueOrDefault("jit.backend") == "llvm"), "requested ORC emission is positively identified");
        if (exactConversionSites is { } sites)
        {
            ulong expected = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? (ulong)sites : 0;
            Require(emission.Any(row => row.Name == "hpir.machine.emit" &&
                row.Metrics.GetValueOrDefault("number.hardware_exact_integer_sites") == expected), $"{name}: hardware conversion emission census");
        }
        for (int run = 0; run < 2; run++)
        {
            var profile = new RuntimeProfile(instructionSites: true);
            ulong actual = HpirExecutor.RunMachineCandidate(machine, new() { Profile = profile });
            Require(actual == 0, $"{name}: LLVM byte oracle on invocation {run}, failing case {actual}");
            var samples = profile.Drain();
            Require(Flow(samples).SequenceEqual(flow), $"{name}: exact instruction/edge/call/import census");
            Require(samples.Any(row => row.Metrics.GetValueOrDefault("machine_instructions") > 0), $"{name}: actual native guest work");
        }
    }

    private static void Check(List<HpirInstruction> code, int actual, ulong expected, int failure)
    {
        code.Add(Raw(104, expected));
        code.Add(new(EqU64, D: 112, A: actual, B: 104));
        int branch = code.Count;
        code.Add(new(Branch, D: branch + 1, A: 112, B: branch + 3));
        code.Add(Raw(120, (ulong)failure));
        code.Add(new(Return, A: 120));
    }

    private static void HostFailure()
    {
        SourceSpan location = new("llvm-host-failure.msync", 42, 17);
        HpirProgram program = Reload(new([
            new("entry", 8, U64, [], [new(Call, D: 0, A: 0), new(Return, A: 0)], [new(1, [])], []),
            new("middle", 8, U64, [], [new(Call, D: 0, A: 0), new(Return, A: 0)], [new(2, [])], []),
            new("leaf", 32, U64, [], [Number(0, 7), Number(8, 1), Number(16, -1), new(Call, D: 24, A: 0), new(Return, A: 24)],
                [new(~0, [0, 8, 16])], [new(3, location)])
        ], 0) { Imports = [new(HpirService.MathF64, (int)HpirMathOp.Clamp, U64, [U64, U64, U64])] });
        using var machine = HpirMachineImage.Compile(program, useLlvm: true);
        List<RuntimeTimelineRecord> records = [];
        try
        {
            _ = HpirExecutor.RunMachineCandidate(machine, new() { Timeline = new(records.Add, "llvm-host-failure") });
            throw new InvalidOperationException("LLVM guest frames lost the primary host failure.");
        }
        catch (MsyncException error) when (error.Message == "math.clamp requires lower <= upper." && error.Span == location) { }
        RuntimeTimelineRecord failure = records.Single(row => row.Name == "hpir.execute");
        Require(failure.Outcome == "error" && failure.Attributes["failure.function.name"] == "leaf"
            && failure.Attributes["source.file"] == location.Source && failure.Metrics["stack.frames_discarded"] == 3,
            $"host unwind: outcome={failure.Outcome}, function={failure.Attributes.GetValueOrDefault("failure.function.name")}, source={failure.Attributes.GetValueOrDefault("source.file")}, frames={failure.Metrics.GetValueOrDefault("stack.frames_discarded")}");
    }

    private static void Cancellation()
    {
        SourceSpan location = new("llvm-cancel.msync", 21, 8);
        HpirProgram program = Reload(new([
            new("spin", 8, HpirWidth.Void, [], [new(AddressOfStatic, D: 0), new(Call, A: 0), new(Jump, A: 2)],
                [new(~0, [0])], [new(1, location), new(2, location)])
        ], 0) { Layouts = [new(2, 2, [])], TextLayout = 0, TextLiterals = ["ready"],
            Imports = [HpirScalarImports.OutputCall(HpirTextOutput.PrintLine)] });
        using var machine = HpirMachineImage.Compile(program, useLlvm: true);
        using var stop = new CancellationTokenSource();
        using var output = new GateWriter();
        List<RuntimeTimelineRecord> records = [];
        Task execution = Task.Run(() => HpirExecutor.RunMachineCandidate(machine, new(Output: output)
        { Timeline = new(records.Add, "llvm-cancel") }, stop.Token));
        bool started;
        try { started = output.Ready.Wait(TimeSpan.FromSeconds(4)); }
        finally { stop.Cancel(); }
        try
        {
            execution.WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult();
            throw new InvalidOperationException("LLVM native backedge ignored cancellation.");
        }
        catch (OperationCanceledException error) when (error.CancellationToken == stop.Token) { }
        Require(started, "real host effect precedes cancellation");
        RuntimeTimelineRecord failure = records.Single(row => row.Name == "hpir.execute");
        Require(output.ToString() == "ready\n" && failure.Outcome == "cancelled"
            && failure.Attributes["source.file"] == location.Source && failure.Metrics["failure.instruction"] == 2,
            "cancellation retains the actual backedge source and never repeats its preceding effect");
    }

    private static string[] Flow(IEnumerable<RuntimeProfileSample> samples) => samples
        .Where(row => row.Name is "vm.instruction" or "vm.edge" or "vm.call" or "vm.native")
        .Select(row => row.Name + ":" + string.Join(";", row.Attributes.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            + ":" + string.Join(";", row.Metrics.Where(pair => pair.Key is "hits" or "calls").OrderBy(pair => pair.Key, StringComparer.Ordinal)))
        .Order(StringComparer.Ordinal).ToArray();

    private static HpirProgram Reload(HpirProgram program)
    {
        using var bytes = new MemoryStream();
        HpirArtifact.WriteProduced(program, bytes);
        bytes.Position = 0;
        return HpirArtifact.ReadTrusted(bytes);
    }

    private static HpirInstruction Raw(int offset, ulong value) => new(ConstU64, D: offset, Immediate: unchecked((long)value));
    private static HpirInstruction Number(int offset, double value) => Raw(offset, BitConverter.DoubleToUInt64Bits(value));
    private static ulong Bits(double value) => BitConverter.DoubleToUInt64Bits(value);
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class GateWriter : StringWriter
    {
        internal readonly ManualResetEventSlim Ready = new();
        internal GateWriter() => NewLine = "\n";
        public override Task WriteLineAsync(ReadOnlyMemory<char> value, CancellationToken cancellationToken = default)
        {
            Write(value.Span);
            Write('\n');
            Ready.Set();
            return Task.CompletedTask;
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) Ready.Dispose();
            base.Dispose(disposing);
        }
    }
}
