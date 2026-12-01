using Msync.Core;
using Msync.Core.Hpir;
using Msync.Core.Llvm;

namespace Msync.Hir;

public static partial class LlvmHpirLowerer
{
    private sealed partial class Body
    {
        private readonly List<(int PC, LlvmInstruction Site)> safepointInstructions = [];

        private HpirRootMap[] Roots(CompilationTrace? trace)
        {
            if (safepointInstructions.Count == 0) return [];
            var sites = safepointInstructions.ToLookup(pair => pair.Site, pair => pair.PC);
            var flow = trace is null ? new RootFlow(this, function, sites)
                : trace.MeasureDetailed("compiler.hpir.roots.prepare", (Owner: this, Function: function, Sites: sites),
                    static state => new RootFlow(state.Owner, state.Function, state.Sites),
                    attributes: new Dictionary<string, string> { ["function.name"] = function.Name },
                    metrics: static state => state.PreparationMetrics());
            if (trace is null) flow.Solve();
            else trace.Run("compiler.hpir.roots.solve", (Flow: flow, Trace: trace), static state =>
            {
                state.Flow.Solve();
                state.Trace.Metric("blocks.transferred", state.Flow.Transfers);
                state.Trace.Metric("dataflow.passes", state.Flow.Passes);
                state.Trace.Metric("bitset.words_per_block", state.Flow.Words);
            }, attributes: new Dictionary<string, string> { ["function.name"] = function.Name });
            var maps = trace is null ? PublishRoots(flow, sites)
                : trace.MeasureDetailed("compiler.hpir.roots.publish", (Owner: this, Flow: flow, Sites: sites),
                    static state => state.Owner.PublishRoots(state.Flow, state.Sites),
                    attributes: new Dictionary<string, string> { ["function.name"] = function.Name });
            trace?.Metric("rootmaps.blocks.visited", flow.Transfers);
            trace?.Metric("rootmaps.dataflow_passes", flow.Passes);
            trace?.Metric("rootmaps.safepoints", maps.Count);
            trace?.Metric("rootmaps.base_roots", maps.Sum(map => map.RootOffsets.Length));
            trace?.Metric("rootmaps.borrowed_roots", maps.Sum(map => map.BorrowOffsets.Length));
            return maps.OrderBy(map => map.Instruction).ToArray();
        }

        private List<HpirRootMap> PublishRoots(RootFlow flow, ILookup<LlvmInstruction, int> sites)
        {
            var maps = new List<HpirRootMap>(sites.Count);
            foreach (var block in flow.Blocks)
            {
                if (!block.HasSites) continue;
                flow.Exit(block);
                for (int index = block.Instructions.Length - 1; index >= 0; --index)
                {
                    var instruction = block.Instructions[index];
                    flow.Transfer(instruction);
                    foreach (int pc in sites[instruction.Site]) maps.Add(MakeRootMap(pc, flow.LiveValues()));
                }
            }
            return maps;
        }

        private LlvmValue? RootUse(LlvmValue value)
        {
            if (value is LlvmConstant) return null;
            if (value is LlvmCallInstruction cursor
                && (numericCursors.ContainsKey(cursor) || liveTextCursors?.Contains(cursor) == true
                    || vectorCursors.TryGetValue(cursor, out var vector) && vector.Offset < 0)) return null;
            if (value is LlvmCallInstruction format && deferredFormats?.TryGetValue(format, out var formatted) == true)
                return RootUse(formatted);
            return FutureRoot(value) || UnionCell(value) || geometry.IsGuestPointer(value.Type) || Aggregate(value.Type)
                && geometry.Leaves(value.Type).Any(leaf => geometry.IsGuestPointer(leaf.Type)) ? value : null;
        }

        private HpirRootMap MakeRootMap(int pc, IEnumerable<LlvmValue> live)
        {
            var exact = new SortedSet<int>();
            var borrowed = new SortedSet<int>();
            if (textPredicateRoots?.TryGetValue(pc, out int predicateRoot) == true) exact.Add(predicateRoot);
            if (filterDemands is { } predicates && predicates.TryGetValue(pc, out int completion)) exact.Add(completion);
            // A materialization result is already owned by the physical loop
            // even though its logical call has not returned to LLVM users.
            if (transformBufferRoots.TryGetValue(pc, out var snapshot))
            {
                exact.Add(snapshot.Vector);
                if (snapshot.Item >= 0) exact.Add(snapshot.Item);
            }
            if (textPipelineRoots?.TryGetValue(pc, out var pipeline) == true)
            {
                if (pipeline.Snapshot >= 0) exact.Add(pipeline.Snapshot);
                // TextRangeNext writes an allocation base only on its yielded-line edge.
                if (pipeline.Line >= 0) exact.Add(pipeline.Line);
                if (pipeline.Item >= 0)
                    foreach (var leaf in pipeline.Leaves)
                        if (geometry.IsGuestPointer(leaf.Type)) borrowed.Add(pipeline.Item + leaf.Offset);
            }
            foreach (var original in live)
            {
                var value = RootOwner(original);
                if (value is LlvmConstant) continue;
                if (value is LlvmAllocaInstruction alloca)
                {
                    borrowed.UnionWith(frameRootOffsets[alloca]);
                    if (frameCompletions.TryGetValue(alloca, out int completionRoot)) exact.Add(completionRoot);
                }
                else if (geometry.MixedTextResult(value)) borrowed.Add(Location(value));
                else if (FutureRoot(value)) exact.Add(Location(value));
                else if (Aggregate(value.Type))
                {
                    if (UnionCell(value)) exact.Add(UnionCompletion(value));
                    foreach (var leaf in geometry.Leaves(value.Type))
                        if (geometry.IsGuestPointer(leaf.Type)) borrowed.Add(LeafLocation(value, leaf.Offset));
                }
                else if (value is LlvmHeapAllocInst || geometry.LiveTextPlan(value) is not null || geometry.DirectoryPlan(value) || geometry.IsNumericPlan(value)
                    || allocatedTransforms.Contains(value)) exact.Add(Location(value));
                else borrowed.Add(Location(value));
            }
            borrowed.ExceptWith(exact);
            return new(pc, exact.ToArray()) { BorrowOffsets = borrowed.ToArray() };
        }

        private LlvmValue RootOwner(LlvmValue value)
        {
            while (true)
            {
                switch (value)
                {
                    case LlvmCallInstruction call when vectorCursors.TryGetValue(call, out var cursor):
                        value = cursor.Owner;
                        break;
                    case LlvmCallInstruction call when slidePlans?.TryGetValue(call, out var slide) == true:
                        value = slide.Owner;
                        break;
                    case LlvmCallInstruction call when slideCursors?.TryGetValue(call, out var window) == true:
                        value = window.Owner;
                        break;
                    case LlvmCallInstruction call when directoryCursors is { } directories && directories.TryGetValue(call, out var directory):
                        value = directory;
                        break;
                    case LlvmCallInstruction call when filterCursors is { } filters && filters.TryGetValue(call, out var filter):
                        value = filter.Owner;
                        break;
                    case LlvmCallInstruction call when transformCursors.TryGetValue(call, out var transform):
                        value = transform.Owner;
                        break;
                    case LlvmCallInstruction call when sortedCursors.TryGetValue(call, out var sorted):
                        value = sorted.Owner;
                        break;
                    case LlvmCallInstruction call when concatCursors.TryGetValue(call, out var concat):
                        value = concat.Owner;
                        break;
                    case LlvmCallInstruction call when zipCursors.TryGetValue(call, out var zip):
                        value = zip.Owner;
                        break;
                    case LlvmCallInstruction call when countedCursors.TryGetValue(call, out var counted):
                        value = counted.Owner;
                        break;
                    case LlvmCallInstruction call when textPipelineCursors.TryGetValue(call, out var pipeline):
                        value = pipeline.Owner;
                        break;
                    case LlvmCallInstruction call when geometry.IsUniformProjection(call.CalledFunction):
                        value = call.GetArgument(0);
                        break;
                    case LlvmGetElementPtrInstruction gep: value = gep.PointerOperand; break;
                    case LlvmCastInstruction cast when cast.Operand.Type.IsPointerTy(): value = cast.Operand; break;
                    default: return value;
                }
            }
        }
    }
}
