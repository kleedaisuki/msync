using System.Numerics;
using Msync.Core;
using Msync.Core.Llvm;

namespace Msync.Hir;

public static partial class LlvmHpirLowerer
{
    private sealed partial class Body
    {
        private void PreparePhiStorage(CompilationTrace? trace)
        {
            NumberPhiSlots? slots = null;
            foreach (var block in function.BasicBlocks)
            for (var site = block.FirstInstruction; site is LlvmPhiInstruction phi; site = site.Next)
            {
                if (!phi.Type.IsDoubleTy() || FutureCell(phi)) continue;
                for (int i = 0; i < phi.IncomingCount; i++)
                {
                    if (phi.GetIncomingValue(i) is not LlvmInstruction input || input == phi
                        || input is not (LlvmPhiInstruction or LlvmBinaryOperator) || FutureCell(input)) continue;
                    (slots ??= new()).Consider(phi, input);
                }
            }
            if (slots is null) return;
            if (trace is null) slots.Assign(this, function, null);
            else trace.Run("compiler.hpir.select.number_phi_slots", (Slots: slots, Owner: this, Function: function, Trace: trace),
                static state => state.Slots.Assign(state.Owner, state.Function, state.Trace));
        }

        // SSA liveness on a single word of candidate IDs. The rest of the
        // function keeps its normal storage, including every GC-visible lane.
        private sealed class NumberPhiSlots
        {
            private readonly Dictionary<LlvmValue, int> ids = [];
            private readonly List<(int Destination, int Source)> pairs = [];
            private int budgetSkips, aliasSkips;

            internal void Consider(LlvmPhiInstruction phi, LlvmInstruction input)
            {
                int a = Id(phi), b = Id(input);
                if (a >= 0 && b >= 0) pairs.Add((a, b));
            }

            private int Id(LlvmInstruction value)
            {
                if (ids.TryGetValue(value, out int known)) return known;
                if (ids.Count >= 64) { ++budgetSkips; return -1; }
                // Freeze, aggregate construction, calls etc. can forward a
                // physical location beyond its apparent SSA use.
                foreach (var user in value.Users)
                    if (user is not (LlvmBinaryOperator or LlvmFCmpInstruction or LlvmPhiInstruction
                        or LlvmStoreInstruction or LlvmReturnInstruction))
                    {
                        ++aliasSkips;
                        return -1;
                    }
                int id = ids.Count;
                ids.Add(value, id);
                return id;
            }

            private ulong Bit(LlvmValue? value) =>
                value is not null && ids.TryGetValue(value, out int id) ? 1UL << id : 0;

            private struct Block
            {
                internal ulong Definitions, Uses, PhiInputs, PhiOutputs, Input, Output;
                internal int[] Successors;
            }

            internal void Assign(Body owner, LlvmFunction function, CompilationTrace? trace)
            {
                trace?.Metric("candidates", ids.Count);
                trace?.Metric("pairs", pairs.Count);
                trace?.Metric("budget_skips", budgetSkips);
                trace?.Metric("forwarding_skips", aliasSkips);
                if (pairs.Count == 0) return;
                // Keep selection proportional on very large generated CFGs.
                if (function.BasicBlocks.Count > 256)
                {
                    trace?.Metric("large_cfg.blocks_skipped", function.BasicBlocks.Count);
                    return;
                }

                var ordinals = new Dictionary<LlvmBasicBlock, int>(function.BasicBlocks.Count);
                foreach (var block in function.BasicBlocks) ordinals.Add(block, ordinals.Count);
                var blocks = new Block[ordinals.Count];
                foreach (var source in function.BasicBlocks)
                {
                    ref Block block = ref blocks[ordinals[source]];
                    block.Successors = source.GetTerminator().Successors.Select(next => ordinals[next]).ToArray();
                    for (var op = source.FirstInstruction; op is not null; op = op.Next)
                    {
                        if (op is LlvmPhiInstruction phi)
                        {
                            block.PhiOutputs |= Bit(phi);
                            for (int i = 0; i < phi.IncomingCount; i++)
                                blocks[ordinals[phi.GetIncomingBlock(i)]].PhiInputs |= Bit(phi.GetIncomingValue(i));
                        }
                        else block.Uses |= Inputs(op) & ~block.Definitions;
                        block.Definitions |= Bit(op);
                    }
                }
                int passes = Solve(blocks);
                var conflicts = new ulong[ids.Count];
                foreach (var source in function.BasicBlocks)
                {
                    ref Block block = ref blocks[ordinals[source]];
                    ulong live = block.Output;
                    for (var op = source.LastInstruction; op is not null; op = op.Previous)
                    {
                        if (ids.TryGetValue(op, out int id))
                        {
                            ulong bit = 1UL << id;
                            // All PHI destinations are written by one parallel move.
                            // Even an unused result must have a distinct destination.
                            conflicts[id] |= (live | (op is LlvmPhiInstruction ? block.PhiOutputs : 0)) & ~bit;
                            live &= ~bit;
                        }
                        if (op is not LlvmPhiInstruction) live |= Inputs(op);
                    }
                }
                trace?.Metric("liveness.blocks", blocks.Length);
                trace?.Metric("liveness.passes", passes);
                Merge(owner, conflicts, trace);
            }

            private ulong Inputs(LlvmInstruction site)
            {
                ulong uses = 0;
                for (int i = 0; i < site.OperandCount; ++i) uses |= Bit(site.GetOperand(i));
                return uses;
            }

            private static int Solve(Block[] blocks)
            {
                int passes = 0;
                bool changed;
                do
                {
                    ++passes;
                    changed = false;
                    for (int i = blocks.Length - 1; i >= 0; --i)
                    {
                        ref Block block = ref blocks[i];
                        ulong live = block.PhiInputs;
                        foreach (int next in block.Successors) live |= blocks[next].Input;
                        block.Output = live;
                        ulong input = block.Uses | (live & ~block.Definitions);
                        if (input == block.Input) continue;
                        block.Input = input;
                        changed = true;
                    }
                } while (changed);
                return passes;
            }

            private void Merge(Body owner, ulong[] conflicts, CompilationTrace? trace)
            {
                Span<ulong> groups = stackalloc ulong[ids.Count];
                Span<int> leaders = stackalloc int[ids.Count];
                for (int i = 0; i < ids.Count; ++i) { groups[i] = 1UL << i; leaders[i] = i; }
                int merged = 0, rejected = 0;
                foreach (var (destination, source) in pairs)
                {
                    int a = leaders[destination], b = leaders[source];
                    if (a == b) continue;
                    if ((groups[a] & conflicts[b]) != 0 || (groups[b] & conflicts[a]) != 0)
                    { ++rejected; continue; }
                    for (ulong bits = groups[b]; bits != 0; bits &= bits - 1)
                        leaders[BitOperations.TrailingZeroCount(bits)] = a;
                    groups[a] |= groups[b];
                    conflicts[a] |= conflicts[b];
                    ++merged;
                }
                Span<int> cells = stackalloc int[ids.Count];
                cells.Fill(-1);
                foreach (var (value, id) in ids)
                {
                    int head = leaders[id];
                    if (BitOperations.IsPow2(groups[head])) continue;
                    if (cells[head] < 0) cells[head] = owner.Reserve(sizeof(double), sizeof(double));
                    owner.temporaries.Add(value, cells[head]);
                }
                trace?.Metric("noninterfering_merges", merged);
                trace?.Metric("interference_rejections", rejected);
            }
        }
    }
}
