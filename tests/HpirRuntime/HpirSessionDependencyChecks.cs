using Msync.Core;
using Msync.Core.Hpir;
using Msync.Runtime;
using Msync.Runtime.Hpir;
using static Msync.Core.Hpir.HpirOp;
using static Msync.Core.Hpir.HpirWidth;

internal static unsafe class HpirSessionDependencyChecks
{
    private static readonly SourceSpan origin = new("<repl:derived-input>", 33, 12);

    internal static void Run()
    {
        RetainDerivedInput();
        TraverseTypedDependencies();
        Console.WriteLine("Session scalar dependencies: pending Input after text shadow/GC, shared graph, concat masks, Bool/FileRead, math third and process boundaries passed.");
    }

    private static void RetainDerivedInput()
    {
        HpirLayout[] layouts = [new(2, 2, []), HpirTextInputImports.Completion(), HpirTextInputImports.NumberProjection(),
            HpirFutureImports.Lifted(HpirFutureOperation.Add), new(8, 8, [0])];
        var entry = new HpirFunction("derived-input", 0, HpirWidth.Void, [], [new(Return)], [], [new(0, origin)]);
        var program = new HpirProgram([entry], 0) { Layouts = layouts, TextLayout = 0 };
        using var heap = new HpirHeap(layouts);
        var diagnostics = new HpirDiagnostics(program, null, null);
        var frame = new HpirStack.Frame { Function = 0 };
        var text = new HpirTextDemandContext(program, heap, &frame, 0, diagnostics, null);
        using var entered = new ManualResetEventSlim();
        var timeline = new RuntimeTimeline(record => { if (record.Name == "runtime.dependency") entered.Set(); }, "test");
        var site = new HpirWorkSite(timeline, origin, 0, 0);
        var work = new HpirWork(default, sessionWork: true);
        work.BeginSubmission(default);
        var gate = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var host = work.Submit(HpirWorkKind.Input, token => new ValueTask<string?>(gate.Task.WaitAsync(token)), site);
        nint input = heap.Allocate(1).Address;
        *(HpirTextCompletion*)input = new(0, Job: host.JobId, Kind: HpirTextCompletionKind.Input);
        work.TrackInputCell(input, site, heap);
        nint original = heap.Allocate(4).Address;
        *(nint*)original = input;
        nint parsed = heap.Allocate(2).Address;
        HpirFuture.PublishTextNumber(parsed, input, 0, 0);
        nint derived = heap.Allocate(3).Address;
        HpirFuture.LiftNumber(derived, HpirFutureOperation.Add, HpirScalarInput<double>.Deferred(parsed), HpirScalarInput<double>.Ready(1), site);
        *(nint*)original = 0;
        var retained = new HpirFuture.SessionRetention(work);
        retained.Retain(derived);
        retained.Retain(derived);
        Require(retained.Roots == 2 && retained.Inputs == 1 && retained.FileReads == 0 && retained.ScalarNodes == 2
            && retained.TextNodes == 1 && retained.SharedNodes == 1 && !gate.Task.IsCompleted,
            "A shared derived scalar retains the original Input without waiting or parsing.");
        Require(!HpirFuture.TryReady<double>(parsed, out _) && !HpirFuture.TryReady<double>(derived, out _),
            "Retention must leave both scalar completion identities pending.");
        heap.Mark(derived);
        HpirHeap.Sweep live = heap.Collect();
        Require(live.LiveObjects == 3 && work.Outstanding == 1 && work.TryInputCell(input, out _),
            "The scalar dependency keeps Input reachable after its original Text slot is shadowed and collected.");
        Task<Exception?> handoff = Task.Run(() => work.Settle(abort: false, site, keepSessionWork: true));
        Require(entered.Wait(TimeSpan.FromSeconds(5)) && !handoff.IsCompleted,
            "The derived scalar's retained Input participates in foreground handoff.");
        gate.SetResult("41");
        Require(handoff.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult() is null && work.Outstanding == 1,
            "Host completion retains the result until the later scalar observer.");
        Require(HpirFuture.Demand<double>(derived, work, site, default, text) == 42 && work.Outstanding == 0,
            "A later scalar demand still sees the exact original input result.");
        heap.Mark(derived);
        Require(heap.Collect().LiveObjects == 1, "Completed scalar demand clears all now-unneeded text/dependency edges.");
    }

    private static void TraverseTypedDependencies()
    {
        HpirLayout[] layouts = [HpirTextInputImports.Completion(), HpirTextInputImports.NumberProjection(),
            HpirTextInputImports.BoolProjection(), HpirTextInputImports.ConcatLayout(), HpirFutureMathImports.Layout(3),
            HpirFutureImports.ProcessHandle(), HpirFutureImports.ProcessScalarProjection(), HpirFuture.CompletionLayout<byte>()];
        using var heap = new HpirHeap(layouts);
        var site = new HpirWorkSite(null, origin, 0, 0);
        var work = new HpirWork(default, sessionWork: true);
        work.BeginSubmission(default);
        var inputGate = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fileGate = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var input = work.Submit(HpirWorkKind.Input, token => new ValueTask<string?>(inputGate.Task.WaitAsync(token)), site);
        var file = work.Submit(HpirWorkKind.FileRead, token => new ValueTask<string?>(fileGate.Task.WaitAsync(token)), site);
        nint inputCell = heap.Allocate(0).Address, fileCell = heap.Allocate(0).Address;
        *(HpirTextCompletion*)inputCell = new(0, Job: input.JobId, Kind: HpirTextCompletionKind.Input);
        *(HpirTextCompletion*)fileCell = new(0, Job: file.JobId, Kind: HpirTextCompletionKind.FileRead);
        nint ready = heap.Allocate(0).Address;
        *(HpirTextCompletion*)ready = new(0);
        nint concat = heap.Allocate(3).Address;
        *(HpirTextConcat*)concat = new(new(0, inputCell, 1, HpirTextCompletionKind.Concat), ready);
        nint number = heap.Allocate(1).Address;
        HpirFuture.PublishTextNumber(number, concat, 0, 0);
        nint boolean = heap.Allocate(2).Address;
        HpirFuture.PublishTextBool(boolean, fileCell, 0, 0);
        nint triple = heap.Allocate(4).Address;
        HpirFuture.LiftMath(triple, HpirMathOp.Clamp, 3, U64, HpirScalarInput<double>.Ready(0),
            HpirScalarInput<double>.Ready(100), HpirScalarInput<double>.Deferred(number), site);
        nint handle = heap.Allocate(5).Address;
        *(HpirProcessHandle*)handle = new(173);
        nint process = heap.Allocate(6).Address;
        HpirFuture.PublishProcessExit(process, handle);
        nint host = heap.Allocate(7).Address;
        HpirFuture.PublishBool(host, HpirHostResult<byte>.Pending(991));
        Require(!HpirFuture.HasPendingSessionDependency(process) && !HpirFuture.HasPendingSessionDependency(host),
            "Host/process-only roots do not allocate a text dependency traversal.");
        var retained = new HpirFuture.SessionRetention(work);
        retained.Retain(triple);
        retained.Retain(boolean);
        retained.Retain(process);
        retained.Retain(host);
        Require(retained.Inputs == 1 && retained.FileReads == 1 && retained.TextNodes == 3 && retained.ReadyNodes == 0
            && retained.OpaqueNodes == 0 && !inputGate.Task.IsCompleted && !fileGate.Task.IsCompleted,
            "Typed traversal follows only pending concat/math/text edges and does not reinterpret ready text or process/host handles.");
        Require(work.Settle(abort: true, site) is null && work.Outstanding == 0,
            "Reset still cancels and joins the retained source admissions.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
