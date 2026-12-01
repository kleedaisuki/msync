// SPDX-License-Identifier: Apache-2.0 WITH LLVM-exception
// LLVM a55e64432a516fd6507d3ecfba7407cfe425f940: IR/CFG.h predecessor edge iteration.
using System.Diagnostics;
using Msync.Core.Llvm;

namespace Msync.Optimization.Llvm;

public sealed partial class LlvmDominatorTree
{
    internal static PredecessorRange PredecessorEdges(LlvmBasicBlock block,
        Dictionary<string, ulong>? metrics = null) => new(block, metrics);

    internal readonly struct PredecessorRange(LlvmBasicBlock block, Dictionary<string, ulong>? metrics)
    {
        public PredecessorEnumerator GetEnumerator() => new(block.UseEdges.GetEnumerator(), metrics);
        internal bool Any()
        {
            using var edges = GetEnumerator();
            return edges.MoveNext();
        }
    }

    internal struct PredecessorEnumerator(LlvmValue.UseEnumerator uses, Dictionary<string, ulong>? metrics) : IDisposable
    {
        private byte state;
        public LlvmBasicBlock Current { get; private set; } = null!;

        public bool MoveNext()
        {
            if (state == 2) return false;
            bool first = state == 0;
            if (first) Count("cfg.predecessors.traversals");
            state = 1;
            if (!uses.MoveNext())
            {
                state = 2;
                Count("cfg.predecessors.exhausted");
                if (first) Count("cfg.predecessors.empty");
                return false;
            }
            LlvmUse use = uses.Current;
            Debug.Assert(use.User is LlvmInstruction { IsTerminator: true });
            Current = ((LlvmInstruction)use.User).Parent!;
            Count("cfg.predecessors.edges");
            return true;
        }

        public void Dispose()
        {
            if (state == 1) Count("cfg.predecessors.short_circuit");
            state = 2;
            uses.Dispose();
        }

        private readonly void Count(string key)
        {
            if (metrics is not null) metrics[key] = metrics.GetValueOrDefault(key) + 1;
        }
    }
}
