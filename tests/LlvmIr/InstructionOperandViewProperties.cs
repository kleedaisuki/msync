using Msync.Core.Llvm;
using Msync.Optimization.Llvm;

internal static class InstructionOperandViewProperties
{
    internal static int Run()
    {
        var context = new LlvmContext();
        var module = new LlvmModule("operand-view", context);
        var integer = LlvmType.GetInt64Ty(context);
        var pointer = LlvmPointerType.Get(context);
        var function = LlvmFunction.Create(LlvmFunctionType.Get(integer, [pointer, integer]),
            LlvmLinkage.InternalLinkage, "views", module);
        var block = new LlvmBasicBlock(context, "entry", function);
        var one = LlvmConstantInt.Get(integer, 1);
        var zero = LlvmConstantInt.Get(integer, 0);
        int checks = 0;
        Dictionary<string, ulong> metrics = [];
        var query = new LlvmInstructionSimplify.BinaryQuery(module.DataLayout, null, metrics);
        var gep = Add(new LlvmGetElementPtrInstruction(LlvmType.GetInt8Ty(context), function.Arguments[0],
            [function.Arguments[1]]));
        Require(Simplify(gep) is null && metrics.GetValueOrDefault("simplify.operands.instruction_views") == 1,
            "Ordinary GEP simplification uses the current instruction's indexed operand view.");
        Require(ReferenceEquals(LlvmInstructionSimplify.SimplifyInstructionWithOperands(gep,
            [function.Arguments[0], zero], query), function.Arguments[0]) &&
            ReferenceEquals(gep.GetIndex(0), function.Arguments[1]),
            "A replacement-operand query must read its supplied snapshot, without mutating or reading the original GEP index.");
        gep.SetOperand(1, zero);
        Require(ReferenceEquals(Simplify(gep), function.Arguments[0]),
            "A later normal query observes an in-place operand mutation rather than retaining the earlier view's values.");
        gep.SetOperand(1, function.Arguments[1]);
        var store = Add(new LlvmStoreInstruction(function.Arguments[1], function.Arguments[0]));
        metrics.Clear();
        Require(Simplify(store) is null && metrics.GetValueOrDefault("simplify.constant_operands.scratch.deferred") == 1 &&
            metrics.GetValueOrDefault("simplify.constant_operands.scratch.created") == 0,
            "A nonconstant fallback is rejected before creating constant-array scratch.");
        Require(LlvmInstructionSimplify.SimplifyInstructionWithOperands(store,
            [one, LlvmConstantPointerNull.Get(pointer)], query) is null &&
            metrics.GetValueOrDefault("simplify.constant_operands.scratch.created") == 1 &&
            ReferenceEquals(store.ValueOperand, function.Arguments[1]),
            "An all-constant replacement retains the folder's decision and leaves the original store untouched.");
        var pair = LlvmStructType.Get(context, [integer, integer]);
        var insert = Add(new LlvmInsertValueInstruction(LlvmPoisonValue.Get(pair), one, [1]));
        var extract = Add(new LlvmExtractValueInstruction(insert, [1]));
        SameAsSnapshot(insert);
        SameAsSnapshot(extract);
        Require(ReferenceEquals(Simplify(extract), one), "Aggregate extraction must still recover the inserted value.");
        var vector = LlvmFixedVectorType.Get(integer, 2);
        var element = Add(new LlvmInsertElementInstruction(LlvmConstant.GetNullValue(vector), one, zero));
        SameAsSnapshot(element);
        var load = Add(new LlvmLoadInstruction(integer, function.Arguments[0]));
        SameAsSnapshot(load);
        var callee = LlvmFunction.Create(LlvmFunctionType.Get(integer, [integer]), LlvmLinkage.ExternalLinkage,
            "callee", module);
        var call = Add(new LlvmCallInstruction(callee.FunctionType, callee, [function.Arguments[1]]));
        SameAsSnapshot(call);
        Require(LlvmInstructionSimplify.SimplifyInstructionWithOperands(call,
            [one, LlvmUndefValue.Get(pointer)], query) is LlvmPoisonValue && ReferenceEquals(call.CalledOperand, callee),
            "Replacement call operands keep their own final callee, including undefined-callee behavior.");
        var intrinsic = Add(LlvmIntrinsic.CreateIntrinsic(LlvmIntrinsicKind.CTPop, [one], module));
        SameAsSnapshot(intrinsic);
        Require(Simplify(intrinsic) is LlvmConstantInt result && result.IsOne,
            "Normal call views retain real intrinsic constant folding.");
        block.Append(new LlvmReturnInstruction(context, one));
        return checks;

        T Add<T>(T instruction) where T : LlvmInstruction { block.Append(instruction); return instruction; }
        LlvmValue? Simplify(LlvmInstruction instruction) => LlvmInstructionSimplify.SimplifyInstruction(instruction, metrics: metrics);
        void SameAsSnapshot(LlvmInstruction instruction)
        {
            var operands = instruction.Operands.Select(static value => value!).ToArray();
            var normal = Simplify(instruction);
            var snapshot = LlvmInstructionSimplify.SimplifyInstructionWithOperands(instruction, operands, query);
            Require(ReferenceEquals(normal, snapshot), "Normal read-only views retain the existing replacement-snapshot simplifier result.");
        }
        void Require(bool condition, string message) { Program.Require(condition, message); ++checks; }
    }
}
