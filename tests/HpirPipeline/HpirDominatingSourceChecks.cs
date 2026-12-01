using Msync.Core.Llvm;
using Msync.Optimization.Llvm;

internal static class HpirDominatingSourceChecks
{
    internal static int Run()
    {
        var context = new LlvmContext();
        var module = new LlvmModule("dominating-sources", context);
        var integer = LlvmType.GetInt64Ty(context);
        var address0 = LlvmType.GetPointerTy(context);
        var address1 = LlvmType.GetPointerTy(context, 1);
        var zero = LlvmConstantInt.Get(integer, 0);
        var one = LlvmConstantInt.Get(integer, 1);
        var accesses = Function("memory", [address0, address1, integer]);
        var entry = new LlvmBasicBlock(context, "entry", accesses);
        entry.Append(new LlvmLoadInstruction(integer, accesses.Arguments[0]));
        entry.Append(new LlvmLoadInstruction(integer, accesses.Arguments[1]));
        entry.Append(new LlvmBinaryOperator(LlvmOpcode.UDiv, one, accesses.Arguments[2]));
        var result = new LlvmReturnInstruction(context, zero);
        entry.Append(result);
        var tree = new LlvmDominatorTree(accesses);
        Require(Known(accesses.Arguments[0], result, tree), "A dominating address-zero load proves its pointer nonzero.");
        Require(!Known(accesses.Arguments[1], result, tree), "A dominating non-address-zero load alone does not prove its pointer nonzero.");
        Require(Known(accesses.Arguments[2], result, tree), "A dominating division proves its denominator nonzero.");

        foreach (bool useTrunc in new[] { false, true })
        {
            var branchFunction = Function(useTrunc ? "trunc" : "reverse-compare", [integer]);
            var from = new LlvmBasicBlock(context, "entry", branchFunction);
            var yes = new LlvmBasicBlock(context, "yes", branchFunction);
            var no = new LlvmBasicBlock(context, "no", branchFunction);
            LlvmArgument operand = branchFunction.Arguments[0];
            LlvmInstruction condition = useTrunc
                ? new LlvmCastInstruction(LlvmOpcode.Trunc, operand, LlvmType.GetInt1Ty(context))
                : new LlvmICmpInstruction(LlvmCmpPredicate.ICmpEq, zero, operand);
            from.Append(condition);
            from.Append(new LlvmCondBrInstruction(condition, yes, no));
            yes.Append(new LlvmReturnInstruction(context, one));
            no.Append(new LlvmReturnInstruction(context, zero));
            tree = new LlvmDominatorTree(branchFunction);
            Require(Known(operand, yes.GetTerminator(), tree) == useTrunc &&
                Known(operand, no.GetTerminator(), tree) != useTrunc,
                "The nonzero proof must follow the correct branch polarity for truncation and the reversed compare.");
        }
        return 7;

        LlvmFunction Function(string name, LlvmType[] args) =>
            LlvmFunction.Create(LlvmFunctionType.Get(integer, args), LlvmLinkage.InternalLinkage, name, module);
        static bool Known(LlvmValue value, LlvmInstruction location, LlvmDominatorTree dominators) =>
            LlvmKnownBitsAnalysis.IsKnownNonZero(value, context: location, tree: dominators);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
