using System.Runtime.InteropServices;
using Msync.Core.Hpir;
using Msync.Runtime;
using Msync.Runtime.Hpir;
using static Msync.Core.Hpir.HpirOp;
using static Msync.Core.Hpir.HpirWidth;


internal static class HpirNumericLeafChecks
{
    internal static void Run()
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64 || !NativeCodePage.IsSupported) return;
        HpirInstruction Raw(int offset, ulong bits) => new(ConstU64, D: offset, Immediate: unchecked((long)bits));
        HpirInstruction Number(int offset, double value) => Raw(offset, BitConverter.DoubleToUInt64Bits(value));
        void Check(List<HpirInstruction> code, ulong expected, int failure, int result = 16)
        {
            code.Add(Raw(24, expected));
            code.Add(new(EqU64, D: 32, A: result, B: 24));
            int branch = code.Count;
            code.Add(new(Branch, D: branch + 1, A: 32, B: branch + 3));
            code.Add(Raw(40, (ulong)failure));
            code.Add(new(Return, A: 40));
        }
        List<HpirFunction> functions = [null!];
        List<HpirInstruction> entry = [];
        List<HpirCall> calls = [];
        double[] divisors = [1, 2, 7, 10, 128, 1000003, 9007199254740992d, 9223372036854775808d];
        double[] inputs = [0, -0d, 1, -1, 7, -7, 7.25, -7.25, double.Epsilon, -double.Epsilon, double.MaxValue,
            -double.MaxValue, double.PositiveInfinity, double.NegativeInfinity, double.NaN, 9223372036854775808d,
            -9223372036854775808d, 9007199254740991d, -9007199254740991d, 9007199254740992d, -9007199254740992d,
            BitConverter.UInt64BitsToDouble(0x7ff0000000000011), BitConverter.UInt64BitsToDouble(0xfff800000000aa55)];
        int count = 0;
        foreach (double divisor in divisors)
        {
            int target = functions.Count;
            functions.Add(new("rem", 24, U64, [new(0, U64)], [Number(8, divisor), new(RemF64, D: 16, A: 0, B: 8), new(Return, A: 16)], [], []));
            foreach (double value in inputs)
            {
                entry.Add(Number(0, value));
                entry.Add(new(Call, D: 16, A: calls.Count)); calls.Add(new(target, [0]));
                Check(entry, BitConverter.DoubleToUInt64Bits(value % divisor), ++count);
            }
        }
        int mutable = functions.Count;
        functions.Add(new("mutated-divisor", 32, U64, [new(0, U64), new(8, U64)],
            [Number(16, 10), new(CopyU64, D: 16, A: 8), new(RemF64, D: 24, A: 0, B: 16), new(Return, A: 24)], [], []));
        foreach (double value in inputs)
        foreach (double divisor in new double[] { 0, -0d, -3, 3.5, double.NaN, double.PositiveInfinity })
        {
            entry.Add(Number(0, value)); entry.Add(Number(8, divisor));
            entry.Add(new(Call, D: 16, A: calls.Count)); calls.Add(new(mutable, [0, 8]));
            Check(entry, BitConverter.DoubleToUInt64Bits(value % divisor), ++count);
        }
        entry.Add(Raw(40, 0)); entry.Add(new(Return, A: 40));
        functions[0] = new("entry", 48, U64, [], entry.ToArray(), calls, []);
        HpirProgram program = new(functions, 0);
        ulong physical = HpirExecutor.Run(program);
        if (physical != 0) throw new Exception($"Physical IEEE oracle failed {physical}");
        var emission = new List<RuntimeTimelineRecord>();
        using var image = HpirMachineImage.Compile(program, observe: true, timeline: new(emission.Add, "numeric-leaves"));
        if (!emission.Any(record => record.Name == "hpir.machine.emit.function"
            && record.Metrics.GetValueOrDefault("guest.numeric_leaf_sites") > 0
            && record.Metrics.GetValueOrDefault("number.remainder_sign_split_sites") > 0))
            throw new Exception("Numeric leaf/sign-split decisions were not recorded at their owner.");
        var profile = new RuntimeProfile(instructionSites: true);
        ulong actual = HpirExecutor.RunMachineCandidate(image, new() { Profile = profile });
        if (actual != 0) throw new Exception($"Native IEEE oracle failed case{actual}");
        bool inline = profile.Drain().Any(sample => sample.Metrics.GetValueOrDefault("machine_inline_calls") > 0);
        if (!inline) throw new Exception("Numeric leaf selection mismatch");
        foreach (double value in new[] { 7d, 7.25d })
        {
            List<HpirInstruction> alias = [Raw(0, 0), Raw(8, 0), new(AddressOf, D: 48, A: 0), new(AddressOf, D: 56, A: 48),
                new(AddressOf, D: 64, A: 8), new(Call, D: ~48, A: 0)];
            Check(alias, BitConverter.DoubleToUInt64Bits(value % 3), 1, result: 0);
            Check(alias, 0, 2, result: 8); alias.Add(Raw(40, 0)); alias.Add(new(Return, A: 40));
            HpirProgram aliasProgram = new([
                new("entry-alias", 80, U64, [], alias.ToArray(), [new(1, [56, 64])], []),
                new("replace-result-with-rem", 40, U64, [new(0, U64), new(8, U64)],
                    [Number(16, value), Number(24, 3), new(CopyU64, D: ~0, A: 8), new(RemF64, D: 32, A: 16, B: 24), new(Return, A: 32)], [], [])
            ], 0);
            if (HpirExecutor.Run(aliasProgram) != 0) throw new Exception("Physical alias oracle failed");
            using var aliasImage = HpirMachineImage.Compile(aliasProgram, observe: true);
            if (HpirExecutor.RunMachineCandidate(aliasImage) != 0) throw new Exception("Native result-address alias failed");
        }
        Console.WriteLine($"HPIR numeric leaves: {count} IEEE/mutated-divisor cases + numeric result-address mutation integer/helper");
    }
}
