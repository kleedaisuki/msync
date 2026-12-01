using Msync.Core;
using Msync.Core.Hpir;
using Msync.Runtime;
using Msync.Runtime.Hpir;

internal static class HpirPathCaptureChecks
{
    internal static void Run()
    {
        foreach (bool authority in new[] { false, true })
        {
            HpirProgram program = Build(authority);
            if (HpirExecutor.Run(program) != 1)
                throw new InvalidOperationException("Physical Path capture changed complete record or aliased operand semantics.");
            if (!HpirMachineImage.IsSupported) continue;
            var profile = new RuntimeProfile(instructionSites: true);
            using var machine = HpirMachineImage.Compile(program, observe: true);
            if (HpirExecutor.RunMachineCandidate(machine, new() { Profile = profile }) != 1)
                throw new InvalidOperationException("Machine Path capture changed literal anchors, full initialization or input aliases.");
            long inline = profile.Drain().Where(row => row.Name == "vm.native"
                && row.Attributes["native.name"] is "path.FromLiteral" or "path.FromText")
                .Sum(row => (long)row.Metrics["machine_inline_calls"]);
            if (inline != (machine.UsesLlvm ? 0 : authority ? 1 : 2))
                throw new InvalidOperationException("Path capture lost exact source-attributed calls or dynamic-authority fallback.");
        }
    }

    private static HpirProgram Build(bool authority)
    {
        List<HpirInstruction> instructions = [];
        for (int field = 0; field < 96; field += 8)
            instructions.Add(new(HpirOp.ConstU64, D: field, Immediate: -1));
        instructions.AddRange([
            new(HpirOp.AddressOfStatic, D: 0), new(HpirOp.CopyU64, D: 136, A: 0),
            new(HpirOp.AddressOf, D: 128, A: 0), new(HpirOp.Call, A: 0),
            new(HpirOp.AddressOf, D: 128, A: 48), new(HpirOp.Call, A: 1),
            new(HpirOp.ConstU64, D: 144), new(HpirOp.ConstU8, D: 160, Immediate: 1)
        ]);
        Equal(8, 136); Equal(56, 136);
        foreach (int zero in new[] { 0, 32, 40, 48, 80, 88 }) Equal(zero, 144);
        Equal(16, 64); Equal(24, 72);
        foreach (int anchor in new[] { 16, 24 })
        {
            instructions.Add(new(HpirOp.EqU64, D: 168, A: anchor, B: 144));
            instructions.Add(new(HpirOp.ConstU8, D: 169, Immediate: 1));
            instructions.Add(new(HpirOp.XorU8, D: 168, A: 168, B: 169));
            instructions.Add(new(HpirOp.AndU8, D: 160, A: 160, B: 168));
        }
        instructions.AddRange([
            new(HpirOp.AddressOfStatic, D: 176, Immediate: 1), new(HpirOp.AddressOfStatic, D: 184, Immediate: 2),
            new(HpirOp.Call, D: 168, A: 2), new(HpirOp.AndU8, D: 160, A: 160, B: 168),
            new(HpirOp.Call, D: 168, A: 3), new(HpirOp.AndU8, D: 160, A: 160, B: 168)
        ]);
        instructions.Add(new(HpirOp.Return, A: 160));
        HpirImport literal = HpirPathImports.Create(HpirPathOp.FromLiteral, leftText: true, rightText: false);
        HpirImport text = HpirPathImports.Create(HpirPathOp.FromText, leftText: true, rightText: false);
        HpirImport equal = HpirStringImports.Create(HpirStringOp.Equal);
        string directory = Environment.CurrentDirectory;
        string home = Path.Combine(directory, "capture-home");
        HpirProgram program = new([
            new("path-capture-alias", 192, HpirWidth.U8, [], instructions.ToArray(),
                [new(~0, [128, 0]), new(~1, [128, 8]), new(~2, [16, 176]), new(~2, [24, 184])],
                [new(0, new SourceSpan("path-capture.hpir", 0, 1))])
        ], 0)
        {
            PathAnchors = true, Context = new(directory, home),
            TextLiterals = ["./λ😀/file", directory, home], TypeLiterals = [new(TypeKind.Number, -1), new(TypeKind.String, -1)], TypeCells = [0],
            Imports = authority ? [literal, text, equal, HpirPathImports.Create(HpirPathOp.SetWorkingDirectory, true, false)] : [literal, text, equal]
        };
        using var stream = new MemoryStream();
        HpirArtifact.WriteProduced(program, stream);
        stream.Position = 0;
        return HpirArtifact.ReadTrusted(stream);

        void Equal(int left, int right)
        {
            instructions.Add(new(HpirOp.EqU64, D: 168, A: left, B: right));
            instructions.Add(new(HpirOp.AndU8, D: 160, A: 160, B: 168));
        }
    }
}
