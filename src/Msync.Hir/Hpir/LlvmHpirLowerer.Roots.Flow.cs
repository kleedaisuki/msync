using System.Numerics;
using Msync.Core.Llvm;

namespace Msync.Hir;

public static partial class LlvmHpirLowerer
{
    private sealed partial class Body
    {
        private readonly record struct RootStep(LlvmInstruction Site, int Definition, int Start, int Count);
        private readonly record struct RootEdge(RootBlock Target, int[] PhiUses);

        private sealed class RootBlock
        {
            internal RootStep[] Instructions = [];
            internal RootEdge[] Successors = [];
            internal ulong[] Input = [], Use = [], Kill = [];
            internal bool HasSites;
        }

        private sealed class RootFlow
        {
            private readonly Body owner;
            private readonly Dictionary<LlvmValue, int> classifications = [];
            private readonly List<LlvmValue> values = [];
            private readonly List<int> operands = [];
            private readonly ulong[] live;
            private long classificationHits, instructionCount, operandCount;
            internal readonly RootBlock[] Blocks;
            internal int Passes { get; private set; }
            internal int Transfers { get; private set; }
            internal int Words => live.Length;

            internal RootFlow(Body owner, LlvmFunction function, ILookup<LlvmInstruction, int> sites)
            {
                this.owner = owner;
                var blocks = function.BasicBlocks.ToDictionary(block => block, _ => new RootBlock());
                Blocks = function.BasicBlocks.Select(block => blocks[block]).ToArray();
                foreach (var source in function.BasicBlocks)
                {
                    var block = blocks[source];
                    block.Instructions = Instructions(source, sites);
                    block.HasSites = block.Instructions.Any(step => sites.Contains(step.Site));
                    block.Successors = Edges(source, blocks);
                }
                live = new ulong[(values.Count + 63) / 64];
                foreach (var block in Blocks) PrepareMasks(block);
            }

            private int Root(LlvmValue value)
            {
                if (value is LlvmConstant) return -1;
                if (classifications.TryGetValue(value, out int known)) { ++classificationHits; return known; }
                var root = owner.RootUse(value);
                int id = -1;
                if (root is not null)
                {
                    if (!ReferenceEquals(root, value)) id = Root(root);
                    else { id = values.Count; values.Add(value); }
                }
                classifications.Add(value, id);
                return id;
            }

            private RootStep[] Instructions(LlvmBasicBlock block, ILookup<LlvmInstruction, int> sites)
            {
                var result = new List<RootStep>(block.Instructions.Count);
                foreach (var instruction in block.Instructions)
                {
                    ++instructionCount;
                    int definition = Root(instruction);
                    if (definition >= 0 && !ReferenceEquals(values[definition], instruction)) definition = -1;
                    int start = operands.Count;
                    if (instruction is LlvmCallInstruction call)
                        foreach (var argument in call.Arguments) Operand(argument);
                    else if (instruction is not LlvmPhiInstruction)
                        foreach (var operand in instruction.Operands) Operand(operand!);
                    result.Add(new(instruction, definition, start, operands.Count - start));
                }
                return result.ToArray();
            }

            private void Operand(LlvmValue value)
            {
                ++operandCount;
                int root = Root(value);
                if (root >= 0) operands.Add(root);
            }

            private RootEdge[] Edges(LlvmBasicBlock source, Dictionary<LlvmBasicBlock, RootBlock> blocks)
            {
                if (source.LastInstruction is not { IsTerminator: true } terminal) return [];
                var result = new RootEdge[terminal.SuccessorCount];
                for (int edge = 0; edge < result.Length; ++edge)
                {
                    var target = terminal.GetSuccessor(edge);
                    List<int> incoming = [];
                    for (var instruction = target.FirstInstruction; instruction is LlvmPhiInstruction phi; instruction = instruction.Next)
                    {
                        int index = phi.GetBasicBlockIndex(source);
                        if (index < 0) continue;
                        int root = Root(phi.GetIncomingValue(index));
                        if (root >= 0) incoming.Add(root);
                    }
                    result[edge] = new(blocks[target], incoming.ToArray());
                }
                return result;
            }

            private void PrepareMasks(RootBlock block)
            {
                block.Input = new ulong[Words];
                block.Use = new ulong[Words];
                block.Kill = new ulong[Words];
                for (int index = block.Instructions.Length - 1; index >= 0; --index)
                {
                    var step = block.Instructions[index];
                    if (step.Definition >= 0)
                    {
                        Clear(block.Use, step.Definition);
                        Set(block.Kill, step.Definition);
                    }
                    for (int operand = step.Start; operand < step.Start + step.Count; ++operand)
                        Set(block.Use, operands[operand]);
                }
            }

            internal void Solve()
            {
                bool changed;
                do
                {
                    changed = false;
                    ++Passes;
                    for (int index = Blocks.Length - 1; index >= 0; --index)
                    {
                        var block = Blocks[index];
                        ++Transfers;
                        Exit(block);
                        for (int word = 0; word < Words; ++word)
                            live[word] = block.Use[word] | live[word] & ~block.Kill[word];
                        if (live.AsSpan().SequenceEqual(block.Input)) continue;
                        live.CopyTo(block.Input, 0);
                        changed = true;
                    }
                } while (changed);
            }

            internal void Exit(RootBlock block)
            {
                Array.Clear(live);
                foreach (var edge in block.Successors)
                {
                    for (int word = 0; word < Words; ++word) live[word] |= edge.Target.Input[word];
                    foreach (int root in edge.PhiUses) Set(live, root);
                }
            }

            internal void Transfer(RootStep step)
            {
                if (step.Definition >= 0) Clear(live, step.Definition);
                for (int operand = step.Start; operand < step.Start + step.Count; ++operand)
                    Set(live, operands[operand]);
            }

            internal IEnumerable<LlvmValue> LiveValues()
            {
                for (int index = 0; index < Words; ++index)
                {
                    ulong word = live[index];
                    while (word != 0)
                    {
                        yield return values[index * 64 + BitOperations.TrailingZeroCount(word)];
                        word &= word - 1;
                    }
                }
            }

            private static void Set(ulong[] bits, int id) => bits[id >> 6] |= 1UL << (id & 63);
            private static void Clear(ulong[] bits, int id) => bits[id >> 6] &= ~(1UL << (id & 63));

            internal IReadOnlyDictionary<string, ulong> PreparationMetrics() => new Dictionary<string, ulong>
            {
                ["instructions.scanned"] = (ulong)instructionCount,
                ["operands.classified"] = (ulong)operandCount,
                ["classification.cache_hits"] = (ulong)classificationHits,
                ["values.classified"] = (ulong)classifications.Count,
                ["root.values"] = (ulong)values.Count,
                ["root.uses"] = (ulong)operands.Count,
                ["bitset.words_per_block"] = (ulong)Words
            };
        }
    }
}
