using Msync.Core;
using Msync.Core.Hpir;
using Msync.Runtime;
using Msync.Runtime.Hpir;

internal static class HpirFutureLiftChecks
{
    internal static void Run(bool llvm = false)
    {
        if (llvm && !HpirLlvmJit.IsSupported) throw new PlatformNotSupportedException("LLVM FutureLift control requires LLVM.");
        int cases = 0;
        foreach (HpirFutureOperation operation in Enum.GetValues<HpirFutureOperation>())
        {
            if (!HpirFutureImports.TryShape(operation, out int arity, out HpirWidth input, out HpirWidth output)) continue;
            foreach (HpirFutureInput left in Enum.GetValues<HpirFutureInput>())
            foreach (HpirFutureInput right in arity == 1 ? [HpirFutureInput.Ready] : Enum.GetValues<HpirFutureInput>())
            {
                if (left == HpirFutureInput.Ready && right == HpirFutureInput.Ready) continue;
                foreach (bool leftPending in Pending(left))
                foreach (bool rightPending in Pending(right))
                {
                    int dependencies = (leftPending ? 1 : 0) + (rightPending ? 1 : 0);
                    HpirProgram program = Build(operation, input, output, left, right, leftPending, rightPending);
                    Check(program, dependencies, null);
                    if (HpirMachineImage.IsSupported)
                    {
                        using var machine = HpirMachineImage.Compile(program, observe: true, useLlvm: llvm);
                        Check(program, dependencies, machine);
                    }
                    ++cases;
                }
            }
        }
        if (cases != 219) throw new InvalidOperationException($"FutureLift carrier coverage changed: {cases} cases.");
        if (HpirMachineImage.IsSupported) Cancellation(llvm);
        Console.WriteLine($"PASS {cases} FutureLift operation/carrier cases: identity, aliasing, guarded indirect payloads and exact node/edge census ({(llvm ? "LLVM" : "default")})");
    }

    private static bool[] Pending(HpirFutureInput input) => input == HpirFutureInput.Either ? [false, true] : [input == HpirFutureInput.Deferred];

    private static void Check(HpirProgram program, int dependencies, HpirMachineImage? machine)
    {
        var profile = new RuntimeProfile(instructionSites: true);
        var options = new ExecutionOptions { Profile = profile };
        ulong result = machine is null ? HpirExecutor.Run(program, options) : HpirExecutor.RunMachineCandidate(machine, options);
        if (result != 1) throw new InvalidOperationException($"FutureLift changed value, identity or aliased input in {program.Functions[0].Name}.");
        var observations = profile.Drain();
        var function = observations.Single(row => row.Name == "vm.function");
        ulong nodes = dependencies == 0 ? 0UL : 2UL;
        if (function.Metrics["future_lift_nodes"] != nodes
            || function.Metrics["future_lift_dependencies"] != (ulong)dependencies * 2
            || function.Metrics["future_lift_raw_results"] != (nodes == 0 ? 2UL : 0UL)
            || function.Metrics["native_heap_objects"] != nodes + 2)
            throw new InvalidOperationException($"FutureLift lost actual publication census in {program.Functions[0].Name}.");
        long inline = observations.Where(row => row.Name == "vm.native" && row.Attributes["native.name"] == "FutureLift")
            .Sum(row => (long)row.Metrics["machine_inline_calls"]);
        if (inline != (machine is null ? 0 : (long)nodes))
            throw new InvalidOperationException($"FutureLift selection changed raw/graph ownership in {program.Functions[0].Name}.");
    }

    private static HpirProgram Build(HpirFutureOperation operation, HpirWidth input, HpirWidth output,
        HpirFutureInput left, HpirFutureInput right, bool leftPending, bool rightPending)
    {
        bool nodes = leftPending || rightPending;
        int destination = leftPending ? 16 : 0;
        HpirOp copy = input == HpirWidth.U64 ? HpirOp.CopyU64 : HpirOp.CopyU8;
        List<HpirInstruction> code =
        [
            new(HpirOp.ConstU64, D: 0, Immediate: input == HpirWidth.U64 ? BitConverter.DoubleToInt64Bits(2.5) : 1),
            new(HpirOp.ConstU64, D: 8, Immediate: input == HpirWidth.U64 ? BitConverter.DoubleToInt64Bits(1.25) : 0),
            new(HpirOp.Call, D: 16, A: 0), new(HpirOp.Call, D: 24, A: 0),
            new(HpirOp.OffsetPointer, D: 32, A: 16, Immediate: HpirFuture.PayloadOffset),
            new(copy, D: ~32, A: 0), new(HpirOp.OffsetPointer, D: 40, A: 24, Immediate: HpirFuture.PayloadOffset),
            new(copy, D: ~40, A: 8), new(HpirOp.ConstU64, D: 120), new(HpirOp.ConstU64, D: 192),
            new(HpirOp.CopyU64, D: 128, A: 16), new(HpirOp.CopyU64, D: 136, A: 0),
            new(HpirOp.AddressOf, D: 112, A: 96), new(HpirOp.Call, D: destination, A: 1),
            new(HpirOp.CopyU64, D: 48, A: destination), new(HpirOp.CopyU64, D: 16, A: 128),
            new(HpirOp.CopyU64, D: 0, A: 136), new(HpirOp.AddressOf, D: 112, A: 104),
            new(HpirOp.Call, D: 56, A: 1), new(HpirOp.CopyU64, D: 64, A: 48),
            new(HpirOp.EqU64, D: 72, A: 48, B: 56), new(HpirOp.EqU64, D: 73, A: 48, B: 64),
            new(HpirOp.ConstU8, D: 80, Immediate: 1)
        ];
        if (nodes) code.Add(new(HpirOp.XorU8, D: 72, A: 72, B: 80));
        code.AddRange([
            new(HpirOp.AndU8, D: 80, A: 80, B: 72), new(HpirOp.AndU8, D: 80, A: 80, B: 73),
            new(HpirOp.Call, D: 144, A: 2), new(HpirOp.Call, D: 152, A: 3),
            new(HpirOp.ConstU64, D: 160, Immediate: unchecked((long)Expected(operation, nodes)))
        ]);
        HpirOp equal = output == HpirWidth.U64 ? HpirOp.EqU64 : HpirOp.EqU8;
        code.AddRange([
            new(equal, D: 168, A: 144, B: 160), new(HpirOp.AndU8, D: 80, A: 80, B: 168),
            new(equal, D: 168, A: 152, B: 160), new(HpirOp.AndU8, D: 80, A: 80, B: 168), new(HpirOp.Return, A: 80)
        ]);
        HpirFutureImports.TryShape(operation, out int arity, out _, out _);
        List<int> arguments = [];
        if (HpirFutureImports.IsMixedResult(left, right)) arguments.Add(112);
        Add(left, leftPending, 16, 0);
        if (arity == 2) Add(right, rightPending, 24, 8);
        HpirProgram program = new([
            new($"lift-{operation}-{left}-{leftPending}-{right}-{rightPending}", 200, HpirWidth.U8, [], code.ToArray(),
                [new(~0, []), new(~1, arguments), new(~2, [48, 96]), new(~2, [56, 104])],
                [new(0, new SourceSpan("future-lift-matrix.hpir", 0, 1))])
        ], 0)
        {
            Layouts = [HpirFutureImports.Completion(input), HpirFutureImports.Lifted(operation)],
            Imports = [new(HpirService.AllocateObject, 0, HpirWidth.U64, []), HpirFutureImports.Lift(operation, left, right, 1),
                HpirFutureImports.Demand(output, HpirFutureInput.Either)]
        };
        using var stream = new MemoryStream();
        HpirArtifact.WriteProduced(program, stream);
        stream.Position = 0;
        return HpirArtifact.ReadTrusted(stream);

        void Add(HpirFutureInput mode, bool pending, int pointer, int payload)
        {
            if (mode != HpirFutureInput.Ready) arguments.Add(pending ? pointer : 120);
            if (mode != HpirFutureInput.Deferred) arguments.Add(mode == HpirFutureInput.Either && pending ? ~192 : payload);
        }
    }

    private static ulong Expected(HpirFutureOperation operation, bool deferred)
    {
        const double a = 2.5, b = 1.25;
        if (operation == HpirFutureOperation.ScalarIsNull) return deferred ? 0UL : 1UL;
        double number = operation switch
        {
            HpirFutureOperation.Add => a + b, HpirFutureOperation.Subtract => a - b,
            HpirFutureOperation.Multiply => a * b, HpirFutureOperation.Divide => a / b,
            HpirFutureOperation.Remainder => a % b, HpirFutureOperation.Power => Math.Pow(a, b),
            HpirFutureOperation.Negate => -a, _ => 0
        };
        if (operation <= HpirFutureOperation.Negate) return BitConverter.DoubleToUInt64Bits(number);
        return operation switch
        {
            HpirFutureOperation.NotEqual or HpirFutureOperation.Greater or HpirFutureOperation.GreaterEqual
                or HpirFutureOperation.BoolNotEqual => 1,
            _ => 0
        };
    }

    private static void Cancellation(bool llvm)
    {
        SourceSpan source = new("future-lift-cancel.msync", 7, 8);
        HpirProgram program = new([
            new("cancel-lift", 40, HpirWidth.Void, [],
                [new(HpirOp.ConstU64, D: 0, Immediate: BitConverter.DoubleToInt64Bits(2.5)), new(HpirOp.Call, D: 8, A: 0),
                    new(HpirOp.OffsetPointer, D: 16, A: 8, Immediate: HpirFuture.PayloadOffset), new(HpirOp.CopyU64, D: ~16, A: 0),
                    new(HpirOp.AddressOfStatic, D: 24), new(HpirOp.Call, A: 1), new(HpirOp.Call, D: 32, A: 2), new(HpirOp.Return)],
                [new(~0, []), new(~1, [24]), new(~2, [8, 0])], [new(6, source)])
            { Safepoints = [new(1, []), new(6, [8])] }
        ], 0)
        {
            Layouts = [HpirFutureImports.Completion(HpirWidth.U64), HpirFutureImports.Lifted(HpirFutureOperation.Add), new(2, 2, [])],
            TextLayout = 2, TextLiterals = ["ready"],
            Imports = [new(HpirService.AllocateObject, 0, HpirWidth.U64, []), HpirScalarImports.OutputCall(HpirTextOutput.PrintLine),
                HpirFutureImports.Lift(HpirFutureOperation.Add, HpirFutureInput.Deferred, HpirFutureInput.Ready, 1)]
        };
        using var machine = HpirMachineImage.Compile(program, observe: true, useLlvm: llvm);
        using var stop = new CancellationTokenSource();
        using var output = new CancelWriter(stop);
        var profile = new RuntimeProfile(instructionSites: true);
        List<RuntimeTimelineRecord> records = [];
        bool cancelled = false;
        try { HpirExecutor.RunMachineCandidate(machine, new(Output: output) { Profile = profile, Timeline = new(records.Add, "lift-cancel") }, stop.Token); }
        catch (OperationCanceledException error) when (error.CancellationToken == stop.Token) { cancelled = true; }
        var failure = records.Single(row => row.Name == "hpir.execute");
        var counts = profile.Drain().Single(row => row.Name == "vm.function").Metrics;
        if (!cancelled || output.ToString() != "ready\n" || failure.Outcome != "cancelled"
            || failure.Attributes["source.file"] != source.Source || failure.Metrics["failure.instruction"] != 6
            || counts["native_heap_objects"] != 1 || counts["future_lift_nodes"] != 0)
            throw new InvalidOperationException("Cancelled FutureLift changed the original source or published/repeated work after cancellation.");
    }

    private sealed class CancelWriter(CancellationTokenSource stop) : StringWriter
    {
        public override Task WriteLineAsync(ReadOnlyMemory<char> value, CancellationToken token = default)
        {
            Write(value.Span);
            Write('\n');
            stop.Cancel();
            return Task.CompletedTask;
        }
    }
}
