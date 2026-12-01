using System.IO.Pipes;
using System.Text;
using System.Threading.Tasks.Sources;
using Msync.Runtime;
using Msync.Runtime.Native;

internal static class Utf8TextInputChecks
{
    private static readonly UTF8Encoding encoding = new(true, true);

    internal static void Run()
    {
        string[] texts = ["", "\n", "\r", "\r\n", "a\rb\nc\r\nd", "\n\n\r\r\n", "α😀\u0301\n世界\r\nlast",
            new string('x', 8191) + "\r\n😀\n", new string('λ', 8200) + "\n" + new string('x', 17000)];
        foreach (string text in texts)
            foreach (bool bom in new[] { false, true })
                foreach (int chunk in new[] { 1, 2, 3, 7, 8191, 8192 })
                    Compare(Bytes(text, bom), chunk);
        foreach (byte[] bytes in new byte[][] { [0xff], [0xef], [0xef, 0xbb], [0xef, 0xbb, 0x00], [0xc0, 0xaf],
            [0xed, 0xa0, 0x80], [0xf4, 0x90, 0x80, 0x80], [0xff, 0xfe, 0x61, 0], [0x61, 10, 0xff] })
            foreach (int chunk in new[] { 1, 2, 3, 8192 }) Compare(bytes, chunk);
        SharedReads();
        TurnCompletion();
        Pipe().GetAwaiter().GetResult();
        Console.WriteLine("Owned UTF8 input: exact BOM/line/decoder boundaries, shared reads, pipe readiness and cancellation passed.");
    }

    private static byte[] Bytes(string text, bool bom) =>
        bom ? [.. encoding.Preamble, .. encoding.GetBytes(text)] : encoding.GetBytes(text);

    private static void Compare(byte[] bytes, int chunk)
    {
        using var source = new FragmentStream(bytes, chunk);
        using var referenceSource = new FragmentStream(bytes, chunk);
        using var actual = new Utf8TextInput(source);
        using var expected = new StreamReader(referenceSource, encoding, false, 8192);
        while (true)
        {
            (string? Value, Type? Error) left = Line(actual);
            (string? Value, Type? Error) right = Line(expected);
            if (left != right) throw new Exception($"UTF8 line mismatch, chunk {chunk}: {left} vs {right}.");
            if (left.Error is not null || left.Value is null) return;
        }
    }

    private static (string?, Type?) Line(TextReader reader)
    {
        try { return (reader.ReadLineAsync(CancellationToken.None).GetAwaiter().GetResult(), null); }
        catch (DecoderFallbackException error) { return (null, error.GetType()); }
    }

    private static void SharedReads()
    {
        using var actual = new Utf8TextInput(new FragmentStream(Bytes("command\r\nfirst\nsecond\r\ntail", true), 7));
        if (actual.ReadLineAsync(CancellationToken.None).Result != "command") throw new Exception("Command line mismatch.");
        if (StandardTextInput.ReadLine(actual, null, default).Result != "first") throw new Exception("Runtime line mismatch.");
        if (StandardTextInput.ReadToEnd(actual, default).Result != "second\r\ntail") throw new Exception("Shared input lost buffered text.");
        if (actual.ReadLineAsync(CancellationToken.None).Result is not null) throw new Exception("Input did not reach EOF.");
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        try { _ = actual.ReadLineAsync(canceled.Token).GetAwaiter().GetResult(); throw new Exception("Canceled input completed."); }
        catch (OperationCanceledException) { }
        var records = new List<RuntimeTimelineRecord>();
        using var observed = new Utf8TextInput(new FragmentStream(Bytes("a\nb\n", false), 8192));
        var timeline = new RuntimeTimeline(records.Add, "test");
        _ = StandardTextInput.ReadLine(observed, timeline, default).Result;
        _ = StandardTextInput.ReadLine(observed, timeline, default).Result;
        if (!records.Any(record => record.Attributes.GetValueOrDefault("input.reader_path") == "buffered") ||
            !records.Any(record => record.Metrics.GetValueOrDefault("input.bytes_decoded") == 4))
            throw new Exception("Owned UTF8 read attribution was not exported.");
    }

    private static async Task Pipe()
    {
        string name = $"msync-utf8-input-{Guid.NewGuid():N}";
        await using var producer = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        await using var consumer = new NamedPipeClientStream(".", name, PipeDirection.In, PipeOptions.Asynchronous);
        Task connected = producer.WaitForConnectionAsync();
        await consumer.ConnectAsync();
        await connected;
        using var reader = new Utf8TextInput(consumer);
        ValueTask<string?> first = StandardTextInput.ReadLine(reader, null, default);
        await producer.WriteAsync(Bytes("ready\n", false));
        if (await first.AsTask().WaitAsync(TimeSpan.FromSeconds(5)) != "ready") throw new Exception("Buffered pipe line waited for EOF.");
        ValueTask<string?> cr = StandardTextInput.ReadLine(reader, null, default);
        await producer.WriteAsync(Bytes("cr\r", false));
        await Task.Delay(20);
        if (cr.IsCompleted) throw new Exception("CR boundary did not preserve canonical LF lookahead.");
        await producer.WriteAsync(Bytes("\nnext\n", false));
        if (await cr.AsTask().WaitAsync(TimeSpan.FromSeconds(5)) != "cr" ||
            await StandardTextInput.ReadLine(reader, null, default) != "next") throw new Exception("CRLF pipe boundary mismatch.");
        byte[] scalar = Bytes("😀\n", false);
        ValueTask<string?> unicode = StandardTextInput.ReadLine(reader, null, default);
        await producer.WriteAsync(scalar.AsMemory(0, 2));
        await Task.Delay(20);
        if (unicode.IsCompleted) throw new Exception("Partial UTF8 scalar completed a line.");
        await producer.WriteAsync(scalar.AsMemory(2));
        if (await unicode.AsTask().WaitAsync(TimeSpan.FromSeconds(5)) != "😀") throw new Exception("Split scalar mismatch.");
        using var canceled = new CancellationTokenSource();
        ValueTask<string?> pending = StandardTextInput.ReadLine(reader, null, canceled.Token);
        canceled.Cancel();
        try { _ = await pending.AsTask().WaitAsync(TimeSpan.FromSeconds(5)); throw new Exception("Pending read ignored cancellation."); }
        catch (OperationCanceledException) { }
        await producer.WriteAsync(Bytes("after\n", false));
        if (await StandardTextInput.ReadLine(reader, null, default).AsTask().WaitAsync(TimeSpan.FromSeconds(5)) != "after")
            throw new Exception("Canceled read retained the input turn or lost subsequent input.");
    }

    private static void TurnCompletion()
    {
        using var source = new CompletedSourceReader();
        if (StandardTextInput.ReadLine(source, null, default).Result != "owned" || !source.Consumed ||
            StandardTextInput.Turn(source).CurrentCount != 1)
            throw new Exception("A source-backed result was not consumed before its reader turn was released.");
        foreach (bool synchronous in new[] { false, true })
        {
            using var failed = new FailedReader(synchronous);
            try { _ = StandardTextInput.ReadLine(failed, null, default).GetAwaiter().GetResult(); throw new Exception("Read failure disappeared."); }
            catch (IOException) { }
            if (StandardTextInput.ReadLine(failed, null, default).Result != "recovered" ||
                StandardTextInput.Turn(failed).CurrentCount != 1)
                throw new Exception("Read failure retained or duplicated the reader turn.");
        }
    }

    private sealed class CompletedSourceReader : TextReader, IAsyncLineInput, IValueTaskSource<string?>
    {
        internal bool Consumed;
        public override ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken) => new(this, 0);
        public ValueTaskSourceStatus GetStatus(short token) => ValueTaskSourceStatus.Succeeded;
        public string? GetResult(short token)
        {
            if (StandardTextInput.Turn(this).CurrentCount != 0) throw new Exception("Reader source consumed after releasing its turn.");
            Consumed = true;
            return "owned";
        }
        public void OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags) =>
            throw new Exception("A completed reader source was unnecessarily suspended.");
    }

    private sealed class FailedReader(bool synchronous) : TextReader, IAsyncLineInput
    {
        private bool failed;
        public override ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            if (failed) return new("recovered");
            failed = true;
            var error = new IOException("reader failure");
            if (synchronous) throw error;
            return ValueTask.FromException<string?>(error);
        }
    }

    private sealed class FragmentStream(byte[] bytes, int chunk) : MemoryStream(bytes, false)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new(Read(buffer.Span[..Math.Min(chunk, buffer.Length)]));
        }
    }
}
