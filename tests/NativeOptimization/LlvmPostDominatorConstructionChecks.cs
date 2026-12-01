using Msync.Core;
using Msync.Core.Llvm;
using Msync.Optimization.Llvm;

internal static class LlvmPostDominatorConstructionChecks
{
    internal sealed record Snapshot(string Name, string[] Roots, string[] Parents, uint[] Levels,
        uint[] DfsIn, uint[] DfsOut, string[] Dominance);
    internal sealed record Receipt(List<Snapshot> Semantics, Dictionary<string, Dictionary<string, ulong>> Work);
    private sealed record Fixture(string Name, int[][] Edges, int[]? Order = null);

    internal static Receipt Inspect(bool expectReuse)
    {
        List<Snapshot> semantics = [];
        Dictionary<string, Dictionary<string, ulong>> work = [];
        foreach (Fixture fixture in Fixtures())
        {
            var (function, blocks) = Build(fixture);
            List<CompilationObservation> observations = [];
            var tree = new LlvmDominatorTree(function, new(observations.Add, true), isPostDominator: true);
            var metrics = new Dictionary<string, ulong>(observations.Single(row => row.Name == "optimizer.analysis.llvm-dominators").Metrics!);
            bool allReachExit = ReachesRoots(fixture.Edges, Enumerable.Range(0, blocks.Length).Where(i => fixture.Edges[i].Length == 0)).All(value => value);
            ValidateWork(metrics, blocks.Length, allReachExit, expectReuse);
            ValidateOracle(tree, blocks, fixture.Edges);
            semantics.Add(Capture(fixture.Name, tree, blocks)); work.Add(fixture.Name, metrics);
        }
        BatchView(false); BatchView(true);
        return new(semantics, work);

        void BatchView(bool infinite)
        {
            const int size = 6;
            int[][] dense = Enumerable.Range(0, size).Select(i => Enumerable.Range(i + 1, size - i - 1).ToArray()).ToArray();
            int[][] target = Enumerable.Range(0, size).Select(i => i == size - 1 ? Array.Empty<int>()
                : new[] { infinite && i == size - 2 ? 0 : i + 1 }).ToArray();
            string name = infinite ? "batch-postview-infinite-scc" : "batch-postview-chain";
            var (function, blocks) = Build(new(name, dense));
            var tree = new LlvmDominatorTree(function, isPostDominator: true);
            List<LlvmCfgUpdate> changes = [];
            for (int from = 0; from < size; ++from)
            {
                foreach (int to in dense[from].Except(target[from])) changes.Add(new(LlvmCfgUpdateKind.Delete, blocks[from], blocks[to]));
                foreach (int to in target[from].Except(dense[from])) changes.Add(new(LlvmCfgUpdateKind.Insert, blocks[from], blocks[to]));
            }
            Dictionary<string, ulong> metrics = [];
            tree.ApplyUpdates([], changes, metrics);
            Require(metrics.GetValueOrDefault("domtree.dynamic.rebuild.batch_threshold") == 1 &&
                metrics.GetValueOrDefault("domtree.dynamic.rebuild.completed") == 1,
                "The batch counterfactual must actually reconstruct using a non-null post CFG view.");
            Require(function.BasicBlocks[0].GetTerminator().SuccessorCount == size - 1,
                "The physical dense CFG stays unchanged; the post-view must be the source of the new tree.");
            ValidateWork(metrics, size, !infinite, expectReuse);
            ValidateOracle(tree, blocks, target);
            Require(infinite || tree.Dominates(blocks[1], blocks[0]), "The virtual sparse chain must differ from the physical dense CFG.");
            semantics.Add(Capture(name, tree, blocks)); work.Add(name, metrics);
        }
    }

    internal static int Run() => Inspect(expectReuse: true).Semantics.Count;

    private static void ValidateWork(Dictionary<string, ulong> metrics, int blocks, bool reusable, bool expectReuse)
    {
        if (!expectReuse) return;
        Require(metrics.GetValueOrDefault("dfs.root_discovery.reused") == (reusable ? 1UL : 0UL),
            "Reuse is admitted exactly when ordinary exits already reverse-reach every block.");
        Require(metrics.GetValueOrDefault("roots.discovery.nontrivial_requires_renumbering") == (reusable ? 0UL : 1UL),
            "Nonterminating root selection must discard its provisional numbering before final DFS.");
        if (!reusable) return;
        Require(metrics.GetValueOrDefault("dfs.root_discovery.nodes_reused") == (ulong)blocks &&
            metrics.GetValueOrDefault("dfs.nodes.visited") == (ulong)blocks,
            "Complete trivial-root discovery must visit each real block once, not run the same DFS twice.");
    }

    private static void ValidateOracle(LlvmDominatorTree tree, LlvmBasicBlock[] blocks, int[][] edges)
    {
        int size = blocks.Length;
        int[] roots = tree.Roots.Select(root => Array.IndexOf(blocks, root)).ToArray();
        Require(roots.All(root => root >= 0) && ReachesRoots(edges, roots).All(value => value), "Selected virtual-exit roots must cover the whole CFG.");
        bool[][] sets = Enumerable.Range(0, size + 1).Select(_ => Enumerable.Repeat(true, size + 1).ToArray()).ToArray();
        Array.Fill(sets[size], false); sets[size][size] = true;
        bool changed;
        do
        {
            changed = false;
            for (int block = 0; block < size; ++block)
            {
                int[] next = roots.Contains(block) ? [.. edges[block], size] : edges[block];
                Require(next.Length != 0, "Every actual exit needs its virtual-exit edge.");
                bool[] result = Enumerable.Range(0, size + 1).Select(candidate => next.All(target => sets[target][candidate])).ToArray();
                result[block] = true;
                if (result.SequenceEqual(sets[block])) continue;
                sets[block] = result; changed = true;
            }
        } while (changed);
        for (int block = 0; block < size; ++block)
        {
            Require(tree.GetNode(blocks[block]) is not null, "Postdominator construction covers disconnected regions too.");
            for (int candidate = 0; candidate < size; ++candidate)
                Require(tree.Dominates(blocks[candidate], blocks[block]) == sets[block][candidate],
                    "Postdominance differs from the independent virtual-exit set-intersection fixed point.");
        }
    }

    private static bool[] ReachesRoots(int[][] edges, IEnumerable<int> roots)
    {
        bool[] visited = new bool[edges.Length];
        Stack<int> work = new(roots);
        while (work.TryPop(out int block))
        {
            if (visited[block]) continue;
            visited[block] = true;
            for (int predecessor = 0; predecessor < edges.Length; ++predecessor)
                if (edges[predecessor].Contains(block)) work.Push(predecessor);
        }
        return visited;
    }

    private static Snapshot Capture(string name, LlvmDominatorTree tree, LlvmBasicBlock[] blocks)
    {
        tree.UpdateDFSNumbers();
        return new(name, tree.Roots.Select(root => root.Name).ToArray(),
            blocks.Select(block => tree.GetNode(block)!.IDom?.Block?.Name ?? "<virtual>").ToArray(),
            blocks.Select(block => tree.GetNode(block)!.Level).ToArray(),
            blocks.Select(block => tree.GetNode(block)!.DFSNumIn).ToArray(),
            blocks.Select(block => tree.GetNode(block)!.DFSNumOut).ToArray(),
            blocks.Select(block => string.Concat(blocks.Select(candidate => tree.Dominates(candidate, block) ? '1' : '0'))).ToArray());
    }

    private static (LlvmFunction, LlvmBasicBlock[]) Build(Fixture fixture)
    {
        var context = new LlvmContext();
        var function = LlvmFunction.Create(LlvmFunctionType.Get(LlvmType.GetVoidTy(context), [LlvmType.GetInt1Ty(context)]), LlvmLinkage.InternalLinkage, fixture.Name);
        var blocks = Enumerable.Range(0, fixture.Edges.Length).Select(i => new LlvmBasicBlock(context, "b" + i)).ToArray();
        foreach (int index in fixture.Order ?? Enumerable.Range(0, blocks.Length).ToArray()) blocks[index].InsertInto(function);
        for (int index = 0; index < blocks.Length; ++index)
        {
            int[] targets = fixture.Edges[index];
            LlvmInstruction terminator;
            if (targets.Length == 0) terminator = new LlvmReturnInstruction(context);
            else if (targets.Length == 1) terminator = new LlvmUncondBrInstruction(blocks[targets[0]]);
            else if (targets.Length == 2) terminator = new LlvmCondBrInstruction(function.Arguments[0], blocks[targets[0]], blocks[targets[1]]);
            else
            {
                var integer = LlvmType.GetInt64Ty(context);
                var selection = new LlvmSwitchInstruction(LlvmUndefValue.Get(integer), blocks[targets[0]], targets.Length - 1);
                for (int edge = 1; edge < targets.Length; ++edge) selection.AddCase(LlvmConstantInt.Get(integer, (ulong)edge), blocks[targets[edge]]);
                terminator = selection;
            }
            blocks[index].Append(terminator);
        }
        return (function, blocks);
    }

    private static IEnumerable<Fixture> Fixtures()
    {
        yield return new("single-exit-diamond", [[1, 2], [3], [3], []]);
        yield return new("multi-exit-shared-predecessors", [[1, 2], [3, 4], [3, 4], [], []]);
        yield return new("multi-exit-reordered-blocks", [[1, 2], [3, 4], [3, 4], [], []], [0, 2, 1, 4, 3]);
        yield return new("disconnected-finite-regions", [[1], [], [3, 4], [], []]);
        yield return new("parallel-switch-and-loop-exit", [[1, 1, 2], [1, 2], []]);
        yield return new("loop-with-exit", [[1], [1, 2], []]);
        yield return new("cyclic-shared-multiple-exits", [[1], [2, 3], [1, 4], [], []]);
        yield return new("no-exit-cycle", [[1], [0]]);
        yield return new("no-exit-self-loop", [[0]]);
        yield return new("two-no-exit-components", [[1], [0], [3], [2]]);
        yield return new("reachable-exit-disconnected-scc", [[1], [], [3], [2]]);
        yield return new("exit-or-infinite-component", [[1, 2], [], [3], [2]]);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
