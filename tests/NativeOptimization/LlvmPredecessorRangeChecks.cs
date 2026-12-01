using Msync.Core.Llvm;
using Msync.Optimization.Llvm;

internal static class LlvmPredecessorRangeChecks
{
    private sealed class Fixture
    {
        internal readonly LlvmContext Context = new();
        internal readonly LlvmFunction Function;
        internal readonly LlvmBasicBlock Left, Right, Join, Side;
        internal readonly LlvmCondBrInstruction Parallel;
        internal readonly LlvmUncondBrInstruction Last;

        internal Fixture()
        {
            Function = LlvmFunction.Create(LlvmFunctionType.Get(LlvmType.GetVoidTy(Context)), LlvmLinkage.InternalLinkage, "predecessor-range");
            Left = new(Context, "left", Function); Right = new(Context, "right", Function);
            Join = new(Context, "join", Function); Side = new(Context, "side", Function);
            Parallel = new(LlvmUndefValue.Get(LlvmType.GetInt1Ty(Context)), Join, Join);
            Last = new(Join);
            Left.Append(Parallel); Right.Append(Last);
            Join.Append(new LlvmReturnInstruction(Context)); Side.Append(new LlvmReturnInstruction(Context));
        }
    }

    private sealed class Cursor(LlvmBasicBlock block, bool value) : IDisposable
    {
        private readonly IEnumerator<LlvmBasicBlock>? compatibility = value ? null : LlvmDominatorTree.Predecessors(block).GetEnumerator();
        private LlvmDominatorTree.PredecessorEnumerator edges = LlvmDominatorTree.PredecessorEdges(block).GetEnumerator();
        internal LlvmBasicBlock Current => compatibility is null ? edges.Current : compatibility.Current;
        internal bool MoveNext() => compatibility is null ? edges.MoveNext() : compatibility.MoveNext();
        public void Dispose() { if (compatibility is null) edges.Dispose(); else compatibility.Dispose(); }
    }

    internal static int Run()
    {
        int checks = 0;
        foreach (bool value in new[] { false, true })
        {
            OrderAndDelayedHead(value);
            MutationAfterYield(value);
            ReboundCurrentUse(value);
            RemovalOfNext(value);
            FrozenParentAndDisposal(value);
        }
        CorePublicUses();
        QueryAndTelemetry();
        Allocation();
        return checks;

        void Check(bool condition, string message)
        {
            ++checks;
            if (!condition) throw new InvalidOperationException(message);
        }

        void OrderAndDelayedHead(bool value)
        {
            var f = new Fixture();
            using var edges = new Cursor(f.Join, value);
            var appended = new LlvmBasicBlock(f.Context, "appended", f.Function);
            appended.Append(new LlvmUncondBrInstruction(f.Join));
            Check(edges.MoveNext() && edges.Current == appended, "The use-list head must be read on first MoveNext, not when obtaining the range/cursor.");
            Check(edges.MoveNext() && edges.Current == f.Right && edges.MoveNext() && edges.Current == f.Left &&
                edges.MoveNext() && edges.Current == f.Left && !edges.MoveNext(), "Predecessors retain newest-use order and parallel-edge multiplicity.");
            var late = new LlvmBasicBlock(f.Context, "late", f.Function);
            late.Append(new LlvmUncondBrInstruction(f.Join));
            Check(!edges.MoveNext(), "An exhausted predecessor cursor must not restart after inserting a new head.");
        }

        void MutationAfterYield(bool value)
        {
            var f = new Fixture();
            using var edges = new Cursor(f.Join, value);
            Check(edges.MoveNext() && edges.Current == f.Right, "Expected the last linked terminator first.");
            f.Last.Destination = f.Side;
            Check(!edges.MoveNext() && edges.Current == f.Right,
                "Removing the yielded use clears its Next: resume must stop, retaining Current, rather than following a pre-cached successor.");
            using var empty = new Cursor(f.Right, value);
            Check(!empty.MoveNext(), "A predecessor-free block must produce an empty sequence.");
            var later = new LlvmBasicBlock(f.Context, "later", f.Function);
            later.Append(new LlvmUncondBrInstruction(f.Right));
            Check(!empty.MoveNext(), "An empty completed cursor must remain exhausted after graph mutation.");
        }

        void RemovalOfNext(bool value)
        {
            var f = new Fixture();
            using var edges = new Cursor(f.Join, value);
            Check(edges.MoveNext() && edges.Current == f.Right, "Expected the head edge before successor mutation.");
            f.Parallel.SetSuccessor(1, f.Side);
            var inserted = new LlvmBasicBlock(f.Context, "inserted-head", f.Function);
            inserted.Append(new LlvmUncondBrInstruction(f.Join));
            Check(edges.MoveNext() && edges.Current == f.Left && !edges.MoveNext(),
                "Resume follows the current live Next after removal, while a newly prepended head is not revisited.");
        }

        void ReboundCurrentUse(bool value)
        {
            var f = new Fixture();
            var outside = new LlvmBasicBlock(f.Context, "outside", f.Function);
            outside.Append(new LlvmUncondBrInstruction(f.Side));
            using var edges = new Cursor(f.Join, value);
            Check(edges.MoveNext() && edges.Current == f.Right, "Expected the original head before retargeting its use.");
            f.Last.Destination = f.Side;
            Check(edges.MoveNext() && edges.Current == outside && !edges.MoveNext(),
                "A rebound yielded use resumes through its newly linked Next, exactly like the existing public iterator.");
        }

        void FrozenParentAndDisposal(bool value)
        {
            var f = new Fixture();
            using var edges = new Cursor(f.Join, value);
            Check(edges.MoveNext(), "Expected a predecessor before moving its terminator.");
            f.Side.GetTerminator().EraseFromParent();
            f.Right.Remove(f.Last); f.Side.Append(f.Last);
            Check(edges.Current == f.Right, "Current freezes the predecessor parent at yield, even if the terminator is subsequently moved.");
            Check(edges.MoveNext() && edges.Current == f.Left, "Moving a user without changing its successor uses preserves resumed edge order.");
            edges.Dispose();
            Check(!edges.MoveNext(), "Disposal must make the predecessor cursor permanently exhausted.");
        }

        void CorePublicUses()
        {
            var f = new Fixture();
            Check(f.Join.Uses.Select(use => use.OperandNo).SequenceEqual(new[] { 0, 2, 1 }) &&
                f.Join.Users.SequenceEqual(new LlvmUser[] { f.Last, f.Parallel, f.Parallel }),
                "Public Uses/Users retain exact use order, duplicate users and reusable IEnumerable contracts.");
            using var users = f.Join.Users.GetEnumerator();
            Check(users.MoveNext() && users.Current == f.Last, "Expected newest public user first.");
            f.Last.Destination = f.Side;
            Check(!users.MoveNext() && users.Current == f.Last, "The public Users wrapper must retain post-yield removal behavior.");
        }

        void QueryAndTelemetry()
        {
            var f = new Fixture();
            Dictionary<string, ulong> metrics = [];
            int count = 0;
            foreach (var _ in LlvmDominatorTree.PredecessorEdges(f.Join, metrics)) ++count;
            Check(count == 3 && metrics.GetValueOrDefault("cfg.predecessors.edges") == 3 &&
                metrics.GetValueOrDefault("cfg.predecessors.traversals") == 1 &&
                metrics.GetValueOrDefault("cfg.predecessors.exhausted") == 1 &&
                metrics.GetValueOrDefault("cfg.predecessors.short_circuit") == 0, "Scoped predecessor metrics count actual duplicate edges and exhausted traversals.");
            Check(LlvmBasicBlockUtils.GetSinglePredecessor(f.Join) is null && LlvmBasicBlockUtils.GetUniquePredecessor(f.Join) is null,
                "Multiple source blocks are neither single-edge nor unique predecessors.");
            f.Last.Destination = f.Side;
            Check(LlvmBasicBlockUtils.GetSinglePredecessor(f.Join) is null && LlvmBasicBlockUtils.GetUniquePredecessor(f.Join) == f.Left,
                "Parallel edges from one source are unique but not single-edge predecessors.");
            f.Parallel.SetSuccessor(1, f.Side);
            Check(LlvmBasicBlockUtils.GetSinglePredecessor(f.Join) == f.Left, "One remaining live edge has a single predecessor.");
            using (var edges = LlvmDominatorTree.PredecessorEdges(f.Join, metrics).GetEnumerator()) Check(edges.MoveNext(), "Expected an early-exit traversal.");
            Check(metrics.GetValueOrDefault("cfg.predecessors.short_circuit") == 1, "Early-exit disposal records actual short-circuit work.");
            Check(!LlvmDominatorTree.PredecessorEdges(f.Right, metrics).Any() && metrics.GetValueOrDefault("cfg.predecessors.empty") == 1,
                "Empty-query telemetry records the actual first MoveNext outcome.");
            var integer = LlvmType.GetInt64Ty(f.Context);
            var selection = new LlvmSwitchInstruction(LlvmUndefValue.Get(integer), f.Join, 2);
            selection.AddCase(LlvmConstantInt.Get(integer, 1), f.Join); selection.AddCase(LlvmConstantInt.Get(integer, 2), f.Join);
            var switched = new LlvmBasicBlock(f.Context, "switch", f.Function); switched.Append(selection);
            Check(LlvmDominatorTree.Predecessors(f.Join).Count() == 4, "Switch default/case edges retain their individual multiplicity.");
        }

        void Allocation()
        {
            var f = new Fixture();
            _ = Traverse(f.Join, 1000);
            long before = GC.GetAllocatedBytesForCurrentThread();
            int count = Traverse(f.Join, 10000);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Check(count == 30000 && allocated == 0, "Recording-disabled concrete predecessor traversal and helpers must allocate no managed objects.");
        }
    }

    private static int Traverse(LlvmBasicBlock block, int iterations)
    {
        int count = 0;
        for (int index = 0; index < iterations; ++index)
        {
            foreach (var _ in LlvmDominatorTree.PredecessorEdges(block)) ++count;
            if (LlvmBasicBlockUtils.GetSinglePredecessor(block) is not null || LlvmBasicBlockUtils.GetUniquePredecessor(block) is not null)
                throw new InvalidOperationException("Unexpected predecessor query result.");
        }
        return count;
    }
}
