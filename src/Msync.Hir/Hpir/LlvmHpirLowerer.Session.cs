using Msync.Core;
using Msync.Core.Hpir;
using Msync.Core.Llvm;

namespace Msync.Hir;

public static partial class LlvmHpirLowerer
{
    private sealed partial class Geometry
    {
        private int aliasLayout = graph.SessionGeneration?.HpirLayouts?.AliasLayout ?? -1;
        private Dictionary<int, HpirSessionField[]>? newSessionScopeLayouts;
        private Dictionary<HpirSessionAllocation, int>? sessionAllocationImports;
        private int inheritedFieldGeometryHits;
        internal readonly List<HpirSessionAllocation> SessionAllocations = [];

        private bool TrySessionAllocation(LlvmHeapAllocInst allocation, int layout, out int id)
        {
            id = -1;
            if (graph.SessionGeneration is not { } session || allocation.LogicalAllocationSite < 0)
                return false;
            var entry = new HpirSessionAllocation(layout, session.Site(allocation.LogicalAllocationSite));
            var imports = sessionAllocationImports ??= [];
            if (imports.TryGetValue(entry, out id)) return true;
            imports.Add(entry, id = Imports.Count);
            Imports.Add(new(HpirService.AllocateSessionScope, SessionAllocations.Count, HpirWidth.U64, []));
            SessionAllocations.Add(entry);
            return true;
        }

        private void RememberSessionScopeLayout(int logical, int physical)
        {
            var structure = graph.SessionScopeLayouts?.GetValueOrDefault(logical);
            if (structure is null && graph.SessionGeneration is not null && graph.MutableCellLayouts.Contains(logical))
                structure = structs[logical];
            if (structure is null) return;
            var fields = graph.Layouts[logical].Fields;
            var result = new HpirSessionField[fields.Count];
            for (int index = 0; index < fields.Count; ++index)
            {
                var type = structure.Elements[index];
                int offset = FieldOffset(structure, (uint)index);
                int completion = FieldCompletionOffset(logical, index);
                var kind = graph.Types[fields[index].Type].Kind;
                result[index] = new(fields[index].Name, offset, kind, SessionUnion(type), completion,
                    (kind & TypeKind.Range) != 0 ? ReflectedType(fields[index].Type) with { Kind = TypeKind.Range } : null);
            }
            var previous = graph.SessionGeneration!.HpirLayouts?.ScopeLayouts;
            (newSessionScopeLayouts ??= previous is null ? [] : new(previous)).Add(physical, result);
        }

        private HpirSessionUnion? SessionUnion(LlvmType type) =>
            Union(type) == TypeKind.Never ? null : new(FieldOffset(type, 1), FieldOffset(type, 2));

        private int SessionAliasLayout()
        {
            if (aliasLayout >= 0) return aliasLayout;
            aliasLayout = Layouts.Count;
            Layouts.Add(new(sizeof(ulong), sizeof(ulong), []) { BorrowOffsets = [0] });
            return aliasLayout;
        }

        internal int SessionTextLayout() =>
            graph.SessionGeneration is { } && (TextLiterals.Count != 0 || PathAnchorsNeeded)
                ? TextLayout() : TextLayoutIndex;

        private bool StableSessionField(LlvmFieldCarrier field)
        {
            if (reservedFutureFields.TryGetValue(field.Layout, out var ordinals))
                return Array.BinarySearch(ordinals, field.Ordinal) >= 0;
            var inherited = graph.SessionGeneration!.HpirLayouts;
            if (inherited is null || !inherited.LogicalIds.TryGetValue(field.Layout, out int physical)
                || !inherited.ScopeLayouts.TryGetValue(physical, out var fields)
                || fields[field.Ordinal].Completion < 0) return false;
            ++inheritedFieldGeometryHits;
            return true;
        }

        internal HpirSessionSubmission? FinishSession(HpirProgram program, CompilationTrace? trace)
        {
            if (graph.SessionGeneration is not { } session) return null;
            var resultType = graph.Types[graph.SourceFunctions[graph.Entry].ResultType];
            int scopeFutureFields = graph.FutureFields.Count(field => !sessionScalarLayouts.Contains(field.Layout));
            bool returnsScope = (resultType.Kind & TypeKind.Scope) != 0;
            bool stableFields = graph.FutureFields.All(StableSessionField);
            string? scopeBoundary = scopeFutureFields == 0 || !returnsScope || stableFields ? null : PrivateSessionResultBoundary(resultType);
            bool displaysFutures = scopeFutureFields != 0 && returnsScope && scopeBoundary is null;
            trace?.Metric("session.scope_future_fields", scopeFutureFields);
            trace?.Metric("session.scope_fields_at_display", displaysFutures ? scopeFutureFields : 0);
            trace?.Metric("session.scope_fields.stable_geometry", stableFields ? 1 : 0);
            trace?.Metric("session.field_geometry.inherited_hits", inheritedFieldGeometryHits);
            trace?.Metric("session.future_parameters", graph.FutureParameters.Count);
            trace?.Metric("session.future_results", graph.FutureResults.Count);
            trace?.Metric("session.result.pending", graph.FutureResults.Contains(graph.Entry) ? 1 : 0);
            if (scopeBoundary is not null)
            {
                throw new MsyncException($"Cannot retain this Object with pending fields: {scopeBoundary}.",
                    SessionResultSource()) { DiagnosticCode = "E0400" };
            }
            TypeKind kind = resultType.Kind;
            var resultUnion = SessionUnion(graph.Entry.ReturnType);
            const TypeKind records = TypeKind.Null | TypeKind.Bool | TypeKind.Number | TypeKind.String | TypeKind.Type
                | TypeKind.Scope | TypeKind.Path | TypeKind.Function;
            int resultBytes = resultUnion.HasValue && (kind & ~records) == 0
                ? checked((int)Data.GetTypeAllocSize(graph.Entry.ReturnType).GetFixedValue()) : kind switch
            {
                TypeKind.Null or TypeKind.Bool or TypeKind.Number or TypeKind.String or TypeKind.Type or TypeKind.Scope or TypeKind.Process or TypeKind.Connection => 0,
                TypeKind.Path => HpirPathImports.PathBytes,
                TypeKind.Function => HpirCallableAbi.Bytes,
                _ => throw new MsyncException($"Cannot display a REPL result of type {kind}.",
                    SessionResultSource()) { DiagnosticCode = "E0400" }
            };
            trace?.Metric("session.generation", session.Number);
            trace?.Metric("session.layout_lookup.inherited_hits", inheritedLayoutHits);
            trace?.Metric("session.layout_entries", program.Layouts.Count);
            trace?.Metric("session.result_record_bytes", resultBytes);
            var sessionScopeLayouts = newSessionScopeLayouts ?? session.HpirLayouts?.ScopeLayouts ?? [];
            trace?.Metric("session.scope_presentations", sessionScopeLayouts.Count);
            trace?.Metric("session.scope_allocation_sites", SessionAllocations.Count);
            trace?.Metric("session.type_witnesses.inherited", session.HpirTypes?.Literals.Count ?? 0);
            trace?.Metric("session.type_witnesses.total", program.TypeLiterals.Count);
            TypeRef[] witnesses = sessionTypeWitnesses!.ToArray();
            var textSlots = TextSlots();
            HashSet<int> scalarLayouts = session.HpirLayouts is { } inherited ? new(inherited.ScalarLayouts) : [];
            foreach (var field in graph.FutureFields)
                if (sessionScalarLayouts.Contains(field.Layout)) scalarLayouts.Add(field.Layout);
            trace?.Metric("session.scalar.reserved_layouts", sessionScalarLayouts.Count);
            trace?.Metric("session.scalar.completion_layouts", scalarLayouts.Count);
            HashSet<LlvmFieldCarrier> futureFields = session.HpirLayouts is { } inheritedFields ? new(inheritedFields.FutureFields) : [];
            futureFields.UnionWith(graph.FutureFields);
            var snapshots = SessionSnapshots();
            trace?.Metric("session.vector_layouts", snapshots.Count);
            var sessionIds = displaysFutures && !stableFields ? SessionLayoutsWithoutPresentedScope() : layoutIds;
            var retainedFutureFields = futureFields;
            if (!ReferenceEquals(sessionIds, layoutIds))
            {
                retainedFutureFields = new(futureFields);
                retainedFutureFields.RemoveWhere(field => !sessionIds.ContainsKey(field.Layout));
            }
            trace?.Metric("session.future_fields.presentation_retired", futureFields.Count - retainedFutureFields.Count);
            session.HpirLayouts = new(program.Layouts, sessionIds, TextLayoutIndex, aliasLayout, sessionPathLayout,
                sessionScopeLayouts, textSlots, snapshots) { ScalarLayouts = scalarLayouts, FutureFields = retainedFutureFields };
            session.HpirTypes = new(program.TypeLiterals, typeIds, witnesses);
            bool startsProcesses = program.Imports.Any(import => import.Service is HpirService.ProcessStart or HpirService.ProcessSpawn);
            trace?.Metric("session.process_owner", startsProcesses ? 1 : 0);
            bool mayRetainText = textSlots.Count != 0 || futureFields.Count != 0;
            bool storesFileReads = mayRetainText && program.Imports.Any(import => import.Service == HpirService.ReadFileText);
            bool storesLineReads = mayRetainText && program.Imports.Any(import => import.Service is HpirService.ReadLineText or HpirService.ReadStdinText);
            trace?.Metric("session.text.may_retain", mayRetainText ? 1 : 0);
            trace?.Metric("session.input_owner", storesLineReads ? 1 : 0);
            trace?.Metric("session.file_read_owner", storesFileReads ? 1 : 0);
            trace?.Metric("session.path_origins.relocations", sessionPathRelocations?.Count ?? 0);
            trace?.Metric("session.path_origins.prepared", preparedPathOrigins?.Count ?? 0);
            return new(program, session.Number, kind, sessionCellRelocations ?? new Dictionary<int, HpirSessionCell>())
            {
                Owner = session.Owner, Witnesses = witnesses, ReturnBytes = resultBytes, ResultUnion = resultUnion,
                HasScalarCompletions = futureFields.Count != 0,
                HasScopeCompletions = graph.FutureCaptures.Count != 0 || futureFields.Any(field =>
                    graph.SessionScopeLayouts?.ContainsKey(field.Layout) == true),
                ScopeLayouts = sessionScopeLayouts, AdmitsRetainedWork = startsProcesses || storesFileReads || storesLineReads, TextSlots = textSlots,
                StreamsRange = graph.SessionStreamsRange, DisplaysFutureScope = displaysFutures, SnapshotLayouts = snapshots,
                PathRelocations = sessionPathRelocations, PreparedPathOrigins = preparedPathOrigins
            };
        }

        private SourceSpan? SessionResultSource()
        {
            foreach (var block in graph.Entry.BasicBlocks)
                if (block.LastInstruction is LlvmReturnInstruction result
                    && ((result.ReturnValue as LlvmInstruction)?.Source ?? result.Source) is { } source)
                    return source;
            return graph.Entry.BasicBlocks[0].FirstInstruction?.Source;
        }
    }
}
