using Msync.Core;
using static Msync.Core.Hpir.HpirOp;
using static Msync.Core.Hpir.HpirWidth;
using Msync.Core.Hpir;
using Msync.Runtime;
using Msync.Runtime.Hpir;

internal static unsafe class HpirMachineAllocationChecks
{
    internal static void Run()
    {
        HpirProgram program = new([
            new("allocate", 16, HpirWidth.Void, [], [new(Call, D: 0, A: 0), new(Return)], [new(~0, [])],
                [new(0, new SourceSpan("machine-allocation.msync", 7, 3))])
        ], 0) { Layouts = [new(17, 8, []), new(32 * 1024, 8, [])],
            Imports = [new(HpirService.AllocateObject, 0, U64, [])] };
        var profile = new RuntimeProfile(instructionSites: true);
        RuntimeProfile.HpirCensus census = profile.BeginHpir(program);
        var diagnostics = new HpirDiagnostics(program, census, null);
        using var owner = new HpirExecutor.MachineAllocationOwner(program, diagnostics, census);
        var allocate = (delegate* unmanaged[Cdecl]<nint, nint, int, int, nint>)HpirExecutor.MachineAllocationOwner.Entry;
        HpirStack.Frame frame = new() { Function = 0 };
        Require(allocate(owner.Handle, (nint)(&frame), 0, 0) == 0, "first allocation keeps the canonical owner path");
        owner.ThrowIfFailed();

        using var heap = new HpirHeap(program.Layouts);
        owner.Attach(heap);
        nint first = allocate(owner.Handle, (nint)(&frame), 0, 0);
        Require(first != 0 && *(long*)first == 0 && *(byte*)(first + 16) == 0, "ordinary ready allocation publishes cleared payload");
        *(long*)first = 73;
        while (!heap.WantsCollection) heap.Allocate(1);
        Require(allocate(owner.Handle, (nint)(&frame), 0, 0) == 0 && *(long*)first == 73,
            "collecting boundary publishes no result or mutation");
        owner.ThrowIfFailed();
        heap.Mark(first);
        Require(heap.Collect().LiveObjects == 1, "bridge never performs collection or drops its caller's live object");
        Require(allocate(owner.Handle, (nint)(&frame), 0, 0) != 0, "allocation resumes after canonical collection");

        Require(allocate(owner.Handle, (nint)(&frame), 0, int.MaxValue) == 0,
            "exception is captured before crossing the unmanaged boundary");
        bool failed = false;
        try { owner.ThrowIfFailed(); }
        catch (IndexOutOfRangeException) { failed = true; }
        Require(failed, "managed boundary receives the original specific cause");
        owner.ThrowIfFailed();
        Require(allocate(owner.Handle, (nint)(&frame), 0, 0) != 0, "failure handoff is one-shot and is not replayed");
        profile.PublishHpir(program, census);
        IReadOnlyList<RuntimeProfileSample> samples = profile.Drain();
        RuntimeProfileSample sample = samples.Single(row => row.Name == "vm.function");
        Require(sample.Metrics["machine_allocations_ready"] == 3 && sample.Metrics["machine_allocations_no_heap"] == 1
            && sample.Metrics["machine_allocations_collection"] == 1 && sample.Metrics["machine_allocations_failed"] == 1
            && sample.Metrics["native_heap_objects"] == 3, "outcomes partition callback work without double-counting allocation");
        Require(samples.Single(row => row.Name == "vm.native").Metrics["calls"] == 1,
            "captured failure retains its attempted import exactly once");
        HpirCollectionChecks.Run(useMachine: true);
        Cancellation();
        Console.WriteLine("HPIR machine allocation: owning callback, native collection, cleared payload, one-shot failure and cancellation handoff passed.");
    }

    private static void Cancellation()
    {
        SourceSpan source = new("machine-allocation-cancel.msync", 21, 8);
        HpirProgram program = new([
            new("cancel", 24, HpirWidth.Void, [], [new(Call, D: 0, A: 0), new(AddressOfStatic, D: 8),
                new(Call, A: 1), new(Call, D: 16, A: 0), new(Return)],
                [new(~0, []), new(~1, [8])], [new(3, source)])
            { Safepoints = [new(0, []), new(3, [])] }
        ], 0) { Layouts = [new(17, 8, []), new(2, 2, [])], TextLayout = 1, TextLiterals = ["ready"],
            Imports = [new(HpirService.AllocateObject, 0, U64, []), HpirScalarImports.OutputCall(HpirTextOutput.PrintLine)] };
        using var machine = HpirMachineImage.Compile(program, observe: true);
        using var stop = new CancellationTokenSource();
        using var output = new CancelWriter(stop);
        List<RuntimeTimelineRecord> records = [];
        var profile = new RuntimeProfile(instructionSites: true);
        bool cancelled = false;
        try
        {
            HpirExecutor.RunMachineCandidate(machine, new(Output: output)
                { Profile = profile, Timeline = new(records.Add, "machine-allocation-cancel") }, stop.Token);
        }
        catch (OperationCanceledException error) when (error.CancellationToken == stop.Token) { cancelled = true; }
        RuntimeTimelineRecord failure = records.Single(row => row.Name == "hpir.execute");
        Require(cancelled && output.ToString() == "ready\n" && failure.Outcome == "cancelled"
            && failure.Attributes["source.file"] == source.Source && failure.Metrics["failure.instruction"] == 3,
            "cancelled allocation preserves source and its completed preceding effect exactly once");
        RuntimeProfileSample function = profile.Drain().Single(row => row.Name == "vm.function");
        Require(function.Metrics["native_heap_objects"] == 1 && function.Metrics["machine_allocations_ready"] == 0,
            "cancellation precedes any ready callback allocation");
    }

    private sealed class CancelWriter(CancellationTokenSource stop) : StringWriter
    {
        public override Task WriteLineAsync(ReadOnlyMemory<char> value, CancellationToken cancellationToken = default)
        {
            Write(value.Span);
            Write('\n');
            stop.Cancel();
            return Task.CompletedTask;
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
