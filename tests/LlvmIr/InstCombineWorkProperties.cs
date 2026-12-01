using Msync.Core.Llvm;
using Msync.Optimization.Llvm;

internal static class InstCombineWorkProperties
{
    internal static int Run()
    {
        CallArgumentAdmission();
        PoisonSingleton();
        PoisonPropagation();
        PoisonControlFlow();
        PoisonScanBudget();
        return 9;
    }

    private static void CallArgumentAdmission()
    {
        var (module, function, block) = Create("calls");
        var integer = LlvmType.GetInt64Ty(module.Context);
        var signature = LlvmFunctionType.Get(integer, [integer]);
        var target = LlvmFunction.Create(signature, LlvmLinkage.ExternalLinkage, "callee", module);
        var call = new LlvmCallInstruction(signature, target, [function.Arguments[1]]);
        block.Append(call);
        Dictionary<string, ulong> metrics = [];
        var query = new LlvmInstructionSimplify.BinaryQuery(module.DataLayout, call, metrics);
        Program.Require(LlvmInstructionSimplify.SimplifyCall(call, query) is null &&
            metrics.GetValueOrDefault("simplify.call.argument_view") == 1 &&
            metrics.GetValueOrDefault("simplify.call.arguments.deferred") == 1 &&
            metrics.GetValueOrDefault("simplify.call.arguments.materialized") == 0,
            "An ordinary direct call uses its indexed arguments without materializing simplifier scratch.");
        call.TailCallKind = LlvmTailCallKind.MustTail;
        Program.Require(LlvmInstructionSimplify.SimplifyCall(call, query) is null,
            "Musttail admission retains the original no-simplification rule.");
        var undefined = new LlvmCallInstruction(signature,
            LlvmUndefValue.Get(LlvmPointerType.Get(module.Context)), [function.Arguments[1]]);
        block.Append(undefined);
        Program.Require(LlvmInstructionSimplify.SimplifyCall(undefined, query) is LlvmPoisonValue,
            "An undefined callee retains poison simplification without argument scratch.");
        var intrinsic = LlvmIntrinsic.CreateIntrinsic(LlvmIntrinsicKind.CTPop,
            [LlvmConstantInt.Get(integer, 7)], module);
        block.Append(intrinsic);
        Program.Require(LlvmInstructionSimplify.SimplifyCall(intrinsic, query) is LlvmConstantInt value &&
            value.Value.GetZExtValue() == 3 && metrics.GetValueOrDefault("simplify.call.arguments.materialized") == 1,
            "An admitted intrinsic materializes its real argument array and retains constant folding.");
    }

    private static void PoisonSingleton()
    {
        var (module, function, block) = Create("singleton");
        block.Append(new LlvmLoadInstruction(LlvmType.GetInt64Ty(module.Context), function.Arguments[0]));
        Dictionary<string, ulong> metrics = [];
        Program.Require(LlvmValueTracking.ProgramUndefinedIfPoison(function.Arguments[0], metrics) &&
            metrics.GetValueOrDefault("value_tracking.poison.ub_scan_queries") == 1 &&
            metrics.GetValueOrDefault("value_tracking.poison.ub_scan_poison_sets.created") == 0 &&
            metrics.GetValueOrDefault("value_tracking.poison.ub_scan_block_sets.created") == 0,
            "A directly consumed poison root needs neither propagation nor block-cycle scratch.");
    }

    private static void PoisonPropagation()
    {
        var (module, function, block) = Create("propagation");
        var integer = LlvmType.GetInt64Ty(module.Context);
        var selected = new LlvmSelectInstruction(LlvmConstantInt.GetTrue(module.Context),
            function.Arguments[1], function.Arguments[1]);
        block.Append(selected);
        block.Append(new LlvmBinaryOperator(LlvmOpcode.UDiv, LlvmConstantInt.Get(integer, 10), selected));
        Dictionary<string, ulong> metrics = [];
        Program.Require(LlvmValueTracking.ProgramUndefinedIfPoison(function.Arguments[1], metrics) &&
            metrics.GetValueOrDefault("value_tracking.poison.ub_scan_poison_sets.created") == 1 &&
            metrics.GetValueOrDefault("value_tracking.poison.ub_scan_propagated") == 1,
            "A select with two poison arms propagates poison and creates the additional-value set on demand.");
    }

    private static void PoisonControlFlow()
    {
        var (module, function, entry) = Create("cycle");
        var second = new LlvmBasicBlock(module.Context, "second", function);
        var third = new LlvmBasicBlock(module.Context, "third", function);
        entry.Append(new LlvmUncondBrInstruction(second));
        second.Append(new LlvmUncondBrInstruction(third));
        third.Append(new LlvmUncondBrInstruction(second));
        Dictionary<string, ulong> metrics = [];
        Program.Require(!LlvmValueTracking.ProgramUndefinedIfPoison(function.Arguments[0], metrics) &&
            metrics.GetValueOrDefault("value_tracking.poison.ub_scan_block_sets.created") == 1 &&
            metrics.GetValueOrDefault("value_tracking.poison.ub_scan_instructions") == 3,
            "A cycle not containing the initial block stops at the original repeated-block boundary.");
    }

    private static void PoisonScanBudget()
    {
        var (module, function, block) = Create("budget");
        var integer = LlvmType.GetInt64Ty(module.Context);
        var one = LlvmConstantInt.Get(integer, 1);
        for (int index = 0; index < 31; ++index)
            block.Append(new LlvmBinaryOperator(LlvmOpcode.Add, one, one));
        block.Append(new LlvmLoadInstruction(integer, function.Arguments[0]));
        Dictionary<string, ulong> metrics = [];
        Program.Require(!LlvmValueTracking.ProgramUndefinedIfPoison(function.Arguments[0], metrics) &&
            metrics.GetValueOrDefault("value_tracking.poison.ub_scan_instructions") == 31 &&
            metrics.GetValueOrDefault("value_tracking.poison.ub_scan_limit") == 1,
            "The original pre-decrement budget must stop before examining the thirty-second instruction.");
        block.FirstInstruction!.EraseFromParent();
        Program.Require(LlvmValueTracking.ProgramUndefinedIfPoison(function.Arguments[0], null),
            "A UB consumer within the original scan budget remains a positive proof.");
    }

    private static (LlvmModule Module, LlvmFunction Function, LlvmBasicBlock Entry) Create(string name)
    {
        var context = new LlvmContext();
        var module = new LlvmModule(name, context);
        var pointer = LlvmPointerType.Get(context);
        var function = LlvmFunction.Create(LlvmFunctionType.Get(LlvmType.GetInt64Ty(context),
            [pointer, LlvmType.GetInt64Ty(context)]), LlvmLinkage.InternalLinkage, name, module);
        return (module, function, new LlvmBasicBlock(context, "entry", function));
    }
}
