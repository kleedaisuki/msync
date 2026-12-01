// SPDX-License-Identifier: Apache-2.0 WITH LLVM-exception
// LLVM a55e64432a516fd6507d3ecfba7407cfe425f940: SimplifyCFGOpt::simplifyOnce/run and llvm::simplifyCFG.
using Msync.Core.Llvm;

namespace Msync.Optimization.Llvm;

public static partial class LlvmSimplifyCfg
{
    public static bool SimplifyCFG(LlvmBasicBlock block, LlvmTargetTransformInfo targetInfo,
        LlvmDomTreeUpdater? updater = null, LlvmSimplifyCfgOptions? options = null,
        IReadOnlyList<LlvmWeakValueHandle>? loopHeaders = null, CompilationTrace? trace = null,
        LlvmSimplifyCfgTuning? tuning = null)
    {
        trace = trace?.Detail;
        var work = new Work(block.Module!.DataLayout, targetInfo, updater, options ?? new(),
            loopHeaders ?? [], trace, tuning ?? new());
        return work.RunBlock(block);
    }

    internal sealed partial class Work(LlvmDataLayout layout, LlvmTargetTransformInfo targetInfo,
        LlvmDomTreeUpdater? updater, LlvmSimplifyCfgOptions options, IReadOnlyList<LlvmWeakValueHandle> loopHeaders,
        CompilationTrace? trace, LlvmSimplifyCfgTuning tuning)
    {
        internal readonly LlvmDataLayout Layout = layout;
        internal readonly LlvmTargetTransformInfo TargetInfo = targetInfo;
        internal readonly LlvmDomTreeUpdater? DominatorUpdater = updater;
        internal readonly LlvmSimplifyCfgOptions Options = options;
        internal readonly IReadOnlyList<LlvmWeakValueHandle> LoopHeaders = loopHeaders;
        internal readonly CompilationTrace? Trace = trace;
        internal readonly LlvmSimplifyCfgTuning Tuning = tuning;
        internal readonly Dictionary<string, ulong>? Metrics = trace is null ? null : [];
        private bool resimplify;
        private LlvmTransformBuilder? dispatchBuilder;

        internal void Count(string key, ulong amount = 1)
        {
            if (Metrics is not null) Metrics[key] = Metrics.GetValueOrDefault(key) + amount;
        }
        private bool IsLoopHeader(LlvmBasicBlock block)
        {
            for (int i = 0; i < LoopHeaders.Count; ++i)
                if (ReferenceEquals(LoopHeaders[i].Value, block)) return true;
            return false;
        }
        private bool RequestResimplify() { resimplify = true; Count("resimplifications.requested"); return true; }
        internal bool RunBlock(LlvmBasicBlock block)
        {
            if (Trace is null) return Run(block);
            Metrics!.Clear();
            return Trace.MeasureDetailed("optimizer.llvm-simplifycfg.block",
                (Work: this, Block: block), static state => state.Work.Run(state.Block),
                attributes: Attributes(block.GetTerminator()), metrics: _ => Metrics!);
        }

        private bool Run(LlvmBasicBlock block)
        {
            bool changed = false;
            do { resimplify = false; Count("iterations"); changed |= SimplifyOnce(block); } while (resimplify);
            return changed;
        }
        private bool SimplifyOnce(LlvmBasicBlock block)
        {
            Count("blocks.visited");
            if (HasDeadPredecessors(block))
            {
                Count("blocks.deleted-unreachable");
                LlvmBasicBlockUtils.DeleteDeadBlock(block, DominatorUpdater, trace: Trace, metrics: Metrics);
                return true;
            }
            bool changed = LlvmLocalCfg.ConstantFoldTerminator(block, true, DominatorUpdater, Metrics);
            changed |= LlvmBasicBlockUtils.EliminateDuplicatePHINodes(block, Trace, Metrics);
            if (RemoveUndefIntroducingPredecessor(block)) return RequestResimplify();
            if (LlvmBasicBlockUtils.MergeBlockIntoPredecessor(block, DominatorUpdater, trace: Trace, metrics: Metrics))
            { Count("blocks.merged"); return true; }
            if (Tuning.SinkCommon && Options.SinkCommonInsts)
            {
                if (SinkCommonCodeFromPredecessors(block)) return true;
                if (SimplifyDuplicatePredecessors(block)) return true;
            }
            if (Options.SpeculateBlocks && block.FirstInstruction is LlvmPhiInstruction { IncomingCount: 2 } phi &&
                FoldTwoEntryPhi(phi)) return true;
            LlvmInstruction terminator = block.GetTerminator();
            return (terminator switch
            {
                LlvmUncondBrInstruction branch => SimplifyUncondBranch(branch, BuilderAt(branch)),
                LlvmCondBrInstruction branch => SimplifyCondBranch(branch, BuilderAt(branch)),
                LlvmSwitchInstruction @switch => SimplifySwitch(@switch, BuilderAt(@switch)),
                LlvmUnreachableInstruction unreachable => SimplifyUnreachable(unreachable),
                _ => false
            }) | changed;
        }

        private bool HasDeadPredecessors(LlvmBasicBlock block)
        {
            using var edges = LlvmDominatorTree.PredecessorEdges(block, Metrics).GetEnumerator();
            if (!edges.MoveNext()) return block != block.Parent!.BasicBlocks[0];
            return edges.Current == block && !edges.MoveNext();
        }

        private LlvmTransformBuilder BuilderAt(LlvmInstruction instruction)
        {
            if (dispatchBuilder is null)
            {
                Count("terminator.builders.created");
                return dispatchBuilder = new(instruction, Metrics);
            }
            dispatchBuilder.SetInsertPoint(instruction);
            Count("terminator.builders.reused");
            return dispatchBuilder;
        }
        private static LlvmInstruction FirstNonPhi(LlvmBasicBlock block)
        {
            LlvmInstruction instruction = block.FirstInstruction!;
            while (instruction is LlvmPhiInstruction) instruction = instruction.Next!;
            return instruction;
        }
        private LlvmBasicBlock? AllPredecessorsSameSource(LlvmBasicBlock block)
        {
            LlvmBasicBlock? common = null;
            foreach (LlvmBasicBlock predecessor in LlvmDominatorTree.PredecessorEdges(block, Metrics))
            {
                LlvmBasicBlock? source = LlvmBasicBlockUtils.GetSinglePredecessor(predecessor, Metrics);
                if (source is null || common is not null && common != source) return null;
                common = source;
            }
            return common;
        }
    }
}
