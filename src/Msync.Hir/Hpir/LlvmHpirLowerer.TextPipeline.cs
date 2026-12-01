using Msync.Core;
using Msync.Core.Hpir;
using Msync.Core.Llvm;

namespace Msync.Hir;

public static partial class LlvmHpirLowerer
{
    private sealed partial class Geometry
    {
        internal enum TextPipelineStep : byte { Map, Filter, Take }
        internal sealed record TextPipelineShape(bool File, LlvmFunction Map, LlvmFunction? Filter, bool Bounded)
        {
            public LlvmType Item => Map.ReturnType;
        }
        private readonly Dictionary<LlvmValue, TextPipelineShape?> textPipelines = [];
        private int textPipelineAlloc = -1, pathBufferGrow = -1;

        internal TextPipelineShape? TextPipeline(LlvmValue value)
        {
            if (!HasLiveText || value is not LlvmCallInstruction { ArgumentCount: 2 } call || !call.Type.IsPointerTy())
                return null;
            if (textPipelines.TryGetValue(value, out var shape)) return shape;
            textPipelines.Add(value, null);
            return textPipelines[value] = SelectTextPipeline(call);
        }

        private TextPipelineShape? SelectTextPipeline(LlvmCallInstruction call)
        {
            var upstream = call.GetArgument(0);
            if (NativeRangeCall(call, "ranges.transform") && LiveTextPlan(upstream) is { } file
                && ReadyUnaryCallback(call.GetArgument(1)) is { } map
                && StringValue(map.Arguments[Captures(map)])
                && (map.ReturnType.IsDoubleTy() || IsPathRecord(map.ReturnType)))
            {
                if (IsPathRecord(map.ReturnType)) CheckPathRecord(map.ReturnType, call.Source);
                return new(file, map, null, false);
            }
            if (IsTransformTake(call) && TextPipeline(upstream) is { } input)
                return input with { Bounded = true };
            if (NativeRangeCall(call, "ranges.filter") && TextPipeline(upstream) is { Filter: null, Bounded: false } mapped
                && UnaryCallback(call.GetArgument(1)) is { } filter
                && filter.Arguments[Captures(filter)].Type == mapped.Item && filter.ReturnType.IsIntegerTy(1))
                return mapped with { Filter = filter };
            return null;
        }

        internal TextPipelineStep PipelineStep(LlvmCallInstruction call) => NativeRangeCall(call, "ranges.transform")
            ? TextPipelineStep.Map : NativeRangeCall(call, "ranges.filter") ? TextPipelineStep.Filter : TextPipelineStep.Take;

        internal int TextPipelineAllocator()
        {
            if (textPipelineAlloc >= 0) return textPipelineAlloc;
            int layout = AddLayout(new(TextPipelineArguments.Bytes, 8, [TextPipelineArguments.Source])
                { BorrowOffsets = [TextPipelineArguments.Map, TextPipelineArguments.Filter] });
            textPipelineAlloc = Imports.Count;
            Imports.Add(new(HpirService.AllocateObject, layout, HpirWidth.U64, []));
            return textPipelineAlloc;
        }

        internal int TextPipelineBufferGrow(TextPipelineShape shape)
        {
            if (!IsPathRecord(shape.Item)) return TransformImport(HpirService.RangeBufferGrow);
            if (pathBufferGrow >= 0) return pathBufferGrow;
            pathBufferGrow = Imports.Count;
            Imports.Add(HpirTransformImports.Grow(AddLayout(HpirPathImports.BorrowedRecord())));
            return pathBufferGrow;
        }
    }

    private static class TextPipelineArguments
    {
        public const int Source = 0, Map = 8, Filter = 16, Limit = 24, Bytes = 32;
    }

    private sealed partial class Body
    {
        private readonly record struct TextPipelineCursor(
            Geometry.TextPipelineShape Shape, LlvmValue Owner, int Handle, int Remaining,
            int Line, int LineAddress, int[] Map, int[] Filter, Geometry.Leaf[] Leaves);
        private readonly record struct PipelineRoots(int Snapshot, int Line, int Item, Geometry.Leaf[] Leaves);
        private readonly Dictionary<LlvmCallInstruction, TextPipelineCursor> textPipelineCursors = [];
        private Dictionary<int, PipelineRoots>? textPipelineRoots;
        private int textPipelinePlans, textPipelinePullSites, textPipelinePredicateSites, textPipelineSnapshots,
            textPipelinePathPulls, textPipelineOpens, textPipelineCloses;

        private bool TryTextPipeline(LlvmCallInstruction call)
        {
            if (call.CalledFunction is not { } target) return false;
            if (geometry.TextPipeline(call) is not null)
            {
                EmitTextPipelinePlan(call, geometry.PipelineStep(call));
                return true;
            }
            if (call.ArgumentCount == 1 && geometry.NativeRangeCall(call, "ranges.materialize")
                && geometry.TextPipeline(call.GetArgument(0)) is { } materialized)
            {
                MaterializeTextPipeline(call, materialized);
                return true;
            }
            if (!geometry.IteratorOperation(target, out var operation)) return false;
            var input = call.GetArgument(0);
            if (operation == LlvmIteratorOperation.Open && geometry.TextPipeline(input) is { } shape)
            {
                textPipelineCursors.Add(call, OpenTextPipeline(call, input, shape));
                return true;
            }
            if (input is not LlvmCallInstruction original || !textPipelineCursors.TryGetValue(original, out var cursor)) return false;
            if (operation == LlvmIteratorOperation.Close)
            {
                CloseTextPipeline(call, cursor);
                return true;
            }
            if (operation != LlvmIteratorOperation.Next || call.GetArgument(1) is not LlvmAllocaInstruction output
                || output.AllocatedType != cursor.Shape.Item) return false;
            PullTextPipeline(call, cursor, storage[output], Location(call));
            return true;
        }

        private void EmitTextPipelinePlan(LlvmCallInstruction call, Geometry.TextPipelineStep step)
        {
            int plan = Location(call), input = Location(call.GetArgument(0));
            int count = step == Geometry.TextPipelineStep.Take ? TakeCount(call) : -1;
            RangeSourcePoint(call.Source);
            EmitCall(call, ~geometry.TextPipelineAllocator(), plan, []);
            if (step == Geometry.TextPipelineStep.Map)
            {
                Copy(HpirWidth.U64, ~plan, input, call.Source);
                Copy(HpirWidth.U64, Indirect(plan, TextPipelineArguments.Map, call), LeafLocation(call.GetArgument(1), 8), call.Source);
                Add(new(HpirOp.ConstU64, Indirect(plan, TextPipelineArguments.Limit, call), Immediate: -1), call.Source);
            }
            else
            {
                int lane = Reserve(8, 8);
                for (int offset = 0; offset < TextPipelineArguments.Bytes; offset += sizeof(ulong))
                    CopyPlanWord(call, plan, input, offset, lane);
                if (step == Geometry.TextPipelineStep.Filter)
                    Copy(HpirWidth.U64, Indirect(plan, TextPipelineArguments.Filter, call), LeafLocation(call.GetArgument(1), 8), call.Source);
                else
                {
                    int smaller = Reserve(1, 1);
                    Add(new(HpirOp.LtU64, smaller, count, Indirect(plan, TextPipelineArguments.Limit, call)), call.Source);
                    int shorten = CursorBranch(smaller, call.Source);
                    Copy(HpirWidth.U64, Indirect(plan, TextPipelineArguments.Limit, call), count, call.Source);
                    LinkCursorBranch(shorten, shorten + 1, code.Count);
                }
            }
            allocatedTransforms.Add(call);
            ++textPipelinePlans;
        }

        private int TakeCount(LlvmCallInstruction call)
        {
            LlvmValue value = call.GetArgument(1);
            return EmitRangeBound(call, value, HpirRangeBound.Take);
        }

        private TextPipelineCursor OpenTextPipeline(LlvmCallInstruction call, LlvmValue source, Geometry.TextPipelineShape shape)
        {
            int plan = Location(source);
            int remaining = Reserve(8, 8), handle = Reserve(8, 8), line = Reserve(8, 8), address = Reserve(8, 8);
            Copy(HpirWidth.U64, remaining, Indirect(plan, TextPipelineArguments.Limit, call), call.Source);
            Add(new(HpirOp.ConstU64, handle), call.Source);
            Add(new(HpirOp.AddressOf, address, line), call.Source);
            var map = ReadPlanCaptures(call, plan, TextPipelineArguments.Map, shape.Map);
            var filter = shape.Filter is { } predicate ? ReadPlanCaptures(call, plan, TextPipelineArguments.Filter, predicate) : [];
            int empty = BranchWhenZero(call, remaining);
            RangeSourcePoint(call.Source);
            EmitCall(call, ~geometry.LiveTextImport(HpirTextRangeImports.Open(shape.File)), handle, [~plan], safepoint: false);
            LinkCursorBranch(empty, code.Count, empty + 1);
            ++textPipelineOpens;
            return new(shape, source, handle, remaining, line, address, map, filter,
                Aggregate(shape.Item) ? geometry.Leaves(shape.Item) : []);
        }

        private void MaterializeTextPipeline(LlvmCallInstruction call, Geometry.TextPipelineShape shape)
        {
            int snapshot = Location(call);
            var cursor = OpenTextPipeline(call, call.GetArgument(0), shape);
            InitializeWordSnapshot(call, snapshot);
            allocatedTransforms.Add(call);
            int size = geometry.ElementBytes(shape.Item);
            int item = Reserve(size, sizeof(ulong));
            CollectItems(call, snapshot, size, cursor.Leaves, available =>
            {
                PullTextPipeline(call, cursor, item, available, snapshot);
                return (item, cursor.Leaves.Length != 0 ? item : -1);
            }, static (_, _, input) => input, geometry.TextPipelineBufferGrow(shape));
            CloseTextPipeline(call, cursor);
            ++textPipelineSnapshots;
        }

        private void PullTextPipeline(LlvmInstruction call, TextPipelineCursor cursor, int output, int available, int snapshot = -1)
        {
            var source = call.Source;
            int item = snapshot >= 0 ? output : Reserve(geometry.ElementBytes(cursor.Shape.Item), sizeof(ulong));
            int resultAddress = -1;
            if (cursor.Leaves.Length != 0)
            {
                resultAddress = Reserve(8, 8);
                Add(new(HpirOp.AddressOf, resultAddress, item), source);
            }
            int atLimit = BranchWhenZero(call, cursor.Remaining);
            int pull = code.Count;
            RecordPipelineRoots(pull, snapshot);
            RangeSourcePoint(source);
            EmitCall(call, ~geometry.LiveTextImport(HpirTextRangeImports.Next()), available, [cursor.Handle, cursor.LineAddress]);
            int hasLine = CursorBranch(available, source);
            RecordPipelineRoots(code.Count, snapshot, line: cursor.Line);
            if (resultAddress >= 0)
            {
                RangeSourcePoint(source);
                EmitCall(call, ids[cursor.Shape.Map], -1, [resultAddress, .. cursor.Map, cursor.Line]);
            }
            else EmitRangeCallback(call, cursor.Shape.Map, cursor.Map, cursor.Line, item);
            if (cursor.Shape.Filter is { } predicate)
            {
                int accepted = Reserve(1, 1);
                CallRangePredicate(call, predicate, cursor.Filter, item, geometry.Leaves(cursor.Shape.Item),
                    accepted, snapshot, rootItem: true);
                int keep = CursorBranch(accepted, source);
                LinkCursorBranch(keep, code.Count, pull);
                ++textPipelinePredicateSites;
            }
            int one = Reserve(8, 8);
            Add(new(HpirOp.ConstU64, one, Immediate: 1), source);
            Add(new(HpirOp.SubU64, cursor.Remaining, cursor.Remaining, one), source);
            if (item != output)
            {
                if (cursor.Leaves.Length == 0) Copy(HpirWidth.U64, output, item, source);
                else
                    foreach (var leaf in cursor.Leaves)
                        Copy(Width(leaf.Type), output + leaf.Offset, item + leaf.Offset, source);
            }
            int done = code.Count;
            Add(new(HpirOp.Jump), source);

            int exhausted = code.Count;
            Add(new(HpirOp.ConstU64, cursor.Remaining), source);
            Add(new(HpirOp.ConstU8, available), source);
            LinkCursorBranch(atLimit, exhausted, pull);
            LinkCursorBranch(hasLine, hasLine + 1, exhausted);
            code[done] = code[done] with { A = code.Count };
            ++textPipelinePullSites;
            if (cursor.Leaves.Length != 0) ++textPipelinePathPulls;
        }

        private void RecordPipelineRoots(int pc, int snapshot = -1, int line = -1, int item = -1, Geometry.Leaf[]? leaves = null)
        {
            if (snapshot >= 0 || line >= 0 || item >= 0 && leaves is { Length: > 0 })
                (textPipelineRoots ??= []).Add(pc, new(snapshot, line, item, leaves ?? []));
        }

        private void CloseTextPipeline(LlvmInstruction call, TextPipelineCursor cursor)
        {
            int absent = BranchWhenZero(call, cursor.Handle);
            RangeSourcePoint(call.Source);
            EmitCall(call, ~geometry.LiveTextImport(HpirTextRangeImports.Close()), -1, [cursor.Handle], safepoint: false);
            LinkCursorBranch(absent, code.Count, absent + 1);
            ++textPipelineCloses;
        }

        private void ReportTextPipelines(CompilationTrace? trace)
        {
            trace?.Metric("range.text_pipeline.plans", textPipelinePlans);
            trace?.Metric("range.text_pipeline.cursor_sites", textPipelineCursors.Count);
            trace?.Metric("range.text_pipeline.pull_sites", textPipelinePullSites);
            trace?.Metric("range.text_pipeline.predicate_sites", textPipelinePredicateSites);
            trace?.Metric("range.text_pipeline.path_pull_sites", textPipelinePathPulls);
            trace?.Metric("range.text_pipeline.materializations", textPipelineSnapshots);
            trace?.Metric("range.text_pipeline.opens", textPipelineOpens);
            trace?.Metric("range.text_pipeline.closes", textPipelineCloses);
            trace?.Metric("range.text_pipeline.synthetic_root_sites", textPipelineRoots?.Count ?? 0);
        }
    }
}
