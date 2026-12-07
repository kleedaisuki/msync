using System.Runtime.CompilerServices;
using Msync.Core.Hpir;
using Msync.Runtime.Hpir;

namespace Msync.Runtime;

public sealed partial class RuntimeProfile
{
    private readonly Lock hpirGate = new();
    private readonly Dictionary<HpirProgram, HpirCensus> hpirImages = new(ReferenceEqualityComparer.Instance);
    private readonly ConditionalWeakTable<HpirProgram, ImageIdentity> hpirIdentities = new();

    internal HpirCensus BeginHpir(HpirProgram program) => new(
        hpirIdentities.GetValue(program, _ => new(Interlocked.Increment(ref nextImage))).Id,
        program.Functions.Count, InstructionSites);

    internal void PublishHpir(HpirProgram program, HpirCensus census)
    {
        lock (hpirGate)
        {
            if (hpirImages.TryGetValue(program, out HpirCensus? previous)) previous.Merge(census);
            else hpirImages.Add(program, census);
        }
    }

    private void CollectHpir(List<RuntimeProfileSample> samples)
    {
        lock (hpirGate)
        {
            foreach ((HpirProgram program, HpirCensus census) in hpirImages.OrderBy(static pair => pair.Value.Identity))
            {
                var diagnostics = new HpirDiagnostics(program, null, null);
                for (int index = 0; index < census.Functions.Length; index++)
                {
                    if (census.Functions[index] is not { } function) continue;
                    function.Collect(samples, program.Functions[index], diagnostics, census.Identity, index);
                }
            }
            hpirImages.Clear();
        }
    }

    internal sealed class HpirCensus(int identity, int functions, bool sites)
    {
        internal readonly int Identity = identity;
        internal readonly HpirFunctionCensus?[] Functions = new HpirFunctionCensus?[functions];

        internal HpirFunctionCensus For(int function) => Functions[function] ??= new(sites);

        internal void Merge(HpirCensus source)
        {
            for (int i = 0; i < Functions.Length; i++)
            {
                if (source.Functions[i] is not { } added) continue;
                if (Functions[i] is { } previous) previous.Merge(added);
                else Functions[i] = added;
            }
        }
    }

    internal sealed class HpirFunctionCensus(bool sites)
    {
        private static readonly HpirOp[] operations = Enum.GetValues<HpirOp>();
        private readonly ulong[] opcodes = new ulong[operations.Max(static op => (int)op) + 1];
        private readonly Dictionary<int, ulong>? instructions = sites ? [] : null;
        private readonly Dictionary<(int Site, int Target), ulong>? edges = sites ? [] : null;
        private readonly Dictionary<(int Site, int Target), ulong> calls = [];
        private readonly Dictionary<(int Site, HpirService Service, int Binding), (ulong Calls, ulong Inline, ulong Callback, ulong Bump)> imports = [];
        private readonly Dictionary<int, (ulong Integer, ulong System)> remainders = [];
        private long segmentAllocations, segmentReentries, reserved, released;
        private ulong entered, returned, machineInstructions, machineEntries, machineCalls, machineReturns, machineInlineCalls;
        private ulong machineAllocationsInline;
        private ulong machineAllocationsReady, machineAllocationsNoHeap, machineAllocationsCollection, machineAllocationsFailed;
        private long heapObjects, heapPayload, heapReserved, heapReused, collections, stackScans, roots, borrows, rootObjects;
        private ulong heap32, heap48, heap64, heapLarger;
        private long reclaimedObjects, reclaimedBytes, releasedBytes, tracedEdges, workspacePeak, liveBytesPeak;
        private long inputResultsReleased;
        private long borrowCandidates, borrowMatches, borrowCacheHits, borrowAdjacentHits, borrowMarkSkips, indexedObjects, borrowAdjacentLeafHits;
        private long prefixHeaders, prefixMatches, prefixAttempts;
        private long borrowOwnerProbes, borrowOwnerHits, borrowOwnerEvictions, borrowOwnerSearches;
        private long leafMarks, queuedMarks, traceKindClassifications, arrayTraceObjects, listTraceObjects;
        private int borrowOwnerCapacity;
        private long textReused, textAsciiCase, textUnicodeCase;
        private long textJoinItems, textJoinCodeUnits, formattedFields, formattedUnits;
        private long textRangeYields, textRangeExhaustions, textRangeCodeUnits;
        private ulong pathComponents, pathComponentInputs, pathComponentOutputs, pathNativeComponents, pathPredicates, pathPredicateInputs, pathPredicateTrue;
        private ulong pathHostLexical, pathPublishedTexts, pathPublishedUnits, pathReusedTexts;
        private ulong numberParseShortInteger, numberParseGeneral, numberParseInvalid;
        private ulong futureDemandReady, futureDemandResolve;
        private ulong futureLiftNodes, futureLiftEdges, futureLiftRaw;
        private ulong numberProbeHits, numberProbeMisses;
        private ulong rangeBufferGrowths, rangeBufferCopied, rangeBufferCapacity, rangePacks, rangePackedWords, rangePackedBytes;

        internal void EnterFrame(ulong hits = 1) => entered += hits;
        internal void Return() => returned++;

        internal void EnterSegment(bool reused, long reserved, long released)
        {
            if (reused) segmentReentries++;
            else segmentAllocations++;
            this.reserved += reserved;
            this.released += released;
        }

        internal void Step(HpirOp operation, int pc)
        {
            opcodes[(int)operation]++;
            if (instructions is not null) Count(instructions, pc, 1);
        }

        internal void MachineEnter() => machineEntries++;

        internal void MachineAllocation(HpirExecutor.MachineAllocationOutcome outcome)
        {
            switch (outcome)
            {
                case HpirExecutor.MachineAllocationOutcome.Ready: machineAllocationsReady++; break;
                case HpirExecutor.MachineAllocationOutcome.NoHeap: machineAllocationsNoHeap++; break;
                case HpirExecutor.MachineAllocationOutcome.Collection: machineAllocationsCollection++; break;
                case HpirExecutor.MachineAllocationOutcome.Failed: machineAllocationsFailed++; break;
            }
        }

        internal void MachineCall(int site, int target, ulong hits, ulong inlined = 0)
        {
            machineCalls += hits;
            machineInlineCalls += inlined;
            Count(calls, (site, target), hits);
        }

        internal void MachineReturn(ulong hits)
        {
            machineReturns += hits;
            returned += hits;
        }

        internal void MachineStep(HpirOp operation, int pc, ulong hits)
        {
            machineInstructions += hits;
            opcodes[(int)operation] += hits;
            if (instructions is not null) Count(instructions, pc, hits);
        }

        internal void Edge(int from, int to, ulong hits = 1)
        {
            if (edges is not null && hits != 0) Count(edges, (from, to), hits);
        }

        internal void Call(int from, int target) => Count(calls, (from, target), 1);

        internal void Import(int site, HpirImport import, ulong hits = 1, bool inline = false) =>
            AddImport((site, import.Service, import.Binding), hits, inline ? hits : 0);

        private void AddImport((int Site, HpirService Service, int Binding) site, ulong hits, ulong inline, ulong callback = 0, ulong bump = 0)
        {
            ref var count = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(imports, site, out _);
            count.Calls += hits;
            count.Inline += inline;
            count.Callback += callback;
            count.Bump += bump;
        }

        internal void StringReuse() => textReused++;

        internal void MachineRemainder(int site, ulong integer, ulong system)
        {
            ref var count = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(remainders, site, out _);
            count.Integer += integer;
            count.System += system;
        }

        internal void NumberTextParse(NumberTextPath path, ulong hits = 1)
        {
            if (path == NumberTextPath.ShortInteger) numberParseShortInteger += hits;
            else if (path == NumberTextPath.General) numberParseGeneral += hits;
            else numberParseInvalid += hits;
        }

        internal void FutureDemand(bool ready, ulong hits = 1)
        {
            if (ready) futureDemandReady += hits;
            else futureDemandResolve += hits;
        }

        internal void FutureLiftPublished(ulong nodes, ulong dependencies)
        {
            futureLiftNodes += nodes;
            futureLiftEdges += dependencies;
        }

        internal void FutureLiftRaw() => ++futureLiftRaw;

        internal void FutureNumberProbe(bool ready)
        {
            if (ready) ++numberProbeHits;
            else ++numberProbeMisses;
        }

        internal void Formatted(int fields, int units)
        {
            formattedFields += fields;
            formattedUnits += units;
        }

        internal void StringJoin(long items, int chars)
        {
            textJoinItems += items;
            textJoinCodeUnits += chars;
        }

        internal void StringCase(bool ascii)
        {
            if (ascii) textAsciiCase++;
            else textUnicodeCase++;
        }

        internal void TextRangePull(string? line)
        {
            if (line is null) textRangeExhaustions++;
            else
            {
                textRangeYields++;
                textRangeCodeUnits += line.Length;
            }
        }

        internal void RangeBufferGrow(ulong length, ulong capacity)
        {
            ++rangeBufferGrowths;
            rangeBufferCopied += length;
            rangeBufferCapacity = Math.Max(rangeBufferCapacity, capacity);
        }

        internal void RangePacked(ulong items, int stride)
        {
            ++rangePacks;
            if (stride == sizeof(ulong)) rangePackedWords += items;
            rangePackedBytes += items * (ulong)stride;
        }

        internal void MachineAllocationCallback(int site, HpirImport import) =>
            AddImport((site, import.Service, import.Binding), 0, 0, callback: 1);

        internal void MachineBumpAllocation(int site, HpirImport import, int payload, ulong hits)
        {
            ref var counts = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(
                imports, (site, import.Service, import.Binding), out _);
            hits -= counts.Callback;
            counts.Bump += hits;
            machineAllocationsInline += hits;
            heapObjects += (long)hits;
            heapPayload += payload * (long)hits;
            int extent = ((Math.Max(payload, 1) + 15) & ~15) + HpirHeap.MachineBlockHeaderBytes;
            switch (extent)
            {
                case 32: heap32 += hits; break;
                case 48: heap48 += hits; break;
                case 64: heap64 += hits; break;
                default: heapLarger += hits; break;
            }
        }

        internal void HeapAllocation(long payload, HpirHeap.Allocation allocation)
        {
            heapObjects++;
            heapPayload += payload;
            heapReserved += allocation.ReservedBytes;
            if (allocation.Reused) heapReused++;
            switch (allocation.ExtentBytes)
            {
                case 32: heap32++; break;
                case 48: heap48++; break;
                case 64: heap64++; break;
                default: heapLarger++; break;
            }
        }

        internal void PathComponent(int input, int output, bool native)
        {
            pathComponents++;
            pathComponentInputs += (ulong)input;
            pathComponentOutputs += (ulong)output;
            if (native) pathNativeComponents++;
        }

        internal void PathPredicate(int input, bool result)
        {
            pathPredicates++;
            pathPredicateInputs += (ulong)input;
            if (result) pathPredicateTrue++;
        }

        internal void PathHostLexical() => pathHostLexical++;

        internal void PathPublication(int raw, bool rawChanged, int native, bool nativeChanged)
        {
            if (rawChanged) { pathPublishedTexts++; pathPublishedUnits += (ulong)raw; }
            else pathReusedTexts++;
            if (nativeChanged) { pathPublishedTexts++; pathPublishedUnits += (ulong)native; }
        }

        internal void Collection(int frames, int locations, int borrowLocations, int marked, HpirHeap.Sweep sweep)
        {
            collections++;
            stackScans += frames;
            roots += locations;
            borrows += borrowLocations;
            rootObjects += marked;
            reclaimedObjects += sweep.ReclaimedObjects;
            reclaimedBytes += sweep.ReclaimedBytes;
            releasedBytes += sweep.ReleasedBytes;
            inputResultsReleased += sweep.InputResultsReleased;
            tracedEdges += sweep.TracedEdges;
            leafMarks += sweep.LeafMarks;
            queuedMarks += sweep.QueuedMarks;
            traceKindClassifications += sweep.TraceKindClassifications;
            arrayTraceObjects += sweep.ArrayTraceObjects;
            listTraceObjects += sweep.ListTraceObjects;
            borrowCandidates += sweep.BorrowCandidates;
            borrowMatches += sweep.BorrowMatches;
            borrowCacheHits += sweep.BorrowCacheHits;
            borrowAdjacentHits += sweep.BorrowAdjacentHits;
            borrowAdjacentLeafHits += sweep.BorrowAdjacentLeafHits;
            borrowMarkSkips += sweep.BorrowMarkSkips;
            borrowOwnerProbes += sweep.BorrowOwnerProbes;
            borrowOwnerHits += sweep.BorrowOwnerHits;
            borrowOwnerEvictions += sweep.BorrowOwnerEvictions;
            borrowOwnerSearches += sweep.BorrowOwnerSearches;
            borrowOwnerCapacity = Math.Max(borrowOwnerCapacity, sweep.BorrowOwnerCapacity);
            prefixHeaders += sweep.PrefixHeaders;
            prefixMatches += sweep.PrefixMatches;
            prefixAttempts += sweep.PrefixAttempts;
            indexedObjects += sweep.IndexedObjects;
            workspacePeak = Math.Max(workspacePeak, sweep.TraceWorkspaceBytes);
            liveBytesPeak = Math.Max(liveBytesPeak, sweep.LiveBytes);
        }

        private static void Count<TKey>(Dictionary<TKey, ulong> counter, TKey key, ulong count) where TKey : notnull =>
            System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(counter, key, out _) += count;

        internal void Merge(HpirFunctionCensus added)
        {
            entered += added.entered;
            returned += added.returned;
            machineInstructions += added.machineInstructions;
            machineEntries += added.machineEntries;
            machineCalls += added.machineCalls;
            machineInlineCalls += added.machineInlineCalls;
            machineReturns += added.machineReturns;
            machineAllocationsReady += added.machineAllocationsReady;
            machineAllocationsNoHeap += added.machineAllocationsNoHeap;
            machineAllocationsCollection += added.machineAllocationsCollection;
            machineAllocationsFailed += added.machineAllocationsFailed;
            machineAllocationsInline += added.machineAllocationsInline;
            segmentAllocations += added.segmentAllocations;
            segmentReentries += added.segmentReentries;
            reserved += added.reserved;
            released += added.released;
            heapObjects += added.heapObjects;
            heapPayload += added.heapPayload;
            heapReserved += added.heapReserved;
            heapReused += added.heapReused;
            heap32 += added.heap32;
            heap48 += added.heap48;
            heap64 += added.heap64;
            heapLarger += added.heapLarger;
            collections += added.collections;
            stackScans += added.stackScans;
            roots += added.roots;
            borrows += added.borrows;
            rootObjects += added.rootObjects;
            reclaimedObjects += added.reclaimedObjects;
            reclaimedBytes += added.reclaimedBytes;
            releasedBytes += added.releasedBytes;
            inputResultsReleased += added.inputResultsReleased;
            tracedEdges += added.tracedEdges;
            leafMarks += added.leafMarks;
            queuedMarks += added.queuedMarks;
            traceKindClassifications += added.traceKindClassifications;
            arrayTraceObjects += added.arrayTraceObjects;
            listTraceObjects += added.listTraceObjects;
            borrowCandidates += added.borrowCandidates;
            borrowMatches += added.borrowMatches;
            borrowCacheHits += added.borrowCacheHits;
            borrowAdjacentHits += added.borrowAdjacentHits;
            borrowAdjacentLeafHits += added.borrowAdjacentLeafHits;
            borrowMarkSkips += added.borrowMarkSkips;
            borrowOwnerProbes += added.borrowOwnerProbes;
            borrowOwnerHits += added.borrowOwnerHits;
            borrowOwnerEvictions += added.borrowOwnerEvictions;
            borrowOwnerSearches += added.borrowOwnerSearches;
            borrowOwnerCapacity = Math.Max(borrowOwnerCapacity, added.borrowOwnerCapacity);
            prefixHeaders += added.prefixHeaders;
            prefixMatches += added.prefixMatches;
            prefixAttempts += added.prefixAttempts;
            indexedObjects += added.indexedObjects;
            textReused += added.textReused;
            textJoinItems += added.textJoinItems;
            formattedFields += added.formattedFields;
            formattedUnits += added.formattedUnits;
            textJoinCodeUnits += added.textJoinCodeUnits;
            textAsciiCase += added.textAsciiCase;
            textUnicodeCase += added.textUnicodeCase;
            textRangeYields += added.textRangeYields;
            textRangeExhaustions += added.textRangeExhaustions;
            textRangeCodeUnits += added.textRangeCodeUnits;
            pathComponents += added.pathComponents;
            pathComponentInputs += added.pathComponentInputs;
            pathComponentOutputs += added.pathComponentOutputs;
            pathNativeComponents += added.pathNativeComponents;
            pathPredicates += added.pathPredicates;
            pathPredicateInputs += added.pathPredicateInputs;
            pathPredicateTrue += added.pathPredicateTrue;
            pathHostLexical += added.pathHostLexical;
            pathPublishedTexts += added.pathPublishedTexts;
            pathPublishedUnits += added.pathPublishedUnits;
            pathReusedTexts += added.pathReusedTexts;
            numberParseShortInteger += added.numberParseShortInteger;
            numberParseGeneral += added.numberParseGeneral;
            numberParseInvalid += added.numberParseInvalid;
            futureDemandReady += added.futureDemandReady;
            futureDemandResolve += added.futureDemandResolve;
            futureLiftNodes += added.futureLiftNodes;
            futureLiftEdges += added.futureLiftEdges;
            futureLiftRaw += added.futureLiftRaw;
            numberProbeHits += added.numberProbeHits;
            numberProbeMisses += added.numberProbeMisses;
            rangePacks += added.rangePacks;
            rangePackedWords += added.rangePackedWords;
            rangePackedBytes += added.rangePackedBytes;
            rangeBufferGrowths += added.rangeBufferGrowths;
            rangeBufferCopied += added.rangeBufferCopied;
            rangeBufferCapacity = Math.Max(rangeBufferCapacity, added.rangeBufferCapacity);
            workspacePeak = Math.Max(workspacePeak, added.workspacePeak);
            liveBytesPeak = Math.Max(liveBytesPeak, added.liveBytesPeak);
            for (int i = 0; i < opcodes.Length; i++) opcodes[i] += added.opcodes[i];
            foreach (var pair in added.calls) Count(calls, pair.Key, pair.Value);
            foreach (var (site, counts) in added.imports) AddImport(site, counts.Calls, counts.Inline, counts.Callback, counts.Bump);
            foreach (var (site, counts) in added.remainders) MachineRemainder(site, counts.Integer, counts.System);
            if (instructions is not null)
                foreach (var pair in added.instructions!) Count(instructions, pair.Key, pair.Value);
            if (edges is not null)
                foreach (var pair in added.edges!) Count(edges, pair.Key, pair.Value);
        }

        internal void Collect(List<RuntimeProfileSample> samples, HpirFunction function, HpirDiagnostics diagnostics,
            int image, int index)
        {
            var attributes = new Dictionary<string, string>
            {
                ["image.id"] = Number(image), ["function.id"] = Number(index), ["function.name"] = function.Name,
                ["ir.kind"] = "hpir"
            };
            ulong total = 0;
            foreach (HpirOp operation in operations)
            {
                ulong hits = opcodes[(int)operation];
                if (hits == 0) continue;
                total += hits;
                samples.Add(new("vm.opcode", new(attributes) { ["opcode"] = operation.ToString() }, new() { ["hits"] = hits }));
            }
            ulong arguments = (ulong)function.Parameters.Count * (ulong)entered;
            ulong argumentBytes = (ulong)function.Parameters.Sum(static value => (long)value.Width) * (ulong)entered;
            samples.Add(new("vm.function", WithSource(new(attributes), -1), new()
            {
                ["calls"] = (ulong)entered, ["returns"] = (ulong)returned, ["instructions"] = total,
                ["machine_instructions"] = machineInstructions, ["machine_entries"] = machineEntries,
                ["machine_calls"] = machineCalls, ["machine_returns"] = machineReturns,
                ["machine_inline_calls"] = machineInlineCalls,
                ["machine_allocations_ready"] = machineAllocationsReady,
                ["machine_allocations_no_heap"] = machineAllocationsNoHeap,
                ["machine_allocations_collection"] = machineAllocationsCollection,
                ["machine_allocations_failed"] = machineAllocationsFailed,
                ["machine_allocations_inline"] = machineAllocationsInline,
                ["stack_frames"] = (ulong)entered, ["stack_frame_bytes"] = (ulong)function.FrameBytes * (ulong)entered,
                ["stack_segment_allocations"] = (ulong)segmentAllocations, ["stack_segment_reentries"] = (ulong)segmentReentries,
                ["stack_segment_native_bytes"] = (ulong)reserved, ["stack_segment_replaced_bytes"] = (ulong)released,
                ["call_arguments_copied"] = arguments, ["call_physical_argument_bytes"] = argumentBytes,
                ["native_heap_objects"] = (ulong)heapObjects, ["native_heap_payload_bytes"] = (ulong)heapPayload,
                ["native_heap_reserved_bytes"] = (ulong)heapReserved, ["native_heap_reused_objects"] = (ulong)heapReused,
                ["native_heap_bump_objects"] = (ulong)(heapObjects - heapReused),
                ["native_heap_extent_32_objects"] = heap32, ["native_heap_extent_48_objects"] = heap48,
                ["native_heap_extent_64_objects"] = heap64, ["native_heap_larger_objects"] = heapLarger,
                ["text_inputs_reused"] = (ulong)textReused, ["text_ascii_case"] = (ulong)textAsciiCase,
                ["text_join_items"] = (ulong)textJoinItems, ["text_join_code_units"] = (ulong)textJoinCodeUnits,
                ["text_format_fields"] = (ulong)formattedFields, ["text_format_code_units"] = (ulong)formattedUnits,
                ["text_unicode_case"] = (ulong)textUnicodeCase,
                ["text_range_yields"] = (ulong)textRangeYields, ["text_range_exhaustions"] = (ulong)textRangeExhaustions,
                ["text_range_code_units"] = (ulong)textRangeCodeUnits,
                ["path_component_projections"] = pathComponents, ["path_component_input_units"] = pathComponentInputs,
                ["path_component_output_units"] = pathComponentOutputs, ["path_component_native_spellings"] = pathNativeComponents,
                ["path_lexical_predicates"] = pathPredicates, ["path_predicate_true"] = pathPredicateTrue,
                ["path_predicate_input_units"] = pathPredicateInputs,
                ["path_host_lexical_operations"] = pathHostLexical,
                ["path_published_texts"] = pathPublishedTexts, ["path_published_units"] = pathPublishedUnits,
                ["path_reused_texts"] = pathReusedTexts,
                ["text_number_parse_short_integer"] = numberParseShortInteger,
                ["text_number_parse_general"] = numberParseGeneral,
                ["text_number_parse_invalid"] = numberParseInvalid,
                ["future_demands_ready"] = futureDemandReady,
                ["future_demands_resolved"] = futureDemandResolve,
                ["future_lift_nodes"] = futureLiftNodes,
                ["future_lift_dependencies"] = futureLiftEdges,
                ["future_lift_raw_results"] = futureLiftRaw,
                ["future_number_probe_hits"] = numberProbeHits,
                ["future_number_probe_misses"] = numberProbeMisses,
                ["range_packs"] = rangePacks, ["range_packed_words"] = rangePackedWords, ["range_packed_bytes"] = rangePackedBytes,
                ["range_buffer_growths"] = rangeBufferGrowths, ["range_buffer_copied_items"] = rangeBufferCopied,
                ["range_buffer_peak_capacity"] = rangeBufferCapacity,
                ["gc_collections"] = (ulong)collections, ["gc_stack_frames"] = (ulong)stackScans,
                ["gc_root_locations"] = (ulong)roots, ["gc_borrow_locations"] = (ulong)borrows,
                ["gc_root_objects"] = (ulong)rootObjects,
                ["gc_reclaimed_objects"] = (ulong)reclaimedObjects, ["gc_reclaimed_bytes"] = (ulong)reclaimedBytes,
                ["gc_released_bytes"] = (ulong)releasedBytes, ["gc_traced_edges"] = (ulong)tracedEdges,
                ["gc_input_results_released"] = (ulong)inputResultsReleased,
                ["gc_leaf_marks"] = (ulong)leafMarks, ["gc_queued_marks"] = (ulong)queuedMarks,
                ["gc_trace_kind_classifications"] = (ulong)traceKindClassifications,
                ["gc_array_trace_objects"] = (ulong)arrayTraceObjects, ["gc_list_trace_objects"] = (ulong)listTraceObjects,
                ["gc_trace_kind_reuses"] = (ulong)(leafMarks + queuedMarks - traceKindClassifications),
                ["gc_borrow_candidates"] = (ulong)borrowCandidates, ["gc_borrow_matches"] = (ulong)borrowMatches,
                ["gc_borrow_cache_hits"] = (ulong)borrowCacheHits,
                ["gc_borrow_adjacent_hits"] = (ulong)borrowAdjacentHits,
                ["gc_borrow_adjacent_leaf_hits"] = (ulong)borrowAdjacentLeafHits,
                ["gc_borrow_mark_skips"] = (ulong)borrowMarkSkips,
                ["gc_borrow_owner_lookups"] = (ulong)(borrowCandidates - borrowCacheHits),
                ["gc_borrow_owner_cache_probes"] = (ulong)borrowOwnerProbes,
                ["gc_borrow_owner_cache_hits"] = (ulong)borrowOwnerHits,
                ["gc_borrow_owner_cache_evictions"] = (ulong)borrowOwnerEvictions,
                ["gc_borrow_owner_binary_searches"] = (ulong)borrowOwnerSearches,
                ["gc_borrow_owner_cache_capacity"] = (ulong)borrowOwnerCapacity,
                ["gc_borrow_prefix_attempts"] = (ulong)prefixAttempts,
                ["gc_borrow_prefix_headers"] = (ulong)prefixHeaders,
                ["gc_borrow_prefix_matches"] = (ulong)prefixMatches,
                ["gc_indexed_objects"] = (ulong)indexedObjects,
                ["gc_workspace_peak_bytes"] = (ulong)workspacePeak, ["gc_live_peak_bytes"] = (ulong)liveBytesPeak
            }));
            if (instructions is not null)
                foreach ((int site, ulong hits) in instructions.OrderBy(static pair => pair.Key))
                    samples.Add(new("vm.instruction", Site(site, function.Instructions[site].Op.ToString()), new() { ["hits"] = hits }));
            if (edges is not null)
                foreach (var (edge, hits) in edges.OrderBy(static pair => pair.Key))
                    samples.Add(new("vm.edge", SiteOperand(edge.Site, "target.instruction", edge.Target), new() { ["hits"] = hits }));
            foreach (var (call, hits) in calls.OrderBy(static pair => pair.Key))
                samples.Add(new("vm.call", SiteOperand(call.Site, "target.function.id", call.Target), new() { ["hits"] = hits }));
            foreach (var (site, counts) in remainders.OrderBy(static pair => pair.Key))
                samples.Add(new("vm.number.remainder", Site(site, "RemF64"), new()
                {
                    ["integer_hits"] = counts.Integer, ["system_hits"] = counts.System,
                    ["hits"] = counts.Integer + counts.System
                }));
            foreach (var (import, counts) in imports.OrderBy(static pair => pair.Key))
            {
                var site = SiteOperand(import.Site, "native.binding", import.Binding);
                site["native.name"] = import.Service switch
                {
                    HpirService.MathF64 => "math." + HpirScalarImports.MathName((HpirMathOp)import.Binding),
                    HpirService.String => HpirStringImports.Name((HpirStringOp)import.Binding),
                    HpirService.Regex => HpirRegexImports.Name(HpirRegexImports.Decode(import.Binding).Operation),
                    HpirService.RegexFind => "regex.find",
                    HpirService.PathSelection => "path.selection.capture",
                    HpirService.LiveTransferSelection => "transfer.live_selection",
                    HpirService.LivePathBatch => "transfer.live_path_batch",
                    HpirService.LivePathSnapshotTransfer => "transfer.path_snapshot",
                    HpirService.TextRangeSource => HpirTextRangeImports.DecodeSource(import.Binding).Source == HpirTextRangeSource.Stdin
                        ? "io.stdin_lines" : "io.read_lines",
                    HpirService.RangeTransform => "ranges.transform.capture",
                    HpirService.RangeTransformTake => "ranges.transform.take",
                    HpirService.RangeTransformOpen => "ranges.transform.open",
                    HpirService.RangeBound => $"ranges.{HpirTransformImports.BoundName(HpirTransformImports.DecodeBound(import.Binding).Operation)}.bound",
                    HpirService.RangeBufferGrow => "ranges.materialize.grow",
                    HpirService.RangePackWords => "ranges.materialize.pack_words",
                    HpirService.TextRangeOpen => "text_range.open",
                    HpirService.TextRangeNext => "text_range.next",
                    HpirService.TextRangeClose => "text_range.close",
                    HpirService.TextRangeJoin => "string.join.live",
                    HpirService.AppendTextChunk => "text.append_chunk",
                    HpirService.FormatF64 => "format.number",
                    HpirService.ParseF64 => "parse.number",
                    HpirService.ParseBool => "parse.bool",
                    HpirService.ParsePathF64 => "path.parse_number",
                    HpirService.ParsePathBool => "path.parse_bool",
                    HpirService.Path => "path." + HpirPathImports.Decode(import.Binding).Op,
                    HpirService.CreateDirectories => HpirDirectoryCreationImports.Name,
                    HpirService.RenameFile => "fs.rename",
                    HpirService.DirectorySource => HpirDirectoryImports.DecodeSource(import.Binding).Recursive
                        ? "fs.recursive_directory_iterator" : "fs.directory_iterator",
                    HpirService.DirectoryOpen => import.Binding == 0 ? "fs.directory.open" : "fs.path_selection.open",
                    HpirService.DirectoryNext => "fs.directory.next",
                    HpirService.DirectoryClose => "fs.directory.close",
                    HpirService.FileMetadata => HpirFileMetadataImports.NativeName(HpirFileMetadataImports.Decode(import.Binding).Operation),
                    HpirService.LiveTransfer => "transfer.live",
                    HpirService.SharedTransfer => "transfer.prepared_shared",
                    HpirService.LiveTransferFutureText => "transfer.live_text_completion",
                    HpirService.LiveTransferBoolText => "transfer.live_bool_text",
                    HpirService.LiveTransferNumberText => "transfer.live_number_text",
                    HpirService.ReadFileText => "io.read_text",
                    HpirService.WriteFileText => HpirFileTextWriteImports.NativeName(HpirFileTextWriteImports.Decode(import.Binding).Append),
                    HpirService.FileBytesOpen => HpirFileByteImports.NativeName((import.Binding & 1) != 0),
                    HpirService.FileBytesChunk => import.Binding == 0 ? "io.bytes.chunk" : "io.bytes.finish",
                    HpirService.ReadLineText => "io.read_line",
                    HpirService.ReadStdinText => "io.read_stdin",
                    HpirService.TextFormat => "text.format",
                    HpirService.ConcatTextPending => "string.concat.completion",
                    HpirService.DemandText => "future.text.demand",
                    HpirService.TextIsNull => "future.text.is_null",
                    HpirService.TextParseNumber => "future.text.parse_number",
                    HpirService.TextParseBool => "future.text.parse_bool",
                    HpirService.ProcessStart => "process.start",
                    HpirService.ProcessSpawn => "process.spawn",
                    HpirService.ProcessControl => HpirProcessLibraryImports.Name((HpirProcessControl)import.Binding),
                    HpirService.ProcessExit => "process.exit_code",
                    HpirService.ProcessSuccess => "process.success",
                    HpirService.ProcessStdout => "process.stdout",
                    HpirService.ProcessStderr => "process.stderr",
                    HpirService.TypeName => "meta.type_name",
                    HpirService.ProcessTextReady => import.Binding == 0 ? "process.stdout.ready" : "process.stderr.ready",
                    HpirService.Fail when import.Binding == (int)HpirFailure.RangeIndex => "ranges.at.failure",
                    HpirService.WriteText => HpirScalarImports.TextOutputName((HpirTextOutput)import.Binding),
                    _ => import.Service.ToString()
                };
                if (import.Service is HpirService.AllocateObject or HpirService.AllocateSessionScope or HpirService.FormatF64)
                    site["allocation.layout"] = Number(import.Binding);
                samples.Add(new("vm.native", site, new() { ["calls"] = counts.Calls, ["machine_inline_calls"] = counts.Inline, ["native_inline_bump_allocations"] = counts.Bump }));
            }

            Dictionary<string, string> Site(int site, string opcode) => WithSource(new(attributes)
                { ["instruction"] = Number(site), ["opcode"] = opcode }, site);
            Dictionary<string, string> SiteOperand(int site, string key, int value) => WithSource(new(attributes)
                { ["instruction"] = Number(site), [key] = Number(value) }, site);
            Dictionary<string, string> WithSource(Dictionary<string, string> row, int site)
            {
                if (diagnostics.Source(index, site) is not { } source) return row;
                row["source.file"] = source.Source;
                row["source.offset"] = Number(source.Start);
                row["source.length"] = Number(source.Length);
                return row;
            }
        }
    }
}
