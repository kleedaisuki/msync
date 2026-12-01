using Msync.Core;
using Msync.Core.Hpir;
using Msync.Core.Llvm;

namespace Msync.Hir;

public static partial class LlvmHpirLowerer
{
    private sealed partial class Geometry
    {
        private IReadOnlySet<int>? inheritedTextSlots;
        private HashSet<int>? newTextSlots;
        private HashSet<LlvmValue>? storedText;
        private Dictionary<int, LlvmSessionCellInfo>? sessionTextCells;
        private HashSet<int>? linkedTextSlots;
        private readonly HashSet<int> sessionTextLayouts = [];
        private readonly HashSet<LlvmArgument> linkedTextCaptures = [];
        private bool? hasFileOutput;

        internal bool HasStoredText => storedText is { Count: > 0 };
        internal bool StoredText(LlvmValue value) => storedText?.Contains(value) == true;
        internal bool SessionTextEntry(LlvmFunction function) =>
            graph.SessionGeneration is { } && IsEntry(function) && StringValueType(function);

        private bool StringValueType(LlvmFunction function) =>
            graph.SourceFunctions.TryGetValue(function, out var source) && graph.Types[source.ResultType].Kind == TypeKind.String;

        internal bool StoredTextAddress(LlvmValue pointer) =>
            (newTextSlots is not null || inheritedTextSlots is { Count: > 0 })
            && SessionTextCell(pointer) is { } cell && IsTextSlot(cell.Slot);

        internal int? StoredTextOffset(LlvmValue pointer, SourceSpan? source = null)
        {
            if (StoredTextAddress(pointer)) return SessionTextCell(pointer)!.Value.Union?.PointerOffset ?? 0;
            while (pointer is LlvmGetElementPtrInstruction { HasAllZeroIndices: true } gep) pointer = gep.PointerOperand;
            if (pointer is not LlvmArgument argument || !graph.TextCaptureFields.TryGetValue(argument, out var fields)
                || !fields.Any(field => sessionTextLayouts.Contains(field.Layout))) return null;
            int offset = TextFieldPayload(fields[0].Layout, fields[0].Ordinal);
            if (!fields.All(field => TextFieldPayload(field.Layout, field.Ordinal) == offset))
                throw new MsyncException("Captured Text requires one physical payload address.", source) { DiagnosticCode = "E0400" };
            return offset;
        }

        private bool IsTextSlot(int slot) =>
            inheritedTextSlots?.Contains(slot) == true || newTextSlots?.Contains(slot) == true;

        private IReadOnlySet<int> TextSlots() => newTextSlots ?? inheritedTextSlots ?? new HashSet<int>();

        internal void PrepareSessionText(CompilationTrace? trace)
        {
            if (graph.SessionGeneration is not { } session) return;
            inheritedTextSlots = session.HpirLayouts?.TextSlots;
            sessionTextCells = graph.SessionCells.Where(cell =>
                graph.Types[cell.Type].Kind is TypeKind.String or (TypeKind.String | TypeKind.Null) && !cell.Aliased)
                .ToDictionary(cell => cell.Slot);
            foreach (var (slot, cell) in sessionTextCells)
                if (IsTextSlot(slot)) _ = LinkSessionText(cell, null);
        }

        internal IEnumerable<LlvmLoadInstruction> LinkSessionTextStore(LlvmStoreInstruction store)
        {
            if (sessionTextCells is null || SessionTextCell(store.PointerOperand) is not { } cell
                || !sessionTextCells.TryGetValue(cell.Slot, out var binding)
                || binding.Captured && store.ValueOperand is LlvmFileInInst) return [];
            return LinkSessionText(binding, store.Source);
        }

        private List<LlvmLoadInstruction> LinkSessionText(LlvmSessionCellInfo cell, SourceSpan? source)
        {
            List<LlvmLoadInstruction> loads = [];
            if (!(linkedTextSlots ??= []).Add(cell.Slot)) return loads;
            sessionTextLayouts.Add(cell.Layout);
            if (!IsTextSlot(cell.Slot))
                (newTextSlots ??= inheritedTextSlots is null ? [] : new(inheritedTextSlots)).Add(cell.Slot);
            LinkAddress(cell.Global);
            foreach (var (argument, fields) in graph.TextCaptureFields)
                if (fields.Any(field => sessionTextLayouts.Contains(field.Layout)) && linkedTextCaptures.Add(argument))
                    LinkAddress(argument);
            return loads;

            void LinkAddress(LlvmValue pointer)
            {
                foreach (var user in pointer.Users)
                    switch (user)
                    {
                        case LlvmGetElementPtrInstruction { HasAllZeroIndices: true } gep when gep.PointerOperand == pointer:
                            LinkAddress(gep);
                            break;
                        case LlvmLoadInstruction load when load.PointerOperand == pointer:
                            (storedText ??= []).Add(load);
                            loads.Add(load);
                            break;
                        case LlvmStoreInstruction store when store.PointerOperand == pointer:
                            break;
                        case LlvmStoreInstruction store when cell.Captured && store.ValueOperand == pointer:
                            break;
                        case LlvmCallInstruction call when call.CalledFunction is { IsDeclaration: false } target
                            && call.Arguments.Select((value, index) => (value, index)).Where(use => use.value == pointer)
                                .All(use => graph.TextCaptureFields.ContainsKey(target.Arguments[use.index])):
                            break;
                        default:
                            throw new MsyncException("Stored Text completion cannot yet cross a captured address boundary.",
                                (user as LlvmInstruction)?.Source) { DiagnosticCode = "E0400" };
                    }
            }
        }

        internal void ReportSessionText(CompilationTrace? trace)
        {
            if (graph.SessionGeneration is null) return;
            trace?.Metric("session.text.effect_producers", graph.NativeCalls.Count(pair =>
                pair.Value is "process.stdout" or "process.stderr" or "io.read_line" or "io.read_stdin"));
            trace?.Metric("session.text.slots_linked", linkedTextSlots?.Count ?? 0);
            trace?.Metric("session.text.stored_operands", storedText?.Count ?? 0);
            trace?.Metric("session.text.capture_arguments", linkedTextCaptures.Count);
        }

        private HpirSessionCell? SessionTextCell(LlvmValue pointer) => CanonicalCell(pointer) is
            { Kind: TypeKind.String or (TypeKind.String | TypeKind.Null) } cell ? cell : null;

        private HpirSessionCell? CanonicalCell(LlvmValue pointer)
        {
            while (pointer is LlvmGetElementPtrInstruction { HasAllZeroIndices: true } gep)
                pointer = gep.PointerOperand;
            if (pointer is not LlvmGlobalVariable global
                || !GlobalOrigins().TryGetValue(global, out var origin) || origin.Guard)
                return null;
            return origin.Cell is { Aliased: false } cell ? cell : null;
        }

        internal bool ReadySessionScalarStore(LlvmStoreInstruction store) =>
            IsPersistentSession && CanonicalCell(store.PointerOperand) is { Kind: TypeKind.Number or TypeKind.Bool }
            && (store.ValueOperand.Type.IsDoubleTy() || store.ValueOperand.Type.IsIntegerTy(1))
            && OwnsScalarPublication(store.ValueOperand);

        internal bool ReadySessionUnionStore(LlvmStoreInstruction store) =>
            IsPersistentSession && CanonicalCell(store.PointerOperand) is { Union: not null }
            && OwnsScalarPublication(store.ValueOperand);

        private bool OwnsScalarPublication(LlvmValue value)
        {
            // A ready-only cell must not wait for work that a later input
            // or a later effect in this input has not yet admitted.
            while (value is LlvmCallInstruction { CalledFunction: { } target } call)
            {
                if (FileMetadata(target) != HpirFileMetadata.Invalid)
                {
                    hasFileOutput ??= HasLiveTransferSources || entries.Keys.Any(static function => function.BasicBlocks
                        .Any(static block => block.Instructions.Any(static instruction => instruction is LlvmFileOutInst)));
                    return hasFileOutput == false;
                }
                if (call.ArgumentCount != 1 || RepresentationOperation(call) != LlvmRuntimeConversionOperation.Represent)
                    break;
                value = call.GetArgument(0);
            }
            return false;
        }

        internal bool ReadySessionTextStore(LlvmStoreInstruction store) =>
            IsPersistentSession && StringValue(store.ValueOperand)
            && (!StoredTextAddress(store.PointerOperand) || forwardedText?.Contains(store.ValueOperand) != true);

        internal int ReadyTextLayoutTest() => PhysicalLayoutImport(TextLayout());
    }

    private sealed partial class Body
    {
        private int storedTextDemands, sessionTextStores, nullableSessionTextStores;

        private bool TryStoreSessionText(LlvmStoreInstruction store)
        {
            if (geometry.StoredTextOffset(store.PointerOperand, store.Source) is not { } offset) return false;
            LlvmValue value = store.ValueOperand;
            int input = TextCell(value) || !Aggregate(value.Type) ? Location(value) : LeafLocation(value, offset);
            Copy(HpirWidth.U64, Memory(store.PointerOperand, offset, store), input, store.Source);
            if (geometry.Union(value.Type) != TypeKind.Never)
            {
                Add(new(HpirOp.ConstU8, Memory(store.PointerOperand), Immediate: Tag(TypeKind.String)), store.Source);
                ++nullableSessionTextStores;
            }
            ++sessionTextStores;
            return true;
        }

        private int ObserveText(LlvmInstruction site, LlvmValue value)
        {
            int text = Location(value), ready = Reserve(8, 8);
            int wait = geometry.TextInputImport(HpirService.DemandText);
            if (geometry.MixedTextResult(value) || geometry.StoredText(value))
            {
                if (geometry.StoredText(value)) ++storedTextDemands;
                SelectTextCarrier(site, value, pending =>
                {
                    if (pending) EmitCall(site, ~wait, ready, [text]);
                    else Copy(HpirWidth.U64, ready, text, site.Source);
                });
                return ready;
            }
            EmitCall(site, ~wait, ready, [text]);
            return ready;
        }
    }
}
