// SPDX-License-Identifier: Apache-2.0 WITH LLVM-exception
// LLVM a55e64432a516fd6507d3ecfba7407cfe425f940:
// Utils/SimplifyCFG.cpp hoistCommonCodeFromSuccessors and reordering helpers.
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Msync.Core.Llvm;

namespace Msync.Optimization.Llvm;

public static partial class LlvmSimplifyCfg
{
    internal sealed partial class Work
    {
        [Flags]
        private enum HoistSkipFlags : byte { None = 0, ReadMemory = 1, SideEffect = 2, ImplicitControlFlow = 4 }

        private struct HoistSuccessorCursor(LlvmInstruction instruction)
        {
            internal LlvmInstruction Instruction = instruction;
            internal HoistSkipFlags Skipped;
        }

        [InlineArray(2)]
        private struct HoistPair<T>
        {
            private T first;
        }

        private bool HoistCommonCodeFromSuccessors(LlvmInstruction terminator, bool allInstructionsEqualOnly,
            bool provedSinglePredecessors = false)
        {
            if (Trace is null) return HoistCommonCode(terminator, allInstructionsEqualOnly, provedSinglePredecessors);
            return Trace.MeasureDetailed("optimizer.llvm-simplifycfg.hoist-common",
                (Self: this, Terminator: terminator, AllEqual: allInstructionsEqualOnly, Proved: provedSinglePredecessors),
                static state => state.Self.HoistCommonCode(state.Terminator, state.AllEqual, state.Proved),
                attributes: Attributes(terminator));
        }

        private bool HoistCommonCode(LlvmInstruction terminator, bool allInstructionsEqualOnly,
            bool provedSinglePredecessors)
        {
            Count("hoist.queries");
            int edgeCount = terminator.SuccessorCount;
            if (edgeCount < 2) return HoistRetained("less-than-two-successors");
            Count("hoist.successor-edges", (ulong)edgeCount);
            HoistPair<LlvmBasicBlock> pair = default;
            scoped ReadOnlySpan<LlvmBasicBlock> successors;
            if (edgeCount == 2)
            {
                pair[0] = terminator.GetSuccessor(0);
                pair[1] = terminator.GetSuccessor(1);
                successors = ((ReadOnlySpan<LlvmBasicBlock>)pair)[..(pair[0] == pair[1] ? 1 : 2)];
                Count("hoist.successors.inline");
            }
            else
            {
                successors = CollectionsMarshal.AsSpan(UniqueHoistSuccessors(terminator));
                Count("hoist.successors.general");
            }
            Count("hoist.successors.unique", (ulong)successors.Length);
            HoistPair<HoistSuccessorCursor> inline = default;
            Span<HoistSuccessorCursor> cursors = successors.Length <= 2
                ? ((Span<HoistSuccessorCursor>)inline)[..successors.Length] : new HoistSuccessorCursor[successors.Length];
            int index = 0;
            foreach (LlvmBasicBlock successor in successors)
            {
                Count("hoist.successors.visited");
                // A conditional owner has just checked the strictly stronger
                // single-edge predicate. No CFG mutation intervenes.
                if (provedSinglePredecessors)
                    Count("hoist.predecessors.reused");
                else if (LlvmBasicBlockUtils.GetUniquePredecessor(successor, Metrics) is null &&
                    successor.FirstInstruction is not LlvmUnreachableInstruction)
                    return HoistRetained("multiple-predecessors");
                if (successor.FirstInstruction is LlvmPhiInstruction) return HoistRetained("successor-phi");
                cursors[index++] = new(successor.FirstInstruction!);
            }
            if (allInstructionsEqualOnly && !AllSuccessorInstructionsEqual(successors))
                return HoistRetained("not-all-instructions-equal");
            if (cursors.Length > 2)
            {
                int reachable = 0;
                foreach (HoistSuccessorCursor cursor in cursors)
                    if (cursor.Instruction is not LlvmUnreachableInstruction) cursors[reachable++] = cursor;
                if (reachable != cursors.Length) Count("hoist.unreachable-cursors.filtered", (ulong)(cursors.Length - reachable));
                if (reachable < 2) return HoistRetained("less-than-two-reachable-successors");
                cursors = cursors[..reachable];
            }
            return HoistCommonLockstep(terminator, successors, cursors);
        }

        private static List<LlvmBasicBlock> UniqueHoistSuccessors(LlvmInstruction terminator)
        {
            List<LlvmBasicBlock> successors = [];
            HashSet<LlvmBasicBlock> seen = [];
            foreach (LlvmBasicBlock successor in terminator.Successors)
                if (seen.Add(successor)) successors.Add(successor);
            return successors;
        }

        private bool HoistCommonLockstep(LlvmInstruction terminator, ReadOnlySpan<LlvmBasicBlock> successors,
            Span<HoistSuccessorCursor> cursors)
        {
            bool changed = false;
            uint skipped = 0;
            for (;;)
            {
                LlvmInstruction first = cursors[0].Instruction;
                bool identical = true;
                bool hasTerminator = first.IsTerminator;
                for (int index = 1; index < cursors.Length; ++index)
                {
                    LlvmInstruction other = cursors[index].Instruction;
                    Count("hoist.lockstep.comparisons");
                    hasTerminator |= other.IsTerminator;
                    if (identical && !AreIdenticalUpToCommutativity(first, other)) identical = false;
                }
                if (hasTerminator)
                {
                    if (skipped != 0 || !identical)
                    {
                        Count("hoist.terminator.retained");
                        return changed;
                    }
                    return HoistSuccessorIdenticalTerminator(terminator, first, cursors[1..], successors) || changed;
                }
                if (identical) identical = CanHoistLockstep(cursors);
                if (identical && first is LlvmCallInstruction { TailCallKind: LlvmTailCallKind.MustTail })
                {
                    identical = skipped == 0 && AllHoistCursorsReturn(cursors);
                    if (!identical) Count("hoist.musttail.retained");
                }
                if (identical)
                {
                    HoistLockstep(terminator, cursors);
                    if (!changed) Count("hoist.common-code", (ulong)cursors.Length);
                    changed = true;
                    Count("hoist.instructions", (ulong)cursors.Length);
                    continue;
                }
                if (skipped >= Tuning.HoistCommonSkipLimit)
                { Count("hoist.skip-limit"); return changed; }
                foreach (ref HoistSuccessorCursor cursor in cursors)
                {
                    LlvmInstruction current = cursor.Instruction;
                    cursor.Instruction = current.Next!;
                    cursor.Skipped |= SkippedInstructionFlags(current);
                }
                ++skipped;
                Count("hoist.lockstep.skipped");
            }
        }

        private static bool AllHoistCursorsReturn(ReadOnlySpan<HoistSuccessorCursor> cursors)
        {
            foreach (HoistSuccessorCursor cursor in cursors)
                if (cursor.Instruction.Next is not LlvmReturnInstruction) return false;
            return true;
        }

        private bool CanHoistLockstep(ReadOnlySpan<HoistSuccessorCursor> cursors)
        {
            LlvmInstruction first = cursors[0].Instruction;
            if (!IsSafeToHoistInstruction(first, cursors[0].Skipped)) return false;
            for (int index = 1; index < cursors.Length; ++index)
                if (!IsSafeToHoistInstruction(cursors[index].Instruction, cursors[index].Skipped) ||
                    !ShouldHoistCommonInstructions(first, cursors[index].Instruction)) return false;
            return true;
        }

        private void HoistLockstep(LlvmInstruction terminator, Span<HoistSuccessorCursor> cursors)
        {
            LlvmInstruction first = cursors[0].Instruction;
            cursors[0].Instruction = first.Next!;
            first.RemoveFromParent();
            terminator.Parent!.InsertBefore(first, terminator);
            for (int index = 1; index < cursors.Length; ++index)
            {
                LlvmInstruction other = cursors[index].Instruction;
                cursors[index].Instruction = other.Next!;
                Debug.Assert(other != first);
                if (!other.UseEmpty) other.ReplaceAllUsesWith(first);
                LlvmLocal.CombineMetadataForCse(first, other, doesMove: true, Metrics);
                first.AndIRFlags(other);
                if (first is LlvmCallBase call)
                {
                    bool intersected = call.TryIntersectAttributes((LlvmCallBase)other);
                    Debug.Assert(intersected);
                }
                other.EraseFromParent();
            }
            HoistSkipFlags skipped = HoistSkipFlags.None;
            foreach (HoistSuccessorCursor cursor in cursors) skipped |= cursor.Skipped;
            if ((skipped & HoistSkipFlags.ImplicitControlFlow) != 0)
            {
                // Current call attributes only model function properties, not
                // UB-implying parameter/return attrs. There is nothing to drop.
                Count("hoist.speculated.no-ub-attributes");
            }
        }

        private bool AllSuccessorInstructionsEqual(ReadOnlySpan<LlvmBasicBlock> successors)
        {
            LlvmInstruction terminator = successors[0].GetTerminator();
            int size = successors[0].Instructions.Count;
            for (int index = 1; index < successors.Length; ++index)
                if (!successors[index].GetTerminator().IsIdenticalTo(terminator) || successors[index].Instructions.Count != size)
                    return false;
            HoistPair<LlvmInstruction?> inline = default;
            Span<LlvmInstruction?> reverse = successors.Length <= 2
                ? ((Span<LlvmInstruction?>)inline)[..successors.Length] : new LlvmInstruction?[successors.Length];
            for (int index = 0; index < reverse.Length; ++index)
                reverse[index] = successors[index].GetTerminator().Previous;
            while (reverse[0] is { } first)
            {
                for (int index = 1; index < reverse.Length; ++index)
                {
                    Count("hoist.all-equal.comparisons");
                    if (!AreIdenticalUpToCommutativity(first, reverse[index]!)) return false;
                }
                for (int index = 0; index < reverse.Length; ++index) reverse[index] = reverse[index]!.Previous;
            }
            return true;
        }

        private static bool AreIdenticalUpToCommutativity(LlvmInstruction first, LlvmInstruction second)
        {
            if (first.IsIdenticalToWhenDefined(second, intersectAttrs: true)) return true;
            if (first is LlvmCmpInstruction compare && second is LlvmCmpInstruction otherCompare)
                return compare.Predicate == LlvmCmpInstruction.GetSwappedPredicate(otherCompare.Predicate) &&
                    compare.Left == otherCompare.Right && compare.Right == otherCompare.Left;
            if (first is not LlvmBinaryOperator { IsCommutative: true } || !first.IsSameOperationAs(second)) return false;
            if (first.GetOperand(0) != second.GetOperand(1) || first.GetOperand(1) != second.GetOperand(0)) return false;
            for (int index = 2; index < first.OperandCount; ++index)
                if (first.GetOperand(index) != second.GetOperand(index)) return false;
            return true;
        }

        private HoistSkipFlags SkippedInstructionFlags(LlvmInstruction instruction)
        {
            HoistSkipFlags flags = HoistSkipFlags.None;
            if (instruction.MayReadFromMemory()) flags |= HoistSkipFlags.ReadMemory;
            if (instruction.MayHaveSideEffects() || instruction is LlvmAllocaInstruction) flags |= HoistSkipFlags.SideEffect;
            if (!LlvmValueTracking.IsGuaranteedToTransferExecutionToSuccessor(instruction, Metrics)) flags |= HoistSkipFlags.ImplicitControlFlow;
            return flags;
        }

        private bool IsSafeToHoistInstruction(LlvmInstruction instruction, HoistSkipFlags flags)
        {
            if ((flags & HoistSkipFlags.ReadMemory) != 0 && instruction.MayWriteToMemory())
                return HoistRetained("reorder-store-over-read");
            if ((flags & HoistSkipFlags.SideEffect) != 0 &&
                (instruction.MayReadFromMemory() || instruction.MayHaveSideEffects() || instruction is LlvmAllocaInstruction))
                return HoistRetained("reorder-over-effects");
            if ((flags & HoistSkipFlags.ImplicitControlFlow) != 0 &&
                !LlvmValueTracking.IsSafeToSpeculativelyExecute(instruction, metrics: Metrics))
                return HoistRetained("reorder-over-control-flow");
            // llvm.experimental.deoptimize is not a represented intrinsic.
            foreach (LlvmValue? operand in instruction.Operands)
                if (operand is LlvmInstruction producer && producer.Parent == instruction.Parent)
                    return HoistRetained("same-block-operand");
            return true;
        }

        private bool ShouldHoistCommonInstructions(LlvmInstruction first, LlvmInstruction second)
        {
            if (first is LlvmCallInstruction left && second is LlvmCallInstruction right &&
                (left.TailCallKind == LlvmTailCallKind.MustTail) != (right.TailCallKind == LlvmTailCallKind.MustTail))
                return HoistRetained("different-musttail");
            if (!TargetInfo.IsProfitableToHoist(first) || !TargetInfo.IsProfitableToHoist(second))
                return HoistRetained("target-profitability");
            if (first is LlvmCallBase firstCall && (firstCall.CannotMerge || firstCall.IsConvergent))
                return HoistRetained("first-call-nomerge-or-convergent");
            if (second is LlvmCallBase secondCall && (secondCall.CannotMerge || secondCall.IsConvergent))
                return HoistRetained("second-call-nomerge-or-convergent");
            return true;
        }

        private bool HoistRetained(string reason)
        {
            if (Metrics is not null) Count("hoist.retained." + reason);
            return false;
        }
    }
}
