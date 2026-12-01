using Msync.Core;
using Msync.Core.Llvm;
using Msync.Optimization.Llvm;

internal static class LlvmSccpCfgChangeChecks
{
    private sealed record EdgeShape(LlvmBasicBlock Block, LlvmBasicBlock[] Successors);

    internal static int Run()
    {
        int checks = 0;
        Require(typeof(LlvmSccp).GetMethods().Count(method => method.Name == "Run") == 1,
            "The existing Run name must remain unique for method-group/reflection callers.");
        Func<LlvmFunction, CompilationTrace?, bool> legacy = LlvmSccp.Run;
        var (constant, entry, left, right) = Branch("constant-value-only");
        var integer = LlvmType.GetInt32Ty(constant.Context);
        var add = new LlvmBinaryOperator(LlvmOpcode.Add, LlvmConstantInt.Get(integer, 20), LlvmConstantInt.Get(integer, 22));
        entry.Append(add); entry.Append(new LlvmCondBrInstruction(constant.Arguments[0], left, right));
        left.Append(new LlvmReturnInstruction(constant.Context, add));
        right.Append(new LlvmReturnInstruction(constant.Context, add));
        var valueResult = Check(constant, changed: true, cfgChanged: false);
        Require(add.Parent is null && left.GetTerminator() is LlvmReturnInstruction { ReturnValue: LlvmConstantInt result } && result.Value.GetZExtValue() == 42,
            "Constant-value replacement must happen while the original CFG and dominator tree remain valid.");
        Require(valueResult.GetValueOrDefault("rewrite.constants") == 1, "The value-only counterfactual must perform an actual constant rewrite.");

        var (unknown, unknownEntry, unknownLeft, unknownRight) = Branch("unknown-condition");
        unknownEntry.Append(new LlvmCondBrInstruction(unknown.Arguments[0], unknownLeft, unknownRight));
        unknownLeft.Append(new LlvmReturnInstruction(unknown.Context, LlvmConstantInt.Get(LlvmType.GetInt32Ty(unknown.Context), 1)));
        unknownRight.Append(new LlvmReturnInstruction(unknown.Context, LlvmConstantInt.Get(LlvmType.GetInt32Ty(unknown.Context), 2)));
        Check(unknown, changed: false, cfgChanged: false);
        Require(!legacy(unknown, null), "The legacy Run delegate keeps its unchanged-result contract.");

        var context = new LlvmContext();
        var deadFunction = Function(context, "disconnected-dead-block", LlvmType.GetVoidTy(context));
        var live = new LlvmBasicBlock(context, "live", deadFunction); var dead = new LlvmBasicBlock(context, "dead", deadFunction);
        live.Append(new LlvmReturnInstruction(context)); dead.Append(new LlvmReturnInstruction(context));
        var deadResult = Check(deadFunction, changed: true, cfgChanged: true);
        Require(dead.Parent is null && deadResult.GetValueOrDefault("rewrite.blocks_removed") == 1,
            "Deleting a disconnected block must invalidate CFG analysis even without pruning a live branch.");

        var (branch, branchEntry, yes, no) = Branch("constant-condition");
        branchEntry.Append(new LlvmCondBrInstruction(LlvmConstantInt.GetTrue(branch.Context), yes, no));
        yes.Append(new LlvmReturnInstruction(branch.Context, LlvmConstantInt.Get(LlvmType.GetInt32Ty(branch.Context), 1)));
        no.Append(new LlvmReturnInstruction(branch.Context, LlvmConstantInt.Get(LlvmType.GetInt32Ty(branch.Context), 2)));
        var edgeResult = Check(branch, changed: true, cfgChanged: true);
        Require(branchEntry.GetTerminator() is LlvmUncondBrInstruction && edgeResult.GetValueOrDefault("rewrite.branch_to_unconditional") == 1,
            "Replacing a conditional terminator with its feasible branch must report CFG mutation.");
        Check(branch, changed: false, cfgChanged: false);

        var parallel = Function(new(), "parallel-constant-condition", null);
        var parallelEntry = new LlvmBasicBlock(parallel.Context, "entry", parallel);
        var parallelExit = new LlvmBasicBlock(parallel.Context, "exit", parallel);
        parallelEntry.Append(new LlvmCondBrInstruction(LlvmConstantInt.GetTrue(parallel.Context), parallelExit, parallelExit));
        parallelExit.Append(new LlvmReturnInstruction(parallel.Context));
        Check(parallel, changed: false, cfgChanged: false);
        Require(parallelEntry.GetTerminator().SuccessorCount == 2,
            "The flag follows actual producer mutations, not merely a constant condition or feasible destination set.");

        var switchContext = new LlvmContext();
        var switchFunction = Function(switchContext, "range-switch-prune", LlvmType.GetVoidTy(switchContext), LlvmType.GetInt32Ty(switchContext));
        var switchEntry = new LlvmBasicBlock(switchContext, "entry", switchFunction);
        var zero = new LlvmBasicBlock(switchContext, "zero", switchFunction);
        var one = new LlvmBasicBlock(switchContext, "one", switchFunction);
        var join = new LlvmBasicBlock(switchContext, "join", switchFunction);
        var mask = new LlvmBinaryOperator(LlvmOpcode.And, switchFunction.Arguments[0], LlvmConstantInt.Get(LlvmType.GetInt32Ty(switchContext), 1));
        var selection = new LlvmSwitchInstruction(mask, join, 3);
        selection.AddCase(LlvmConstantInt.Get(LlvmType.GetInt32Ty(switchContext), 0), zero);
        selection.AddCase(LlvmConstantInt.Get(LlvmType.GetInt32Ty(switchContext), 1), one);
        selection.AddCase(LlvmConstantInt.Get(LlvmType.GetInt32Ty(switchContext), 2), join);
        switchEntry.Append(mask); switchEntry.Append(selection);
        zero.Append(new LlvmUncondBrInstruction(join)); one.Append(new LlvmUncondBrInstruction(join)); join.Append(new LlvmReturnInstruction(switchContext));
        var switchResult = Check(switchFunction, changed: true, cfgChanged: true);
        Require(selection.CaseCount == 2 && switchFunction.BasicBlocks.Count == 5 && join.Parent == switchFunction &&
            switchResult.GetValueOrDefault("rewrite.blocks_removed") == 0 &&
            switchResult.GetValueOrDefault("rewrite.switch_cases_removed") == 1 &&
            switchResult.GetValueOrDefault("rewrite.switch_default_to_unreachable") == 1,
            "Range-driven switch pruning must flag its changed cases/default/new block even when every original block survives.");
        return checks;

        IReadOnlyDictionary<string, ulong> Check(LlvmFunction function, bool changed, bool cfgChanged)
        {
            var before = Shape(function);
            var tree = new LlvmDominatorTree(function);
            List<CompilationObservation> observations = [];
            bool actual = LlvmSccp.RunWithCfgChanges(function, out bool actualCfg, new(observations.Add, true));
            var metrics = observations.Single(row => row.Name == "optimizer.pass.llvm-sccp").Metrics!;
            Require(actual == changed && actualCfg == cfgChanged && metrics.ContainsKey("rewrite.cfg_changed") &&
                metrics["rewrite.cfg_changed"] == (cfgChanged ? 1UL : 0UL), "Return value, producer CFG flag and owning phase telemetry must agree.");
            bool same = SameShape(before, Shape(function));
            Require(same == !cfgChanged, "The mutation flag must distinguish actual block/edge topology changes from value rewrites.");
            if (actualCfg) return metrics;
            var expected = new LlvmDominatorTree(function);
            foreach (var a in function.BasicBlocks)
            {
                Require(ReferenceEquals(tree.GetNode(a)?.IDom?.Block, expected.GetNode(a)?.IDom?.Block), "CFG-preserving SCCP retains exact immediate dominators.");
                foreach (var b in function.BasicBlocks) Require(tree.Dominates(a, b) == expected.Dominates(a, b), "A reused pre-SCCP tree must match fresh construction for every pair.");
            }
            return metrics;
        }

        void Require(bool condition, string message)
        {
            ++checks;
            if (!condition) throw new InvalidOperationException(message);
        }
    }

    private static EdgeShape[] Shape(LlvmFunction function) => function.BasicBlocks
        .Select(block => new EdgeShape(block, block.GetTerminator().Successors.ToArray())).ToArray();
    private static bool SameShape(EdgeShape[] before, EdgeShape[] after) => before.Length == after.Length &&
        before.Zip(after).All(pair => pair.First.Block == pair.Second.Block && pair.First.Successors.SequenceEqual(pair.Second.Successors));
    private static LlvmFunction Function(LlvmContext context, string name, LlvmType? result, LlvmType? parameter = null) =>
        LlvmFunction.Create(LlvmFunctionType.Get(result ?? LlvmType.GetVoidTy(context), parameter is null ? [] : [parameter]), LlvmLinkage.InternalLinkage, name);
    private static (LlvmFunction Function, LlvmBasicBlock Entry, LlvmBasicBlock Left, LlvmBasicBlock Right) Branch(string name)
    {
        var context = new LlvmContext();
        var function = Function(context, name, LlvmType.GetInt32Ty(context), LlvmType.GetInt1Ty(context));
        return (function, new(context, "entry", function), new(context, "left", function), new(context, "right", function));
    }
}
