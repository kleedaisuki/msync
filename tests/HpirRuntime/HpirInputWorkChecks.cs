using System.Text;
using Msync.Core;
using Msync.Core.Hpir;
using Msync.Runtime;
using Msync.Runtime.Hpir;

internal static unsafe class HpirInputWorkChecks
{
    private static readonly SourceSpan origin = new("<repl:retained-input>", 17, 8);

    internal static void Run()
    {
        HandoffWithoutDemand();
        FailedReceipt();
        CancelledReceipt(abort: false);
        CancelledReceipt(abort: true);
        OtherWorkPolicies();
        InputRegistryEpoch();
        Console.WriteLine("Session input work: terminal handoff, undemanded receipt, source failures, cancellation and dead-cell release passed.");
    }

    private static void HandoffWithoutDemand()
    {
        using var heap = new HpirHeap([HpirTextInputImports.Completion()]);
        var records = new List<RuntimeTimelineRecord>();
        using var entered = new ManualResetEventSlim();
        var timeline = new RuntimeTimeline(record =>
        {
            records.Add(record);
            if (record.Name == "runtime.dependency") entered.Set();
        }, "test");
        var site = new HpirWorkSite(timeline, origin, 2, 4);
        var work = new HpirWork(default, sessionWork: true);
        work.BeginSubmission(default);
        var gate = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        HpirHostResult<string?> source = work.Submit(HpirWorkKind.Input, _ => new ValueTask<string?>(gate.Task), site);
        nint cell = Completion(heap, source);
        Require(work.RetainTextRead(source.JobId, cell), "The selected input cell retains its admission.");
        Task<Exception?> handoff = Task.Run(() => work.Settle(abort: false, site, keepSessionWork: true));
        Require(entered.Wait(TimeSpan.FromSeconds(5)) && !handoff.IsCompleted && !gate.Task.IsCompleted,
            "Terminal handoff waits for the admitted host read, not the next REPL command.");
        gate.SetResult("line");
        Require(handoff.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult() is null && work.Outstanding == 1,
            "The completed host result remains owned for a later typed demand.");
        Require(((HpirTextCompletion*)cell)->Kind == HpirTextCompletionKind.Input && ((HpirTextCompletion*)cell)->Text == 0,
            "Host-read settlement does not materialize or mutate the guest completion.");
        Require(work.Demand<string?>(source.JobId, default, null) == "line" && work.Outstanding == 0,
            "A later demand observes exactly the retained result.");
        RuntimeTimelineRecord record = records.Single(record => record.Name == "hpir.session.input_handoff");
        Require(record.Outcome == "ok" && record.Metrics["input.waited"] == 1 &&
            record.Attributes["source.file"] == origin.Source && record.Metrics["source.offset"] == (ulong)origin.Start,
            "Handoff telemetry retains the producer source and actual wait decision.");
    }

    private static void FailedReceipt()
    {
        using var heap = new HpirHeap([HpirTextInputImports.Completion()]);
        var records = new List<RuntimeTimelineRecord>();
        var site = Site(records);
        var work = new HpirWork(default, sessionWork: true);
        work.BeginSubmission(default);
        var cause = new DecoderFallbackException("strict UTF8 failure");
        HpirHostResult<string?> source = work.Submit(HpirWorkKind.Input, _ => ValueTask.FromException<string?>(cause), site);
        nint cell = Completion(heap, source);
        work.RetainTextRead(source.JobId, cell);
        Exception? failure = work.Settle(abort: false, site, keepSessionWork: true);
        Require(failure is MsyncException error && error.Span == origin && ReferenceEquals(error.InnerException, cause),
            "Undemanded input failure is reported at its originating source with its concrete cause.");
        try { _ = work.Demand<string?>(source.JobId, default, null); throw new Exception("A failed input became ready text."); }
        catch (MsyncException observed) when (observed.Span == origin && ReferenceEquals(observed.InnerException, cause)) { }
        work.RetainTextRead(source.JobId, cell);
        Require(work.Settle(abort: false, site, keepSessionWork: true) is null && work.Outstanding == 1,
            "An already-reported retained failure is not duplicated by subsequent cleanup.");
        RuntimeTimelineRecord revisit = records.Last(record => record.Name == "hpir.session.input_handoff");
        Require(revisit.Outcome == "ok" && revisit.Attributes["input.outcome"] == "retained-failure",
            "A known failed receipt does not mark a later unrelated handoff as newly failed.");
        heap.TrackWork(work);
        HpirHeap.Sweep released = heap.Collect();
        Require(released.InputResultsReleased == 1 && work.Outstanding == 0,
            "A dead completion releases its retained failed input result.");
    }

    private static void CancelledReceipt(bool abort)
    {
        using var heap = new HpirHeap([HpirTextInputImports.Completion()]);
        using var cancellation = new CancellationTokenSource();
        var site = Site([]);
        var work = new HpirWork(default, sessionWork: true);
        work.BeginSubmission(cancellation.Token);
        var gate = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        HpirHostResult<string?> source = work.Submit(HpirWorkKind.Input,
            token => new ValueTask<string?>(gate.Task.WaitAsync(token)), site);
        nint cell = Completion(heap, source);
        work.RetainTextRead(source.JobId, cell);
        if (!abort) cancellation.Cancel();
        Exception? failure = work.Settle(abort, site, keepSessionWork: true);
        Require(abort ? failure is null : failure is OperationCanceledException,
            "Cancellation is a primary handoff failure, or remains the existing abort cause.");
        Require(work.Outstanding == 1 && work.Waiting(source.JobId) is null,
            "Cancelled input joins host cleanup while keeping a completed cancellation receipt.");
        try { _ = work.Demand<string?>(source.JobId, default, null); throw new Exception("Cancelled input became ready text."); }
        catch (OperationCanceledException) { }
        heap.TrackWork(work);
        Require(heap.Collect().InputResultsReleased == 1 && work.Outstanding == 0,
            "An unreachable cancelled receipt releases its host admission.");
    }

    private static void OtherWorkPolicies()
    {
        var site = Site([]);
        var work = new HpirWork(default, sessionWork: true);
        work.BeginSubmission(default);
        var gate = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        HpirHostResult<string?> file = work.Submit(HpirWorkKind.FileRead, _ => new ValueTask<string?>(gate.Task), site);
        work.RetainTextRead(file.JobId, 0);
        Require(work.Settle(abort: false, site, keepSessionWork: true) is null && !gate.Task.IsCompleted,
            "A retained file read does not gain the foreground-input handoff wait.");
        gate.SetResult("file");
        Require(work.Demand<string?>(file.JobId, default, null) == "file", "The retained file result still demands normally.");
        work.BeginSubmission(default);
        var abandoned = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = work.Submit(HpirWorkKind.Input, token => new ValueTask<string?>(abandoned.Task.WaitAsync(token)), site);
        Require(work.Settle(abort: false, site, keepSessionWork: true) is null && work.Outstanding == 0,
            "Unpublished input remains discardable and is cancelled and joined.");
    }

    private static void InputRegistryEpoch()
    {
        using var heap = new HpirHeap([HpirTextInputImports.Completion()]);
        var site = Site([]);
        var work = new HpirWork(default, sessionWork: true);
        work.BeginSubmission(default);
        nint first = heap.Allocate(0).Address;
        work.TrackInputCell(first, site, heap);
        Require(work.TryInputCell(first, out var saved) && saved.Source == origin,
            "Current-epoch input registration keeps its actual producer source.");
        heap.Collect();
        nint reused = heap.Allocate(0).Address;
        Require(reused == first && !work.TryInputCell(reused, out _),
            "Collection removes dead input origins before the same address can be reused.");
        work.TrackInputCell(reused, site, heap);
        work.BeginSubmission(default);
        Require(!work.TryInputCell(reused, out _), "A later submission cannot normalize old-epoch input pointers.");
        var gate = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = work.Submit(HpirWorkKind.Input, _ => new ValueTask<string?>(gate.Task), site);
        Require(!work.TryCompletedInput(source.JobId, out _), "A pending input lookup never waits.");
        gate.SetResult("complete");
        Require(work.TryCompletedInput(source.JobId, out string? text) && text == "complete",
            "A successful completion lookup does not parse or change its result.");
        Require(work.ReleasePublishedInput(source.JobId) && work.Outstanding == 0,
            "The publisher can retire the host job after updating its stable guest completion.");
    }

    private static HpirWorkSite Site(List<RuntimeTimelineRecord> records) => new(new(records.Add, "test"), origin, 2, 4);

    private static nint Completion(HpirHeap heap, HpirHostResult<string?> source)
    {
        nint cell = heap.Allocate(0).Address;
        *(HpirTextCompletion*)cell = new(0, Job: source.JobId, Kind: HpirTextCompletionKind.Input);
        return cell;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
