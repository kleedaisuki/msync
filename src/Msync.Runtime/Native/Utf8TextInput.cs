using System.Text;

namespace Msync.Runtime.Native;

internal interface IObservedLineInput : IAsyncLineInput
{
    ValueTask<string?> ReadLineAsync(CancellationToken token, RuntimeTimelineScope? trace);
}

// One decoder owns both command and program reads; a buffered line needs no Task.
internal sealed class Utf8TextInput(Stream stream) : TextReader, IObservedLineInput
{
    private const int BufferBytes = 8 * 1024;
    private static readonly UTF8Encoding encoding = new(true, true);
    private readonly byte[] bytes = new byte[BufferBytes];
    private readonly char[] chars = new char[encoding.GetMaxCharCount(BufferBytes)];
    private readonly Decoder decoder = encoding.GetDecoder();
    private int position;
    private int length;
    private int preambleBytes;
    private bool preamble = true;
    private bool ended;
    private bool reading;
    private bool disposed;

    public override ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken) =>
        ReadLineAsync(cancellationToken, null);

    public ValueTask<string?> ReadLineAsync(CancellationToken token, RuntimeTimelineScope? trace)
    {
        try { Enter(token); }
        catch (Exception error) { return ValueTask.FromException<string?>(error); }
        ReadObservation? observation = trace is null ? null : new(trace, position < length);
        try
        {
            if (ended && position == length)
            {
                reading = false;
                observation?.Complete();
                return new((string?)null);
            }
            int count = chars.AsSpan(position, length - position).IndexOfAny('\r', '\n');
            if (count < 0 || (chars[position + count] == '\r' && position + count + 1 == length))
                return ReadLineSlow(token, observation);
            int start = position;
            position += count + 1;
            if (chars[position - 1] == '\r' && chars[position] == '\n') ++position;
            string line = new(chars, start, count);
            reading = false;
            observation?.Complete();
            return new(line);
        }
        catch (Exception error)
        {
            reading = false;
            observation?.Complete();
            return ValueTask.FromException<string?>(error);
        }
    }

    private async ValueTask<string?> ReadLineSlow(CancellationToken token, ReadObservation? observation)
    {
        try
        {
            StringBuilder? builder = null;
            while (true)
            {
                if (position == length && !await Refill(token, observation).ConfigureAwait(false))
                    return builder?.ToString();
                int start = position;
                int count = chars.AsSpan(position, length - position).IndexOfAny('\r', '\n');
                if (count < 0)
                {
                    builder ??= new StringBuilder();
                    builder.Append(chars, start, length - start);
                    position = length;
                    observation?.Fragment();
                    continue;
                }
                position += count;
                char terminator = chars[position++];
                string result = Line(builder, start, count);
                if (terminator == '\r') await SkipLineFeed(token, observation).ConfigureAwait(false);
                return result;
            }
        }
        finally { reading = false; observation?.Complete(); }
    }

    public override async Task<string> ReadToEndAsync(CancellationToken cancellationToken)
    {
        Enter(cancellationToken);
        try
        {
            var builder = new StringBuilder();
            do
            {
                builder.Append(chars, position, length - position);
                position = length;
            }
            while (await Refill(cancellationToken, null).ConfigureAwait(false));
            return builder.ToString();
        }
        finally { reading = false; }
    }

    private void Enter(CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (reading) throw new InvalidOperationException("The stream is currently in use by a previous operation on the stream.");
        token.ThrowIfCancellationRequested();
        reading = true;
    }

    private string Line(StringBuilder? builder, int start, int count)
    {
        if (builder is null) return new(chars, start, count);
        builder.Append(chars, start, count);
        return builder.ToString();
    }

    private async ValueTask SkipLineFeed(CancellationToken token, ReadObservation? observation)
    {
        if (position == length)
        {
            observation?.CrBoundary();
            if (!await Refill(token, observation).ConfigureAwait(false)) return;
        }
        if (chars[position] == '\n') position++;
    }

    private async ValueTask<bool> Refill(CancellationToken token, ReadObservation? observation)
    {
        position = 0;
        length = 0;
        while (!ended && length == 0)
        {
            ValueTask<int> pending = stream.ReadAsync(bytes.AsMemory(preambleBytes), token);
            observation?.Refill(pending.IsCompleted);
            int read = await pending.ConfigureAwait(false);
            observation?.ReadBytes(read);
            ended = read == 0;
            int count = preambleBytes + read;
            bool checkingPreamble = preamble;
            int offset = Preamble(count);
            if (checkingPreamble) observation?.Preamble(offset, preamble);
            if (preamble) continue;
            length = decoder.GetChars(bytes.AsSpan(offset, count - offset), chars, flush: ended);
            observation?.Decoded(length);
        }
        return length != 0;
    }

    private int Preamble(int count)
    {
        if (!preamble) return 0;
        ReadOnlySpan<byte> prefix = encoding.Preamble;
        int checkedBytes = Math.Min(count, prefix.Length);
        bool matches = bytes.AsSpan(0, checkedBytes).SequenceEqual(prefix[..checkedBytes]);
        if (matches && count < prefix.Length && !ended)
        {
            preambleBytes = count;
            return 0;
        }
        preamble = false;
        preambleBytes = 0;
        return matches && count >= prefix.Length ? prefix.Length : 0;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) stream.Dispose();
        disposed = true;
        base.Dispose(disposing);
    }

    private sealed class ReadObservation(RuntimeTimelineScope trace, bool buffered)
    {
        private long refills;
        private long pending;
        private long bytes;
        private long units;
        private long fragments;
        private long preambleBytes;
        private long preambleRefills;
        private bool crBoundary;

        internal void Refill(bool completed) { refills++; if (!completed) pending++; }
        internal void ReadBytes(int count) => bytes += count;
        internal void Decoded(int count) => units += count;
        internal void Preamble(int removed, bool incomplete)
        {
            preambleBytes += removed;
            if (incomplete) preambleRefills++;
        }
        internal void Fragment() => fragments++;
        internal void CrBoundary() => crBoundary = true;
        internal void Complete()
        {
            trace.SetAttribute("input.decoder", "owned-utf8");
            trace.SetAttribute("input.reader_path", refills == 0 ? "buffered" : "refill");
            trace.SetMetric("input.buffered_entry", buffered ? 1 : 0);
            trace.SetMetric("input.refills", refills);
            trace.SetMetric("input.refills_pending", pending);
            trace.SetMetric("input.bytes_decoded", bytes);
            trace.SetMetric("input.utf16_decoded", units);
            trace.SetMetric("input.line_fragments", fragments);
            trace.SetMetric("input.cr_boundary", crBoundary ? 1 : 0);
            trace.SetMetric("input.preamble_bytes", preambleBytes);
            trace.SetMetric("input.preamble_refills", preambleRefills);
        }
    }
}
