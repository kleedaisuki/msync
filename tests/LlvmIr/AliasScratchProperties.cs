using Msync.Core.Llvm;
using Msync.Optimization.Llvm;

internal static class AliasScratchProperties
{
    internal static int Run()
    {
        int checks = 0;
        var context = new LlvmContext();
        var i32 = LlvmType.GetInt32Ty(context);
        var pointer = LlvmPointerType.Get(context);
        var module = new LlvmModule("alias-scratch", context);
        var function = LlvmFunction.Create(LlvmFunctionType.Get(pointer, [pointer]),
            LlvmLinkage.InternalLinkage, "mask", module);
        var block = new LlvmBasicBlock(context, "entry", function);
        var constant = new LlvmGlobalVariable(module, i32, true, LlvmLinkage.InternalLinkage,
            LlvmConstantInt.Get(i32, 1), "constant");
        var mutable = new LlvmGlobalVariable(module, i32, false, LlvmLinkage.InternalLinkage,
            LlvmConstantInt.Get(i32, 2), "mutable");
        var local = new LlvmAllocaInstruction(i32, LlvmConstantInt.Get(i32, 1), alignment: new(4));
        block.Append(local);
        LlvmValue[] leaves = [constant, mutable, local, function.Arguments[0]];
        var metrics = new Dictionary<string, ulong>();
        var alias = new LlvmAAResults(function, metrics: metrics);
        foreach (var leaf in leaves) Compare(leaf);
        for (int count = 0; count <= 10; ++count)
        {
            var phi = new LlvmPhiInstruction(pointer);
            for (int index = 0; index < count; ++index) phi.AddIncoming(constant, block);
            Compare(phi);
        }
        var cycle = new LlvmPhiInstruction(pointer);
        cycle.AddIncoming(constant, block);
        cycle.AddIncoming(cycle, block);
        Compare(cycle);
        var random = new Random(0x5ca7c4);
        for (int graph = 0; graph < 128; ++graph)
        {
            var nodes = new List<LlvmValue>(leaves);
            for (int index = 0; index < 12; ++index)
            {
                LlvmValue node;
                if (random.Next(2) == 0)
                    node = new LlvmSelectInstruction(LlvmConstantInt.GetTrue(context),
                        nodes[random.Next(nodes.Count)], nodes[random.Next(nodes.Count)]);
                else
                {
                    var phi = new LlvmPhiInstruction(pointer);
                    int count = random.Next(11);
                    for (int incoming = 0; incoming < count; ++incoming)
                        phi.AddIncoming(random.Next(5) == 0 ? phi : nodes[random.Next(nodes.Count)], block);
                    node = phi;
                }
                nodes.Add(node);
                Compare(node);
            }
        }
        metrics.Clear();
        var captures = new CountingCaptures();
        var batch = new LlvmBatchAAResults(alias, captures);
        Require(metrics.GetValueOrDefault("aa.batch.created") == 1 &&
            metrics.GetValueOrDefault("aa.batch.query.created") == 0, "Batch starts without query scratch.");
        batch.GetModRefInfoMask(LlvmMemoryLocation.GetBeforeOrAfter(constant));
        Require(metrics.GetValueOrDefault("aa.batch.query.created") == 0,
            "Mask queries do not materialize alias-query scratch.");
        var integerLoad = new LlvmLoadInstruction(i32, function.Arguments[0], new(4));
        block.Append(integerLoad);
        Require(LlvmLoads.FindAvailableLoadedValue(integerLoad, batch, out _) is null &&
            metrics.GetValueOrDefault("aa.batch.query.created") == 0,
            "An unavailable load candidate does not require alias-query state.");
        var storedValue = LlvmConstantInt.Get(i32, 7);
        var store = new LlvmStoreInstruction(storedValue, function.Arguments[0], new(4));
        block.InsertBefore(store, integerLoad);
        Require(ReferenceEquals(LlvmLoads.FindAvailableLoadedValue(integerLoad, batch, out _), storedValue) &&
            metrics.GetValueOrDefault("aa.batch.query.created") == 0,
            "Direct forwarding does not require alias-query state.");
        var clobber = new LlvmStoreInstruction(storedValue, mutable, new(4));
        block.InsertBefore(clobber, integerLoad);
        Require(LlvmLoads.FindAvailableLoadedValue(integerLoad, batch, out _) is null &&
            metrics.GetValueOrDefault("aa.batch.query.created") == 1,
            "A real intervening clobber materializes query state and prevents forwarding.");
        batch.MayBeCrossIteration = true;
        batch.UseDominatorTree = false;
        Require(batch.MayBeCrossIteration && !batch.UseDominatorTree &&
            metrics.GetValueOrDefault("aa.batch.query.created") == 1,
            "Mutable query options survive first materialization exactly once.");
        var loaded = new LlvmLoadInstruction(pointer, function.Arguments[0], new(8));
        block.Append(loaded);
        batch.Alias(LlvmMemoryLocation.GetBeforeOrAfter(loaded), LlvmMemoryLocation.GetBeforeOrAfter(mutable));
        Require(captures.Calls > 0, "Lazy query retains the externally supplied capture-analysis owner.");
        batch.MayBeCrossIteration = false;
        batch.UseDominatorTree = true;
        Require(!batch.MayBeCrossIteration && batch.UseDominatorTree &&
            metrics.GetValueOrDefault("aa.batch.query.created") == 1,
            "Query options remain mutable without replacing query state.");
        return checks;

        void Compare(LlvmValue root)
        {
            foreach (bool ignoreLocals in new[] { false, true })
            {
                metrics.Clear();
                var expected = ReferenceMask(root, ignoreLocals, out int objects, out bool limit);
                var actual = alias.GetModRefInfoMask(LlvmMemoryLocation.GetBeforeOrAfter(root), ignoreLocals);
                Require(actual == expected && metrics.GetValueOrDefault("aa.modref_mask.objects") == (ulong)objects &&
                    metrics.GetValueOrDefault("aa.modref_mask.lookup_limit") == (limit ? 1UL : 0UL),
                    "Peeling preserves the old walk result, unique-object visits and exact budget exhaustion.");
            }
        }
        void Require(bool condition, string message)
        {
            Program.Require(condition, message);
            ++checks;
        }
    }

    private static LlvmModRefInfo ReferenceMask(LlvmValue root, bool ignoreLocals,
        out int objects, out bool limit)
    {
        var visited = new HashSet<LlvmValue>(ReferenceEqualityComparer.Instance);
        var work = new List<LlvmValue> { root };
        int remaining = 8;
        objects = 0;
        limit = false;
        do
        {
            var value = LlvmValueTracking.GetUnderlyingObject(work[^1]);
            work.RemoveAt(work.Count - 1);
            if (!visited.Add(value)) continue;
            ++objects;
            if (ignoreLocals && value is LlvmAllocaInstruction) continue;
            if (value is LlvmGlobalVariable global)
            {
                if (!global.IsConstant) return LlvmModRefInfo.ModRef;
                continue;
            }
            if (value is LlvmSelectInstruction select)
            {
                work.Add(select.TrueValue);
                work.Add(select.FalseValue);
                continue;
            }
            if (value is LlvmPhiInstruction phi)
            {
                if (phi.IncomingCount > remaining) return LlvmModRefInfo.ModRef;
                for (int index = 0; index < phi.IncomingCount; ++index) work.Add(phi.GetIncomingValue(index));
                continue;
            }
            return LlvmModRefInfo.ModRef;
        } while (work.Count != 0 && --remaining != 0);
        if (work.Count != 0) { limit = true; return LlvmModRefInfo.ModRef; }
        return LlvmModRefInfo.NoModRef;
    }

    private sealed class CountingCaptures : LlvmCaptureAnalysis
    {
        internal int Calls { get; private set; }
        public override LlvmCaptureComponents GetCapturesBefore(LlvmValue value, LlvmInstruction? instruction,
            bool orAt, bool returnCaptures)
        {
            ++Calls;
            return LlvmCaptureComponents.All;
        }
    }
}
