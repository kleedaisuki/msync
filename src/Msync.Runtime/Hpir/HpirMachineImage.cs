using System.Globalization;
using System.Runtime.InteropServices;
using Msync.Core;
using Msync.Core.Hpir;

namespace Msync.Runtime.Hpir;

internal sealed unsafe partial class HpirMachineImage : IDisposable
{
    private readonly List<NativeCodePage> pages = [];
    private readonly nint[] stubs;
    private readonly int[]? counterStarts;
    private bool[]? inlineCounterFunctions;
    private HpirLlvmJit? llvm;
    private HpirLlvmObjectCache? llvmCache;
    private bool llvmCacheOpened;
    private nint* entries;
    private nint* helpers;

    internal HpirMachineImage(HpirProgram program, bool observe, bool useLlvm = false)
    {
        if (program.Stage != HpirStage.Executable)
            throw new MsyncException("HPIR image must be bound before machine code emission");
        Program = program;
        UsesLlvm = useLlvm || !BaselineSupported;
        stubs = new nint[program.Functions.Count];
        if (observe)
        {
            counterStarts = new int[stubs.Length];
            int counters = 0;
            for (int id = 0; id < counterStarts.Length; id++)
            {
                counterStarts[id] = counters;
                counters = checked(counters + program.Functions[id].Instructions.Length * CountersPerInstruction);
            }
            CounterCount = counters;
        }
        entries = (nint*)NativeMemory.AllocZeroed((nuint)stubs.Length * 2, (nuint)sizeof(nint));
    }

    internal HpirProgram Program { get; }
    internal int CounterCount { get; }
    internal int CompiledCount { get; private set; }
    internal long CodeBytes { get; private set; }
    internal long ObjectBytes => llvm?.ObjectBytes ?? 0;
    internal bool UsesLlvm { get; }
    internal string Backend => UsesLlvm ? "llvm" : "x64";
    private static bool BaselineSupported => RuntimeInformation.ProcessArchitecture == Architecture.X64 && NativeCodePage.IsSupported;
    internal static bool IsSupported => BaselineSupported || HpirLlvmJit.IsSupported;
    // The first row supplies direct call targets, the second supplies
    // function-local resume tables. Both have immutable published entries.
    private nint Target(int id) => entries[id];

    internal static HpirMachineImage Compile(HpirProgram program, bool observe = false, RuntimeTimeline? timeline = null,
        CancellationToken token = default, bool useLlvm = false)
    {
        var image = new HpirMachineImage(program, observe, useLlvm);
        try
        {
            image.Publish(0, program.Functions.Count, timeline, token);
            return image;
        }
        catch (Exception failure)
        {
            try { image.Dispose(); }
            catch (Exception cleanup)
            {
                throw new AggregateException("HPIR machine emission and cleanup failed.", failure, cleanup);
            }
            throw;
        }
    }

    internal void PublishFunction(int id, RuntimeTimeline? timeline, CancellationToken token)
    {
        System.Diagnostics.Debug.Assert(entries[id] == 0);
        Publish(id, 1, timeline, token);
    }

    private void Publish(int first, int count, RuntimeTimeline? timeline, CancellationToken token)
    {
        using RuntimeTimelineScope? trace = timeline?.Begin("hpir.machine.emit");
        trace?.SetAttribute("jit.backend", Backend);
        try
        {
            if (UsesLlvm)
            {
                PublishLlvm(first, count, timeline, trace, token);
                return;
            }
            if (!BaselineSupported) throw new PlatformNotSupportedException("HPIR baseline machine blocks require x64 executable pages");
            var emitter = new X64(this, first, count);
            for (int id = first; id < first + count; id++)
            {
                token.ThrowIfCancellationRequested();
                EmitFunction(emitter, id, timeline);
            }
            token.ThrowIfCancellationRequested();
            byte[] bytes = emitter.Finish();
            trace?.SetMetric("functions", count);
            trace?.SetMetric("code.bytes", bytes.Length);
            if (trace is not null && counterStarts is not null)
            {
                int end = first + count == stubs.Length ? CounterCount : counterStarts[first + count];
                trace.SetMetric("profile.counters", end - counterStarts[first]);
            }
            trace?.SetMetric("guest.inline_service_sites", emitter.InlineServiceSites);
            trace?.SetMetric("guest.inline_leaf_sites", emitter.InlineLeafSites);
            trace?.SetMetric("guest.numeric_leaf_sites", emitter.NumericInlineLeafSites);
            trace?.SetMetric("guest.leaf_targets_analyzed", emitter.LeafTargetsAnalyzed);
            trace?.SetMetric("guest.leaf_admission_cache_hits", emitter.LeafAdmissionCacheHits);
            trace?.SetMetric("guest.leaf_instructions_examined", emitter.LeafInstructionsExamined);
            trace?.SetMetric("guest.leaf_rejected_size", emitter.LeafSizeRejections);
            trace?.SetMetric("guest.leaf_rejected_effect", emitter.LeafEffectRejections);
            trace?.SetMetric("guest.leaf_rejected_frame_address", emitter.LeafFrameRejections);
            trace?.SetMetric("guest.leaf_rejected_native_helper", emitter.LeafHelperRejections);
            trace?.SetMetric("guest.direct_cached_sites", emitter.CachedCallSites);
            trace?.SetMetric("guest.direct_late_sites", emitter.LateCallSites);
            trace?.SetMetric("scalar.forwarded_operands", emitter.ForwardedOperands);
            trace?.SetMetric("scalar.elided_stores", emitter.ElidedStores);
            trace?.SetMetric("number.constants_scanned", emitter.NumericConstantsScanned);
            trace?.SetMetric("number.remainder_integer_sites", emitter.RemainderIntegerSites);
            trace?.SetMetric("number.remainder_sign_split_sites", emitter.RemainderSignSplitSites);
            trace?.SetMetric("number.remainder_power_of_two_sites", emitter.RemainderPowerOfTwoSites);
            trace?.SetMetric("number.remainder_system_sites", emitter.RemainderSystemSites);
            PublishPage(emitter, bytes, first, count, timeline);
        }
        catch (Exception failure)
        {
            trace?.Fail(failure);
            throw;
        }
    }

    private void PublishLlvm(int first, int count, RuntimeTimeline? timeline, RuntimeTimelineScope? trace,
        CancellationToken token)
    {
        llvm ??= new(observeObjects: timeline is not null, functions: Program.Functions);
        BindLlvmHelpers(timeline);
        if (!llvmCacheOpened)
        {
            llvmCacheOpened = true;
            if (helpers[FmodSlot] != 0)
                llvmCache = HpirLlvmObjectCache.Open(Program, llvm, CounterCount != 0, timeline);
        }
        string[] names = new string[count];
        for (int i = 0; i < count; i++)
            names[i] = LlvmEmitter.Name(first + i);
        trace?.SetMetric("functions", count);
        trace?.SetMetric("function.first", first);
        trace?.SetAttribute("cache", llvmCache is null ? "disabled" : "miss");
        long previous = llvm.TextBytes, previousObject = llvm.ObjectBytes;
        byte[]? key = llvmCache?.Key(first, count, timeline);
        nint[]? targets = null;
        if (key is not null && llvmCache!.Read(key, timeline) is { } cached)
        {
            try
            {
                targets = llvm.LoadObjects(cached, names, timeline, token);
                trace?.SetAttribute("cache", "hit");
            }
            catch (MsyncException miss) when (miss.DiagnosticCode == "E0402")
            {
                trace?.SetAttribute("cache", "recompile");
                trace?.SetAttribute("cache.reason", miss.Message);
            }
        }
        targets ??= CompileLlvm(first, names, key, timeline, trace, token);
        using RuntimeTimelineScope? publish = timeline?.Begin("hpir.machine.publish");
        publish?.SetAttribute("jit.backend", Backend);
        publish?.SetMetric("entry.points", targets.Length);
        publish?.SetMetric("code.bytes", llvm.TextBytes - previous);
        publish?.SetMetric("object.bytes", llvm.ObjectBytes - previousObject);
        for (int i = 0; i < targets.Length; i++) entries[first + i] = targets[i];
        CompiledCount += count;
        CodeBytes = llvm.TextBytes;
    }

    private nint[] CompileLlvm(int first, string[] names, byte[]? key, RuntimeTimeline? timeline,
        RuntimeTimelineScope? trace, CancellationToken token)
    {
        LlvmEmitter emitter = new(this, first, names.Length);
        for (int i = 0; i < names.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            EmitLlvmFunction(emitter, first + i, timeline, token);
        }
        trace?.SetMetric("ir.utf8_bytes", emitter.Length);
        trace?.SetMetric("guest.instruction_blocks", emitter.InstructionBlocks);
        trace?.SetMetric("guest.resume_entries", emitter.ResumeEntries);
        trace?.SetMetric("guest.direct_call_sites", emitter.DirectCalls);
        trace?.SetMetric("guest.linked_call_sites", emitter.LinkedCalls);
        trace?.SetMetric("guest.host_call_sites", emitter.HostCalls);
        trace?.SetMetric("guest.inline_service_sites", emitter.InlineServices);
        trace?.SetMetric("process.projection_sites", emitter.ProcessProjectionSites);
        trace?.SetMetric("connection.remote_qualification_sites", emitter.RemoteQualificationSites);
        trace?.SetMetric("future.lift_graph_sites", emitter.FutureLiftSites);
        trace?.SetMetric("future.lift_raw_bailout_sites", emitter.FutureLiftRawBailoutSites);
        RecordLlvmNumbers(trace, emitter, 0, 0, 0, 0, 0);
        string ir = emitter.ToString();
        if (key is null) return llvm!.Compile(ir, names, timeline, token);
        nint[] targets = llvm!.Compile(ir, names, timeline, token, out byte[][] objects);
        llvmCache!.Write(key, objects, timeline);
        return targets;
    }

    private void EmitLlvmFunction(LlvmEmitter emitter, int id, RuntimeTimeline? timeline, CancellationToken token)
    {
        using RuntimeTimelineScope? body = timeline?.Begin("hpir.machine.emit.function");
        if (body is null)
        {
            emitter.Function(id, counterStarts?[id] ?? 0, token);
            return;
        }
        HpirFunction function = Program.Functions[id];
        body.SetAttribute("jit.backend", Backend);
        body.SetAttribute("function.id", id.ToString(CultureInfo.InvariantCulture));
        body.SetAttribute("function.name", function.Name);
        if (function.Sources.Count != 0) body.SetSource(function.Sources[0].Source);
        body.SetMetric("instructions", function.Instructions.Length);
        int size = emitter.Length, blocks = emitter.InstructionBlocks, resumes = emitter.ResumeEntries, direct = emitter.DirectCalls,
            linked = emitter.LinkedCalls, hosted = emitter.HostCalls, inlined = emitter.InlineServices;
        int constants = emitter.NumericConstantsScanned, integer = emitter.RemainderIntegerSites,
            powers = emitter.RemainderPowerOfTwoSites, system = emitter.RemainderSystemSites;
        int hardwareExact = emitter.HardwareExactIntegerSites;
        int projections = emitter.ProcessProjectionSites, qualifications = emitter.RemoteQualificationSites;
        int liftGraphs = emitter.FutureLiftSites, liftRawBailouts = emitter.FutureLiftRawBailoutSites;
        try
        {
            emitter.Function(id, counterStarts?[id] ?? 0, token);
            body.SetMetric("ir.utf8_bytes", emitter.Length - size);
            body.SetMetric("guest.instruction_blocks", emitter.InstructionBlocks - blocks);
            body.SetMetric("guest.resume_entries", emitter.ResumeEntries - resumes);
            body.SetMetric("guest.direct_call_sites", emitter.DirectCalls - direct);
            body.SetMetric("guest.linked_call_sites", emitter.LinkedCalls - linked);
            body.SetMetric("guest.host_call_sites", emitter.HostCalls - hosted);
            body.SetMetric("guest.inline_service_sites", emitter.InlineServices - inlined);
            body.SetMetric("process.projection_sites", emitter.ProcessProjectionSites - projections);
            body.SetMetric("connection.remote_qualification_sites", emitter.RemoteQualificationSites - qualifications);
            body.SetMetric("future.lift_graph_sites", emitter.FutureLiftSites - liftGraphs);
            body.SetMetric("future.lift_raw_bailout_sites", emitter.FutureLiftRawBailoutSites - liftRawBailouts);
            RecordLlvmNumbers(body, emitter, constants, integer, powers, system, hardwareExact);
        }
        catch (Exception failure)
        {
            body.Fail(failure);
            throw;
        }
    }

    private static void RecordLlvmNumbers(RuntimeTimelineScope? trace, LlvmEmitter emitter, int constants,
        int integer, int powers, int system, int hardwareExact)
    {
        trace?.SetMetric("number.constants_scanned", emitter.NumericConstantsScanned - constants);
        trace?.SetMetric("number.remainder_integer_sites", emitter.RemainderIntegerSites - integer);
        trace?.SetMetric("number.remainder_power_of_two_sites", emitter.RemainderPowerOfTwoSites - powers);
        trace?.SetMetric("number.remainder_system_sites", emitter.RemainderSystemSites - system);
        trace?.SetMetric("number.hardware_exact_integer_sites", emitter.HardwareExactIntegerSites - hardwareExact);
    }

    private void EmitFunction(X64 emitter, int id, RuntimeTimeline? timeline)
    {
        HpirFunction function = Program.Functions[id];
        using RuntimeTimelineScope? body = timeline?.Begin("hpir.machine.emit.function");
        if (body is null)
        {
            emitter.Function(id, function, counterStarts?[id] ?? 0);
            return;
        }

        body.SetAttribute("function.id", id.ToString(CultureInfo.InvariantCulture));
        body.SetAttribute("function.name", function.Name);
        if (function.Sources.Count != 0) body.SetSource(function.Sources[0].Source);
        try
        {
            int start = emitter.Length;
            int leaves = emitter.InlineLeafSites;
            int numericLeaves = emitter.NumericInlineLeafSites;
            int leafLeafTargetsAnalyzed = emitter.LeafTargetsAnalyzed;
            int leafLeafAdmissionCacheHits = emitter.LeafAdmissionCacheHits;
            int leafLeafInstructionsExamined = emitter.LeafInstructionsExamined;
            int leafLeafSizeRejections = emitter.LeafSizeRejections;
            int leafLeafEffectRejections = emitter.LeafEffectRejections;
            int leafLeafFrameRejections = emitter.LeafFrameRejections;
            int leafLeafHelperRejections = emitter.LeafHelperRejections;
            int calls = emitter.DirectCallSites;
            int cached = emitter.CachedCallSites;
            int late = emitter.LateCallSites;
            int inline = emitter.InlineServiceSites;
            int allocationSites = emitter.InlineAllocationSites;
            int forwarding = emitter.ForwardedOperands;
            int stores = emitter.ElidedStores;
            int constants = emitter.NumericConstantsScanned;
            int integerRemainders = emitter.RemainderIntegerSites;
            int signSplitRemainders = emitter.RemainderSignSplitSites;
            int powerRemainders = emitter.RemainderPowerOfTwoSites;
            int systemRemainders = emitter.RemainderSystemSites;
            int typeSites = emitter.TypeSelectionSites;
            int typeDescriptors = emitter.TypeDescriptorsEmbedded;
            int remoteQualifications = emitter.RemoteQualificationSites;
            int processProjections = emitter.ProcessProjectionSites;
            int liftGraphs = emitter.FutureLiftSites;
            int liftRawBailouts = emitter.FutureLiftRawBailoutSites;
            int pathCaptures = emitter.PathCaptureSites;
            int pathAuthorities = emitter.PathAuthoritySites;
            emitter.Function(id, function, counterStarts?[id] ?? 0);
            body.SetMetric("instructions", function.Instructions.Length);
            body.SetMetric("code.bytes", emitter.Length - start);
            body.SetMetric("guest.inline_leaf_sites", emitter.InlineLeafSites - leaves);
            body.SetMetric("guest.numeric_leaf_sites", emitter.NumericInlineLeafSites - numericLeaves);
            body.SetMetric("guest.leaf_targets_analyzed", emitter.LeafTargetsAnalyzed - leafLeafTargetsAnalyzed);
            body.SetMetric("guest.leaf_admission_cache_hits", emitter.LeafAdmissionCacheHits - leafLeafAdmissionCacheHits);
            body.SetMetric("guest.leaf_instructions_examined", emitter.LeafInstructionsExamined - leafLeafInstructionsExamined);
            body.SetMetric("guest.leaf_rejected_size", emitter.LeafSizeRejections - leafLeafSizeRejections);
            body.SetMetric("guest.leaf_rejected_effect", emitter.LeafEffectRejections - leafLeafEffectRejections);
            body.SetMetric("guest.leaf_rejected_frame_address", emitter.LeafFrameRejections - leafLeafFrameRejections);
            body.SetMetric("guest.leaf_rejected_native_helper", emitter.LeafHelperRejections - leafLeafHelperRejections);
            body.SetMetric("guest.direct_call_sites", emitter.DirectCallSites - calls);
            body.SetMetric("guest.direct_cached_sites", emitter.CachedCallSites - cached);
            body.SetMetric("guest.direct_late_sites", emitter.LateCallSites - late);
            body.SetMetric("guest.inline_service_sites", emitter.InlineServiceSites - inline);
            body.SetMetric("allocation.inline_bump_sites", emitter.InlineAllocationSites - allocationSites);
            body.SetMetric("scalar.forwarded_operands", emitter.ForwardedOperands - forwarding);
            body.SetMetric("scalar.elided_stores", emitter.ElidedStores - stores);
            body.SetMetric("number.constants_scanned", emitter.NumericConstantsScanned - constants);
            body.SetMetric("number.remainder_integer_sites", emitter.RemainderIntegerSites - integerRemainders);
            body.SetMetric("number.remainder_sign_split_sites", emitter.RemainderSignSplitSites - signSplitRemainders);
            body.SetMetric("number.remainder_power_of_two_sites", emitter.RemainderPowerOfTwoSites - powerRemainders);
            body.SetMetric("number.remainder_system_sites", emitter.RemainderSystemSites - systemRemainders);
            body.SetMetric("type.selection_sites", emitter.TypeSelectionSites - typeSites);
            body.SetMetric("type.descriptors_embedded", emitter.TypeDescriptorsEmbedded - typeDescriptors);
            body.SetMetric("connection.remote_qualification_sites", emitter.RemoteQualificationSites - remoteQualifications);
            body.SetMetric("future.process_projection_sites", emitter.ProcessProjectionSites - processProjections);
            body.SetMetric("future.lift_graph_sites", emitter.FutureLiftSites - liftGraphs);
            body.SetMetric("future.lift_raw_bailout_sites", emitter.FutureLiftRawBailoutSites - liftRawBailouts);
            body.SetMetric("path.capture_sites", emitter.PathCaptureSites - pathCaptures);
            body.SetMetric("path.authority_fallback_sites", emitter.PathAuthoritySites - pathAuthorities);
        }
        catch (Exception failure)
        {
            body.Fail(failure);
            throw;
        }
    }

    private void PublishPage(X64 emitter, byte[] bytes, int first, int count, RuntimeTimeline? timeline)
    {
        using RuntimeTimelineScope? seal = timeline?.Begin("hpir.machine.publish");
        seal?.SetMetric("code.bytes", bytes.Length);
        pages.EnsureCapacity(pages.Count + 1);
        NativeCodePage? page = NativeCodePage.Create(bytes);
        if (page is null)
        {
            var failure = new PlatformNotSupportedException("Could not publish executable HPIR code pages");
            seal?.Fail(failure);
            throw failure;
        }
        pages.Add(page);
        nint address = page.DangerousGetHandle();
        for (int id = first; id < first + count; id++)
        {
            stubs[id] = address;
            int* row = (int*)(address + emitter.TableOffset(id));
            entries[stubs.Length + id] = (nint)row;
            entries[id] = (nint)row + row[0];
        }
        CompiledCount += count;
        CodeBytes += bytes.Length;
    }

    internal const int CountersPerInstruction = 3;

    [StructLayout(LayoutKind.Explicit, Size = AllocationWindowOffset + 24)]
    internal struct State
    {
        internal const int CancelOffset = 0, CounterOffset = 8, LiteralOffset = 16, GlobalOffset = 24, EntryTableOffset = 32, StackOffset = 40;
        internal const int HelpersOffset = StackOffset + HpirStack.MachineCursor.Bytes;
        internal const int AllocationOwnerOffset = HelpersOffset + sizeof(long);
        internal const int AllocationCallbackOffset = AllocationOwnerOffset + sizeof(long);
        internal const int AllocationWindowOffset = AllocationCallbackOffset + sizeof(long);
        [FieldOffset(CancelOffset)] internal int Canceled;
        [FieldOffset(CounterOffset)] internal ulong* Counters;
        [FieldOffset(LiteralOffset)] internal nint* Literals;
        [FieldOffset(GlobalOffset)] internal nint* Globals;
        [FieldOffset(EntryTableOffset)] internal nint* Entries;
        [FieldOffset(StackOffset)] internal HpirStack.MachineCursor Stack;
        [FieldOffset(HelpersOffset)] internal nint* Helpers;
        [FieldOffset(AllocationOwnerOffset)] internal nint AllocationOwner;
        [FieldOffset(AllocationCallbackOffset)] internal nint AllocationCallback;
        [FieldOffset(AllocationWindowOffset)] internal HpirHeap.AllocationWindow AllocationWindow;
    }

    internal Cursor Open(State* state)
    {
        state->Entries = entries;
        state->Helpers = helpers;
        return new(this, state);
    }

    // A cursor borrows its image for the entire execution. In particular, a
    // guest jump may leave the page containing the entry trampoline.
    internal readonly ref struct Cursor(HpirMachineImage image, State* state)
    {
        internal bool Active => state != null;
        internal bool Contains(int id) => state->Entries[id] != 0;

        internal void LinkBanks(nint* literals, nint* globals)
        {
            if (state == null) return;
            state->Literals = literals;
            state->Globals = globals;
        }

        internal int Enter(ref HpirStack stack, int pc, byte* frame, nint innermostWorkFrame)
        {
            int function = stack.Current->Function;
            state->Stack = stack.ExportCursor(innermostWorkFrame);
            int boundary;
            if (image.UsesLlvm)
                boundary = ((delegate* unmanaged<byte*, State*, int, int>)state->Entries[function])(frame, state, pc);
            else
            {
                int* row = (int*)state->Entries[image.stubs.Length + function];
                nint start = (nint)row + row[pc];
                boundary = ((delegate* unmanaged<byte*, State*, nint, int>)image.stubs[function])(frame, state, start);
            }
            GC.KeepAlive(image);
            stack.AdoptCursor(in state->Stack);
            return boundary;
        }

        internal void Publish(RuntimeProfile.HpirCensus census)
        {
            if (state == null || state->Counters == null) return;
            for (int function = 0; function < image.stubs.Length; function++)
            {
                if (state->Entries[function] == 0 && image.inlineCounterFunctions?[function] != true) continue;
                HpirFunction body = image.Program.Functions[function];
                HpirInstruction[] instructions = body.Instructions;
                ulong* current = state->Counters + image.counterStarts![function];
                for (int pc = 0; pc < instructions.Length; pc++, current += CountersPerInstruction)
                {
                    ulong hits = current[0];
                    if (hits == 0) continue;
                    HpirInstruction instruction = instructions[pc];
                    var counts = census.For(function);
                    counts.MachineStep(instruction.Op, pc, hits);
                    if (instruction.Op == HpirOp.Jump) counts.Edge(pc, instruction.A, current[1]);
                    else if (instruction.Op == HpirOp.Branch)
                    {
                        counts.Edge(pc, instruction.B, current[1]);
                        counts.Edge(pc, instruction.D, current[2]);
                    }
                    else if (instruction.Op == HpirOp.Call)
                    {
                        int target = body.Calls[instruction.A].Target;
                        if (target < 0)
                        {
                            HpirImport import = image.Program.Imports[~target];
                            counts.Import(pc, import, hits, inline: true);
                            if (import.Service is HpirService.AllocateObject or HpirService.ProcessExit
                                or HpirService.ProcessSuccess or HpirService.FutureLift)
                            {
                                int layout = import.Service == HpirService.FutureLift
                                    ? HpirFutureImports.DecodeLift(import.Binding).Layout : import.Binding;
                                counts.MachineBumpAllocation(pc, import, image.Program.Layouts[layout].Size, hits);
                            }
                            if (import.Service == HpirService.ParseF64) counts.NumberTextParse(NumberTextPath.ShortInteger, hits);

                            else if (import.Service == HpirService.FutureDemand) counts.FutureDemand(true, hits);
                            else if (import.Service == HpirService.FutureLift) counts.FutureLiftPublished(hits, current[1] + current[2]);
                        }
                        else
                        {
                            counts.MachineCall(pc, target, hits, current[1]);
                            census.For(target).EnterFrame(hits);
                        }
                    }
                    else if (instruction.Op == HpirOp.Return)
                        counts.MachineReturn(hits);
                    else if (instruction.Op == HpirOp.RemF64)
                        counts.MachineRemainder(pc, current[1], current[2]);
                }
            }
        }

    }

    public void Dispose()
    {
        if (entries == null) return;
        foreach (NativeCodePage page in pages) page.Dispose();
        try { llvm?.Dispose(); }
        finally
        {
            NativeMemory.Free(helpers);
            helpers = null;
            NativeMemory.Free(entries);
            entries = null;
        }
    }
}
