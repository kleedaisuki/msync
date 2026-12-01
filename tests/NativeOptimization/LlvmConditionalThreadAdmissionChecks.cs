using System.Reflection;
using Msync.Core;
using Msync.Core.Llvm;
using Msync.Optimization.Llvm;

internal static class LlvmConditionalThreadAdmissionChecks
{
    internal static int Run()
    {
        Type work = typeof(LlvmSimplifyCfg).GetNestedType("Work", BindingFlags.NonPublic)!;
        MethodInfo query = work.GetMethod("ConditionalThreadKnownPredecessorImpl", BindingFlags.Instance | BindingFlags.NonPublic)!;
        int checks = 0;
        foreach (string kind in new[] { "local", "loop-local", "parent", "phi" })
        {
            var context = new LlvmContext();
            var module = new LlvmModule("thread-admission", context);
            var function = LlvmFunction.Create(LlvmFunctionType.Get(LlvmType.GetVoidTy(context), [LlvmType.GetInt64Ty(context)]), LlvmLinkage.InternalLinkage, kind, module);
            var entry = new LlvmBasicBlock(context, "entry", function);
            var alternate = new LlvmBasicBlock(context, "alternate", function);
            var gate = new LlvmBasicBlock(context, "gate", function);
            var yes = new LlvmBasicBlock(context, "yes", function);
            var no = new LlvmBasicBlock(context, "no", function);
            var compare = new LlvmICmpInstruction(LlvmCmpPredicate.ICmpUlt,
                function.Arguments[0], LlvmConstantInt.Get(LlvmType.GetInt64Ty(context), 100));
            LlvmValue condition = compare;
            if (kind == "loop-local")
            {
                entry.Append(new LlvmUncondBrInstruction(gate));
                var induction = new LlvmPhiInstruction(LlvmType.GetInt64Ty(context));
                var increment = new LlvmBinaryOperator(LlvmOpcode.Add, induction,
                    LlvmConstantInt.Get(LlvmType.GetInt64Ty(context), 1));
                induction.AddIncoming(LlvmConstantInt.Get(LlvmType.GetInt64Ty(context), 0), entry);
                induction.AddIncoming(increment, alternate); gate.Append(induction);
                compare.DropAllReferences();
                compare = new(LlvmCmpPredicate.ICmpUlt, induction, function.Arguments[0]);
                gate.Append(compare); condition = compare;
                alternate.Append(increment); alternate.Append(new LlvmCondBrInstruction(compare, gate, no));
            }
            else if (kind == "local")
            {
                entry.Append(new LlvmCondBrInstruction(LlvmUndefValue.Get(LlvmType.GetInt1Ty(context)), gate, alternate));
                gate.Append(compare); alternate.Append(new LlvmReturnInstruction(context));
            }
            else
            {
                entry.Append(compare); entry.Append(new LlvmCondBrInstruction(compare, gate, alternate));
                alternate.Append(kind == "parent" ? new LlvmReturnInstruction(context) : new LlvmUncondBrInstruction(gate));
            }
            if (kind == "phi")
            {
                var phi = new LlvmPhiInstruction(LlvmType.GetInt1Ty(context));
                phi.AddIncoming(LlvmConstantInt.GetTrue(context), entry);
                phi.AddIncoming(LlvmConstantInt.GetFalse(context), alternate);
                gate.Append(phi); condition = phi;
            }
            var branch = new LlvmCondBrInstruction(condition, kind == "loop-local" ? alternate : yes, no); gate.Append(branch);
            yes.Append(new LlvmReturnInstruction(context)); no.Append(new LlvmReturnInstruction(context));
            var trace = new CompilationTrace(_ => { }, true);
            var owner = work.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Single()
                .Invoke([module.DataLayout, new LlvmTargetTransformInfo(module.DataLayout), null,
                    new LlvmSimplifyCfgOptions(), Array.Empty<LlvmWeakValueHandle>(), trace, new LlvmSimplifyCfgTuning()]);
            object? changed = query.Invoke(owner, [branch, false]);
            var metrics = (Dictionary<string, ulong>)work.GetField("Metrics", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(owner)!;
            if (kind is "local" or "loop-local")
            {
                Require(changed is false && metrics.GetValueOrDefault("conditional.thread.local_condition") == 1 &&
                    metrics.GetValueOrDefault("conditional.thread.no_known_edges") == 1 &&
                    metrics.GetValueOrDefault("conditional.thread.predecessor_queries") == 0 && branch.Parent == gate,
                    "A local non-PHI condition must reach the same no-known-edge decision without enumerating predecessors.");
            }
            else
            {
                Require(changed is null && metrics.GetValueOrDefault("conditional.thread.edges_threaded") == 1 &&
                    metrics.GetValueOrDefault("conditional.thread.local_condition") == 0,
                    "Moving a condition to its parent, or using constant local PHI inputs, must retain actual edge threading.");
                Require(kind == "phi" ? metrics.GetValueOrDefault("conditional.thread.phi_inputs") == 2
                    : metrics.GetValueOrDefault("conditional.thread.predecessor_edges") == 1,
                    "Admitted edge/PHI proofs must report the original inputs actually inspected.");
            }
        }
        return checks;

        void Require(bool condition, string message)
        {
            ++checks;
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
