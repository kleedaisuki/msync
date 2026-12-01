using Msync.Core;
using Msync.Core.Hpir;
using Msync.Runtime;
using Msync.Runtime.Hpir;

internal static class HpirRemainderChecks
{
    internal static void Run()
    {
        if (!HpirMachineImage.IsSupported) return;
        double[] divisors = [1, 2, 7, 31, 37, 101, 128, 4096, 65536, 1000003, 2147483647,
            4294967296, 4503599627370497, 9007199254740992, 9223372036854775808d];
        List<double> inputs = [0, -0d, 1, -1, 42, -42, double.Epsilon, -double.Epsilon,
            double.MaxValue, double.MinValue, double.PositiveInfinity, double.NegativeInfinity,
            BitConverter.Int64BitsToDouble(0x7ff8000000000042),
            BitConverter.Int64BitsToDouble(unchecked((long)0xfff8000000000024)),
            -9223372036854775808d, 9223372036854775808d,
            Math.BitDecrement(9223372036854775808d), Math.BitIncrement(-9223372036854775808d),
            9007199254740991, -9007199254740991, 9007199254740992, -9007199254740992,
            1.5, -1.5, 0.125, -0.125];
        Random random = new(503);
        for (int i = 0; i < 128; i++)
        {
            inputs.Add(random.NextInt64(long.MinValue, long.MaxValue));
            inputs.Add(BitConverter.Int64BitsToDouble(random.NextInt64(long.MinValue, long.MaxValue)));
        }
        foreach (double divisor in divisors) Check(divisor, inputs, mutate: false);
        Check(7, inputs, mutate: true);
    }

    private static void Check(double divisor, IReadOnlyList<double> inputs, bool mutate)
    {
        List<HpirInstruction> code = [Number(8, divisor)];
        if (mutate) code.Add(new(HpirOp.AddressOf, D: 40, A: 8));
        ulong integer = 0;
        for (int i = 0; i < inputs.Count; i++)
        {
            double denominator = mutate ? i % 5 switch { 0 => 7.5, 1 => -7, 2 => 0, 3 => double.PositiveInfinity, _ => divisor } : divisor;
            code.Add(Number(0, inputs[i]));
            if (mutate)
            {
                code.Add(Number(48, denominator));
                code.Add(new(HpirOp.CopyU64, D: ~40, A: 48));
            }
            code.Add(new(HpirOp.RemF64, D: 16, A: 0, B: 8));
            code.Add(Number(24, inputs[i] % denominator));
            code.Add(new(HpirOp.EqU64, D: 32, A: 16, B: 24));
            int branch = code.Count;
            code.Add(new(HpirOp.Branch, A: 32, B: branch + 3, D: branch + 1));
            code.Add(new(HpirOp.ConstU64, D: 0, Immediate: i + 1));
            code.Add(new(HpirOp.Return, A: 0));
            if ((!mutate || BitConverter.DoubleToInt64Bits(denominator) == BitConverter.DoubleToInt64Bits(divisor))
                && double.IsFinite(inputs[i]) && inputs[i] >= long.MinValue && inputs[i] < 9223372036854775808d
                && inputs[i] == Math.Truncate(inputs[i])) integer++;
        }
        code.Add(new(HpirOp.ConstU64, D: 0));
        code.Add(new(HpirOp.Return, A: 0));
        HpirProgram program = new([new("remainder", 56, HpirWidth.U64, [], code.ToArray(), [],
            [new(0, new("number-remainder.msync", 0, 6))])], 0);
        ulong physical = HpirExecutor.Run(program);
        RuntimeProfile profile = new(instructionSites: true);
        List<RuntimeTimelineRecord> events = [];
        using HpirMachineImage image = HpirMachineImage.Compile(program, observe: true, new(events.Add, "remainder"));
        ulong native = HpirExecutor.RunMachineCandidate(image, new() { Profile = profile });
        if (physical != 0 || native != 0)
        {
            int index = checked((int)Math.Max(physical, native) - 1);
            throw new InvalidOperationException($"Remainder d={divisor:R}, mutate={mutate}, x={inputs[index]:R}: physical case {physical}, native case {native}.");
        }
        var paths = profile.Drain().Where(sample => sample.Name == "vm.number.remainder").ToArray();
        ulong fast = paths.Aggregate(0UL, (sum, sample) => sum + sample.Metrics["integer_hits"]);
        ulong system = paths.Aggregate(0UL, (sum, sample) => sum + sample.Metrics["system_hits"]);
        if (fast != integer || system != (ulong)inputs.Count - integer
            || paths.Any(sample => sample.Attributes.GetValueOrDefault("source.file") != "number-remainder.msync")
            || !events.Any(sample => sample.Name == "hpir.machine.emit.function"
                && sample.Metrics.GetValueOrDefault("number.remainder_integer_sites") == (ulong)inputs.Count))
            throw new InvalidOperationException($"Remainder path attribution d={divisor:R}: integer={fast}/{integer}, system={system}.");
    }

    private static HpirInstruction Number(int offset, double value) =>
        new(HpirOp.ConstU64, D: offset, Immediate: BitConverter.DoubleToInt64Bits(value));
}
