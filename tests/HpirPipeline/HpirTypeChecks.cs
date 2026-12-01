using Msync.Compiler;
using Msync.Core;
using Msync.Core.Hpir;
using Msync.Runtime;
using Msync.Runtime.Hpir;

internal static class HpirTypeChecks
{
    private const string Source = """
        fn accepts_number(candidate: Type) -> Bool { candidate is Number };
        fn choose(flag: Bool) -> Type { if flag { Number } else { String } };
        fn value_kind(value: Number) -> Bool { decltype(value) is Number };
        let cold = accepts_number(choose(false));
        let warm = accepts_number(choose(true));
        let unselected = ssh://hpir-type-only.invalid;
        let connection_path = decltype(unselected @ ~) is Path;
        if not cold and warm and value_kind(1) and connection_path { 17 } else { 3 }
        """;

    internal static void Run()
    {
        string directory = Environment.CurrentDirectory;
        for (int level = 0; level <= 3; ++level)
        {
            HpirProgram portable = Load(Compiler.LowerHpir(Compiler.Analyze(Source, "actual-types.msync"), level));
            HpirProgram bound = Load(HpirBinding.Prepare(portable, new(directory, directory)));
            using var machine = HpirMachineImage.IsSupported ? HpirMachineImage.Compile(bound) : null;
            if (!bound.Imports.Any(import => import.Service == HpirService.TypeAccepts)
                || BitConverter.UInt64BitsToDouble(HpirExecutor.Run(bound)) != 17
                || machine is not null && BitConverter.UInt64BitsToDouble(HpirExecutor.RunMachineCandidate(machine)) != 17)
                throw new InvalidOperationException($"HPIR type witnesses did not preserve actual runtime alternatives, O{level}.");
        }
        CheckDescriptorMatrix();
        Console.WriteLine("PASS HPIR detached concrete type witnesses across calls, O0–O3");
    }

    private static void CheckDescriptorMatrix()
    {
        HpirTypeLiteral[] types =
        [
            new(TypeKind.Number, -1), new(TypeKind.String, -1), new(TypeKind.Number | TypeKind.String, -1),
            new(TypeKind.Range, 0), new(TypeKind.Range, 1), new(TypeKind.Range, 2),
            new(TypeKind.Range, 3), new(TypeKind.Range, 5), new(TypeKind.Runtime, -1)
        ];
        List<HpirInstruction> instructions = [new(HpirOp.ConstU64, D: 32, Immediate: 0)];
        double expected = 0;
        int ordinal = 0;
        foreach (var target in types.Select((type, id) => (type, id)))
        foreach (var subject in types.Select((type, id) => (type, id)))
        {
            double weight = ++ordinal;
            if (Accepts(target.id, subject.id)) expected += weight;
            instructions.Add(new(HpirOp.ConstU64, D: 0, Immediate: target.id + 1));
            instructions.Add(new(HpirOp.ConstU64, D: 8, Immediate: subject.id + 1));
            instructions.Add(new(HpirOp.Call, D: 16, A: 0));
            instructions.Add(new(HpirOp.ConvertU8ToF64, D: 24, A: 16));
            instructions.Add(new(HpirOp.ConstU64, D: 40, Immediate: BitConverter.DoubleToInt64Bits(weight)));
            instructions.Add(new(HpirOp.MulF64, D: 24, A: 24, B: 40));
            instructions.Add(new(HpirOp.AddF64, D: 32, A: 32, B: 24));
        }
        instructions.Add(new(HpirOp.Return, A: 32));
        var program = Load(new HpirProgram([
            new("type-matrix", 48, HpirWidth.U64, [], instructions.ToArray(), [new(~0, [0, 8])], [])
        ], 0) { TypeLiterals = types, Imports = [new(HpirService.TypeAccepts, 0, HpirWidth.U8, [HpirWidth.U64, HpirWidth.U64])] });
        if (BitConverter.UInt64BitsToDouble(HpirExecutor.Run(program)) != expected)
            throw new InvalidOperationException("Type descriptor containment matrix changed in physical execution.");
        foreach (bool llvm in new[] { false, true })
        {
            if (llvm ? !HpirLlvmJit.IsSupported : !HpirMachineImage.IsSupported) continue;
            var profile = new RuntimeProfile(instructionSites: true);
            using var machine = HpirMachineImage.Compile(program, observe: true, useLlvm: llvm);
            if (BitConverter.UInt64BitsToDouble(HpirExecutor.RunMachineCandidate(machine, new() { Profile = profile })) != expected
                || profile.Drain().Where(sample => sample.Name == "vm.native" && sample.Attributes["native.name"] == "TypeAccepts")
                    .Sum(sample => (long)sample.Metrics.GetValueOrDefault("machine_inline_calls")) != types.Length * types.Length)
                throw new InvalidOperationException("Machine Type containment changed nested union semantics or attributed native calls.");
        }
        return;

        bool Accepts(int target, int subject) => target == subject
            || (types[subject].Kinds & ~types[target].Kinds) == 0
                && (types[target].Element < 0 || types[subject].Element < 0
                    || Accepts(types[target].Element, types[subject].Element));
    }

    private static HpirProgram Load(HpirProgram program)
    {
        using var image = new MemoryStream();
        HpirArtifact.WriteProduced(program, image);
        image.Position = 0;
        return HpirArtifact.ReadTrusted(image);
    }
}
