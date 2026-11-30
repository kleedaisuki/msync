using System.Buffers;
using System.Buffers.Text;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Msync.Cli;

internal sealed class JsonRpcTransport(LanguageServerObservation? observation = null)
{
    private readonly Stream input = new BufferedStream(Console.OpenStandardInput(), 16384);
    private readonly Stream output = Console.OpenStandardOutput();
    // Only the protocol event loop writes. Keep its UTF-8 workspace across replies.
    private readonly ArrayBufferWriter<byte> buffer = new(4096);
    private Utf8JsonWriter? writer;

    internal JsonDocument? Read()
    {
        int length = -1;
        while (true)
        {
            StringBuilder line = new();
            int value;
            while ((value = input.ReadByte()) != -1 && value != '\n') if (value != '\r') line.Append((char)value);
            if (value == -1) return null;
            if (line.Length == 0) break;
            string header = line.ToString();
            if (header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) length = int.Parse(header.AsSpan(15), System.Globalization.CultureInfo.InvariantCulture);
        }
        if (length < 0) throw new InvalidDataException("LSP message has no Content-Length header.");
        byte[] bytes = new byte[length];
        input.ReadExactly(bytes);
        return JsonDocument.Parse(bytes);
    }

    internal int Write(JsonNode value)
    {
        using (var serialize = observation?.BeginTransport("serialize", value))
        {
            long allocated = serialize is null ? 0 : GC.GetAllocatedBytesForCurrentThread();
            try
            {
                bool reused = writer is not null;
                buffer.ResetWrittenCount();
                if (writer is null) writer = new(buffer);
                else writer.Reset(buffer);
                value.WriteTo(writer);
                writer.Flush();
                long allocation = serialize is null ? 0 : GC.GetAllocatedBytesForCurrentThread() - allocated;
                serialize?.SetMetric("lsp.response_bytes", buffer.WrittenCount);
                serialize?.SetMetric("buffer.capacity_bytes", buffer.Capacity);
                serialize?.SetAttribute("buffer.reused", reused ? "true" : "false");
                serialize?.SetMetric("managed.allocated_bytes", allocation);
                serialize?.Complete();
            }
            catch (Exception error) { serialize?.Fail(error); throw; }
        }
        using (var send = observation?.BeginTransport("write", value))
        {
            try
            {
                Span<byte> header = stackalloc byte[32];
                "Content-Length: "u8.CopyTo(header);
                Utf8Formatter.TryFormat(buffer.WrittenCount, header[16..], out int digits);
                "\r\n\r\n"u8.CopyTo(header[(16 + digits)..]);
                output.Write(header[..(20 + digits)]);
                output.Write(buffer.WrittenSpan);
                output.Flush();
                send?.SetMetric("lsp.response_bytes", buffer.WrittenCount);
                send?.Complete();
            }
            catch (Exception error) { send?.Fail(error); throw; }
        }
        return buffer.WrittenCount;
    }
}
