using System.Runtime.InteropServices;
using Msync.Core.Hpir;
using Msync.Runtime;
using Msync.Runtime.Hpir;
using static Msync.Core.Hpir.HpirOp;
using static Msync.Core.Hpir.HpirWidth;

internal static class HpirMachineLeafChecks
{
    internal static void Run()
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64 || !NativeCodePage.IsSupported) return;
        foreach (HpirWidth width in new[] { U8, U16, U32, U64 }) NarrowReturn(width);
        IndirectResult();
        StackGrowth();
        Boundary("frame-address", [Raw(0, 7), new(AddressOf, D: 8, A: 0), new(CopyU64, D: 16, A: ~8), new(Return, A: 16)], 7,
            "guest.leaf_rejected_frame_address");
        Boundary("native-helper", [Number(0, 7), Number(8, 3), new(RemF64, D: 16, A: 0, B: 8), new(Return, A: 16)], Bits(1),
            null, inlined: true);
        Console.WriteLine("HPIR leaf calls: original result address, narrow bits, aliases, capacity fallback, admission causes and exact logical flow passed.");
    }

    private static void NarrowReturn(HpirWidth width)
    {
        const ulong initial = 0x1122334455667788, result = 0xffeeddccbbaa0099;
        ulong mask = width == U64 ? ulong.MaxValue : (1UL << ((int)width * 8)) - 1;
        List<HpirInstruction> code = [Raw(0, initial), Raw(8, result), new(Call, D: 0, A: 0)];
        Check(code, 0, initial & ~mask | result & mask, 1);
        Finish(code);
        Compare(new([
            new("entry", 128, U64, [], code.ToArray(), [new(1, [8])], []),
            new("narrow", 8, width, [new(0, width)], [new(Return, A: 0)], [], [])
        ], 0), true);
    }

    private static void IndirectResult()
    {
        List<HpirInstruction> code = [Raw(0, 0), Raw(8, 0), new(AddressOf, D: 16, A: 0),
            new(AddressOf, D: 24, A: 16), new(AddressOf, D: 32, A: 8), new(Call, D: ~16, A: 0)];
        Check(code, 0, 99, 1);
        Check(code, 8, 0, 2);
        Finish(code);
        Compare(new([
            new("entry", 128, U64, [], code.ToArray(), [new(1, [24, 32])], []),
            new("replace-result-pointer", 24, U64, [new(0, U64), new(8, U64)],
                [new(CopyU64, D: ~0, A: 8), Raw(16, 99), new(Return, A: 16)], [], [])
        ], 0), true);
    }

    private static void StackGrowth()
    {
        List<HpirInstruction> code = [Number(0, 7), new(Call, D: 8, A: 0)];
        Check(code, 8, Bits(-7), 1);
        Finish(code);
        Compare(new([
            new("entry", 128, U64, [], code.ToArray(), [new(1, [0])], []),
            new("large-leaf", 131072, U64, [new(0, U64)], [new(NegF64, D: 8, A: 0), new(Return, A: 8)], [], [])
        ], 0), false);
    }

    private static void Boundary(string name, HpirInstruction[] body, ulong expected, string? reason, bool inlined = false)
    {
        List<HpirInstruction> code = [new(Call, D: 0, A: 0)];
        Check(code, 0, expected, 1);
        Finish(code);
        Compare(new([
            new("entry", 128, U64, [], code.ToArray(), [new(1, [])], []),
            new(name, 24, U64, [], body, [], [])
        ], 0), inlined, reason);
    }

    private static void Compare(HpirProgram input, bool inlined, string? rejection = null)
    {
        using var wire = new MemoryStream();
        HpirArtifact.WriteProduced(input, wire);
        wire.Position = 0;
        HpirProgram program = HpirArtifact.ReadTrusted(wire);
        var baseline = new RuntimeProfile(instructionSites: true);
        Require(HpirExecutor.Run(program, new() { Profile = baseline }) == 0, "physical byte oracle");
        string[] expected = Flow(baseline.Drain());
        List<RuntimeTimelineRecord> emission = [];
        using var machine = HpirMachineImage.Compile(program, observe: true, timeline: new(emission.Add, "leaf-calls"));
        for (int repeat = 0; repeat < 2; ++repeat)
        {
            var profile = new RuntimeProfile(instructionSites: true);
            Require(HpirExecutor.RunMachineCandidate(machine, new() { Profile = profile }) == 0, "native byte oracle");
            var samples = profile.Drain();
            Require(Flow(samples).SequenceEqual(expected), "instruction/edge/call/import flow is unchanged");
            Require(samples.Any(row => row.Metrics.GetValueOrDefault("machine_inline_calls") > 0) == inlined,
                "actual inline execution is distinguished from capacity fallback");
        }
        if (rejection is not null)
            Require(emission.Any(row => row.Name == "hpir.machine.emit.function" && row.Metrics.GetValueOrDefault(rejection) > 0),
                "owning emission records the concrete admission cause");
    }

    private static string[] Flow(IEnumerable<RuntimeProfileSample> samples) => samples
        .Where(row => row.Name is "vm.instruction" or "vm.edge" or "vm.call" or "vm.native")
        .Select(row => row.Name + ":" + string.Join(";", row.Attributes.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            + ":" + string.Join(";", row.Metrics.Where(pair => pair.Key is "hits" or "calls").OrderBy(pair => pair.Key, StringComparer.Ordinal)))
        .Order(StringComparer.Ordinal).ToArray();

    private static void Check(List<HpirInstruction> code, int address, ulong expected, int failure)
    {
        code.Add(Raw(104, expected));
        code.Add(new(EqU64, D: 112, A: address, B: 104));
        int branch = code.Count;
        code.Add(new(Branch, D: branch + 1, A: 112, B: branch + 3));
        code.Add(Raw(120, (ulong)failure));
        code.Add(new(Return, A: 120));
    }

    private static void Finish(List<HpirInstruction> code) { code.Add(Raw(120, 0)); code.Add(new(Return, A: 120)); }
    private static HpirInstruction Raw(int offset, ulong value) => new(ConstU64, D: offset, Immediate: unchecked((long)value));
    private static HpirInstruction Number(int offset, double value) => Raw(offset, Bits(value));
    private static ulong Bits(double value) => BitConverter.DoubleToUInt64Bits(value);
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
