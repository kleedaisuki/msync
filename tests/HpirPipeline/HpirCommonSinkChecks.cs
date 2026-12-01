using Msync.Compiler;
using Msync.Core;
using Msync.Core.Hpir;
using Msync.Core.Llvm;
using Msync.Hir;
using Msync.Optimization.Llvm;
using Msync.Runtime.Hpir;

internal static class HpirCommonSinkChecks
{
    internal static void Run()
    {
        foreach (bool chooseLeft in new[] { false, true })
        foreach (bool annotate in new[] { false, true }) Check(chooseLeft, annotate);
        Console.WriteLine("PASS common sinking retains pointer operand ABI through portable and bound HPIR execution");
    }

    private static void Check(bool chooseLeft, bool annotate)
    {
        var input = LlvmHirLowerer.Lower(Compiler.Analyze("7", "sink-operand-abi.msync"));
        var types = input.Types.ToList();
        int number = types.FindIndex(type => type.Kind == TypeKind.Number && type.Pointee < 0);
        int pointer = types.Count;
        types.Add(new(TypeKind.Never, Pointee: number));
        int operandView = pointer;
        if (annotate) { operandView = types.Count; types.Add(new(TypeKind.Never, Pointee: number)); }
        var context = input.Module.Context;
        var scalar = LlvmType.GetDoubleTy(context);
        var module = new LlvmModule("sink-operand-abi", context);
        var function = LlvmFunction.Create(LlvmFunctionType.Get(scalar, []), LlvmLinkage.InternalLinkage,
            "sink-operand-abi", module);
        var entry = new LlvmBasicBlock(context, "entry", function);
        var left = new LlvmBasicBlock(context, "left", function);
        var right = new LlvmBasicBlock(context, "right", function);
        var join = new LlvmBasicBlock(context, "join", function);
        var one = LlvmConstantInt.Get(LlvmType.GetInt64Ty(context), 1);
        var first = new LlvmAllocaInstruction(scalar, one) { LogicalType = pointer, AllocatedLogicalType = number };
        var second = new LlvmAllocaInstruction(scalar, one) { LogicalType = pointer, AllocatedLogicalType = number };
        entry.Append(first); entry.Append(second);
        entry.Append(new LlvmStoreInstruction(LlvmConstantFP.Get(context, new LlvmAPFloat(7)), first));
        entry.Append(new LlvmStoreInstruction(LlvmConstantFP.Get(context, new LlvmAPFloat(9)), second));
        entry.Append(new LlvmCondBrInstruction(LlvmConstantInt.GetBool(context, chooseLeft), left, right));
        var firstLoad = new LlvmLoadInstruction(scalar, first) { LogicalType = number };
        var secondLoad = new LlvmLoadInstruction(scalar, second) { LogicalType = number };
        if (annotate)
        {
            firstLoad.GetOperandUse(0).LogicalType = operandView;
            secondLoad.GetOperandUse(0).LogicalType = operandView;
        }
        left.Append(firstLoad); left.Append(new LlvmUncondBrInstruction(join));
        right.Append(secondLoad); right.Append(new LlvmUncondBrInstruction(join));
        var result = new LlvmPhiInstruction(scalar, 2) { LogicalType = number };
        result.AddIncoming(firstLoad, left); result.AddIncoming(secondLoad, right);
        join.Append(result); join.Append(new LlvmReturnInstruction(context, result));
        List<CompilationObservation> observations = [];
        var trace = new CompilationTrace(observations.Add, includeOptimizerPasses: true);
        Require(LlvmSimplifyCfg.SimplifyCFG(join, new(module.DataLayout),
            options: new() { SinkCommonInsts = true, SpeculateBlocks = false }, trace: trace),
            "Common sinking must transform the two actual predecessor loads.");
        var pointerPhi = join.Instructions.OfType<LlvmPhiInstruction>().Single(phi => phi.Type.IsPointerTy());
        Require(pointerPhi.LogicalType == operandView && Enumerable.Range(0, pointerPhi.IncomingCount)
            .All(index => pointerPhi.GetOperandUse(index).LogicalType == operandView),
            "The sunk address PHI and incoming operands must retain their originating ABI.");
        Require(join.Instructions.OfType<LlvmLoadInstruction>().Count() == 1,
            "The fixture must exercise actual common-load sinking.");
        var observation = observations.Single(item => item.Name == "optimizer.llvm-simplifycfg.sink-common-code");
        Require(observation.Metrics is { } metrics && metrics.GetValueOrDefault("sink.scratch.created") == 1
            && metrics.GetValueOrDefault("sink.instruction_group_sunk") == 1,
            "The admitted sink must report scratch creation and its actual rewrite.");
        var graph = input with
        {
            Module = module, Entry = function, Types = types,
            SourceFunctions = new Dictionary<LlvmFunction, LlvmSourceFunctionInfo> { [function] = new(0, number) }
        };
        HpirProgram portable = Cycle(LlvmHpirLowerer.Lower(graph));
        HpirProgram linked = HpirBinding.Prepare(portable, new(Environment.CurrentDirectory, Environment.CurrentDirectory));
        HpirProgram bound = Cycle(linked);
        foreach (var program in new[] { linked, bound })
            Require(BitConverter.UInt64BitsToDouble(HpirExecutor.Run(program)) == (chooseLeft ? 7 : 9),
                "Portable and bound HPIR must load the selected original location after sinking.");
    }

    private static HpirProgram Cycle(HpirProgram program)
    {
        using MemoryStream stream = new();
        HpirArtifact.WriteProduced(program, stream);
        stream.Position = 0;
        return HpirArtifact.ReadTrusted(stream);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
