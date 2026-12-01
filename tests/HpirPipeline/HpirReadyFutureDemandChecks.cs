using Msync.Core;
using Msync.Core.Hpir;
using Msync.Runtime;
using Msync.Runtime.Hpir;

internal static class HpirReadyFutureDemandChecks
{
    internal static void Run()
    {
        HpirProgram program = Load(new([
            new("ready-future-layout", 120, HpirWidth.U8, [],
            [
                new(HpirOp.ConstU64, D: 0, Immediate: unchecked((long)0xfff8000012345678)),
                new(HpirOp.Call, D: 8, A: 0),
                new(HpirOp.OffsetPointer, D: 16, A: 8, Immediate: HpirFuture.PayloadOffset),
                new(HpirOp.CopyU64, D: ~16, A: 0),
                new(HpirOp.Call, D: 24, A: 1),
                new(HpirOp.EqU64, D: 32, A: 24, B: 0),
                new(HpirOp.ConstU64, D: 40, Immediate: 0),
                new(HpirOp.ConstU64, D: 48, Immediate: long.MinValue),
                new(HpirOp.Call, D: 56, A: 2),
                new(HpirOp.EqU64, D: 64, A: 56, B: 48),
                new(HpirOp.Call, D: 72, A: 3),
                new(HpirOp.OffsetPointer, D: 80, A: 72, Immediate: HpirFuture.PayloadOffset),
                new(HpirOp.ConstU8, D: 88, Immediate: 1),
                new(HpirOp.CopyU8, D: ~80, A: 88),
                new(HpirOp.Call, D: 96, A: 4),
                new(HpirOp.Call, D: 104, A: 5),
                new(HpirOp.AndU8, D: 112, A: 32, B: 64),
                new(HpirOp.AndU8, D: 112, A: 112, B: 96),
                new(HpirOp.AndU8, D: 112, A: 112, B: 104),
                new(HpirOp.Return, A: 112)
            ],
            [new(~0, []), new(~1, [8]), new(~2, [40, 48]), new(~3, []), new(~4, [72]), new(~5, [40, 88])],
            [new(0, new SourceSpan("ready-future-layout.hpir", 0, 1))])
        ], 0)
        {
            Layouts = [HpirFuture.CompletionLayout<double>(), HpirFuture.CompletionLayout<byte>()],
            Imports =
            [
                new(HpirService.AllocateObject, 0, HpirWidth.U64, []),
                HpirFutureImports.Demand(HpirWidth.U64),
                HpirFutureImports.Demand(HpirWidth.U64, HpirFutureInput.Either),
                new(HpirService.AllocateObject, 1, HpirWidth.U64, []),
                HpirFutureImports.Demand(HpirWidth.U8),
                HpirFutureImports.Demand(HpirWidth.U8, HpirFutureInput.Either)
            ]
        });
        if (HpirExecutor.Run(program) != 1)
            throw new InvalidOperationException("Physical ready demands changed Number bits or Bool payloads.");
        if (HpirMachineImage.IsSupported) Check(program, llvm: false);
        if (HpirLlvmJit.IsSupported) Check(program, llvm: true);
    }

    private static void Check(HpirProgram program, bool llvm)
    {
        var profile = new RuntimeProfile(instructionSites: true);
        using var machine = HpirMachineImage.Compile(program, observe: true, useLlvm: llvm);
        if (HpirExecutor.RunMachineCandidate(machine, new() { Profile = profile }) != 1)
            throw new InvalidOperationException("Machine ready demands changed Number bits or Bool payloads.");
        var observations = profile.Drain();
        if (observations.Where(item => item.Name == "vm.native" && item.Attributes["native.name"] == "FutureDemand")
                .Sum(item => (long)item.Metrics["machine_inline_calls"]) != 4
            || observations.Where(item => item.Name == "vm.function")
                .Sum(item => (long)item.Metrics["future_demands_ready"]) != 4)
            throw new InvalidOperationException("Ready demand machine paths lost source-attributed call and outcome census.");
    }

    private static HpirProgram Load(HpirProgram program)
    {
        using var stream = new MemoryStream();
        HpirArtifact.WriteProduced(program, stream);
        stream.Position = 0;
        return HpirArtifact.ReadTrusted(stream);
    }
}
