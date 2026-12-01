namespace Msync.Runtime.Native;

// ReadLineAsync may finish inline but must not block the caller for input.
internal interface IAsyncLineInput { }

internal static class StandardTextInput
{
    // A deferred range and another submission can share the same reader.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TextReader, SemaphoreSlim> turns = new();

    internal static SemaphoreSlim Turn(TextReader reader) => turns.GetValue(reader, static _ => new(1));

    internal static ValueTask<string?> ReadLine(TextReader reader, RuntimeTimeline? timeline, CancellationToken token) =>
        ReadLine(reader, Turn(reader), timeline, token);

    internal static async ValueTask<string> ReadToEnd(TextReader reader, CancellationToken token)
    {
        SemaphoreSlim turn = Turn(reader);
        await turn.WaitAsync(token).ConfigureAwait(false);
        Task<string> read = StartRead(async () =>
        {
            try { token.ThrowIfCancellationRequested(); return await reader.ReadToEndAsync(token).ConfigureAwait(false); }
            finally { turn.Release(); }
        });
        return await read.WaitAsync(token).ConfigureAwait(false);
    }

    internal static ValueTask<string?> ReadLine(TextReader reader, SemaphoreSlim turn, RuntimeTimeline? timeline,
        CancellationToken token)
    {
        // A pending helper captures the read scope; the caller retains its own parent.
        using IDisposable? parent = timeline is null ? null : timeline.Attach(timeline.CurrentSpanId);
        RuntimeTimelineScope? span = null;
        try
        {
            span = timeline?.Begin("input.read_line");
            bool inline = reader is IAsyncLineInput;
            span?.SetAttribute("input.dispatch", inline ? "direct" : "thread_pool");
            Task admission = turn.WaitAsync(token);
            span?.SetMetric("input.turn_pending", admission.IsCompleted ? 0 : 1);
            if (!admission.IsCompletedSuccessfully)
                return AwaitAdmission(admission, reader, turn, inline, token, span);
            ValueTask<string?> read = ReadStarted(reader, turn, inline, token, span);
            if (!read.IsCompletedSuccessfully) return AwaitResult(read, token, span);
            string? line = read.Result;
            span?.Dispose();
            return new(line);
        }
        catch (Exception error)
        {
            span?.Fail(error);
            span?.Dispose();
            return ValueTask.FromException<string?>(error);
        }
    }

    private static ValueTask<string?> ReadStarted(TextReader reader, SemaphoreSlim turn, bool inline,
        CancellationToken token, RuntimeTimelineScope? span) => inline
        ? ReadOwned(reader, turn, token, span) : ReadPooled(reader, turn, token);

    private static ValueTask<string?> ReadPooled(TextReader reader, SemaphoreSlim turn, CancellationToken token) =>
        new(StartRead(() => ReadOwned(reader, turn, token, null).AsTask()));

    private static async ValueTask<string?> AwaitAdmission(Task admission, TextReader reader, SemaphoreSlim turn,
        bool inline, CancellationToken token, RuntimeTimelineScope? span)
    {
        using (span)
        {
            try
            {
                await admission.ConfigureAwait(false);
                ValueTask<string?> read = ReadStarted(reader, turn, inline, token, span);
                return read.IsCompletedSuccessfully ? read.Result
                    : await read.AsTask().WaitAsync(token).ConfigureAwait(false);
            }
            catch (Exception error) { span?.Fail(error); throw; }
        }
    }

    private static async ValueTask<string?> AwaitResult(ValueTask<string?> read, CancellationToken token,
        RuntimeTimelineScope? span)
    {
        using (span)
        {
            try { return await read.AsTask().WaitAsync(token).ConfigureAwait(false); }
            catch (Exception error) { span?.Fail(error); throw; }
        }
    }

    // Consume a completed source before releasing its reader turn.
    private static ValueTask<string?> ReadOwned(TextReader reader, SemaphoreSlim turn, CancellationToken token,
        RuntimeTimelineScope? span)
    {
        string? line;
        try
        {
            token.ThrowIfCancellationRequested();
            ValueTask<string?> read = reader is IObservedLineInput observed
                ? observed.ReadLineAsync(token, span) : reader.ReadLineAsync(token);
            span?.SetMetric("input.reader_pending", read.IsCompleted ? 0 : 1);
            if (!read.IsCompletedSuccessfully) return AwaitOwned(read, turn);
            line = read.Result;
        }
        catch { turn.Release(); throw; }
        turn.Release();
        return new(line);
    }

    private static async ValueTask<string?> AwaitOwned(ValueTask<string?> read, SemaphoreSlim turn)
    {
        try { return await read.ConfigureAwait(false); }
        finally { turn.Release(); }
    }

    private static Task<T> StartRead<T>(Func<Task<T>> read)
    {
        if (ExecutionContext.IsFlowSuppressed()) return Task.Run(read);
        using AsyncFlowControl flow = ExecutionContext.SuppressFlow();
        return Task.Run(read);
    }
}
