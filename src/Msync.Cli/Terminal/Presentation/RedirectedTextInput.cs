using Msync.Runtime;
using Msync.Runtime.Native;

namespace Msync.Cli;

// One lazy buffer owns command and program reads from the redirected stdin stream.
internal sealed class RedirectedTextInput : TextReader, IObservedLineInput
{
    private Utf8TextInput? reader;
    private Utf8TextInput Reader => reader ??= new(Console.OpenStandardInput());

    public static RedirectedTextInput? Open() => Console.IsInputRedirected ? new() : null;

    public override ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken) =>
        Reader.ReadLineAsync(cancellationToken);

    ValueTask<string?> IObservedLineInput.ReadLineAsync(CancellationToken token, RuntimeTimelineScope? trace) =>
        Reader.ReadLineAsync(token, trace);

    public override Task<string> ReadToEndAsync(CancellationToken cancellationToken) =>
        Reader.ReadToEndAsync(cancellationToken);

    protected override void Dispose(bool disposing)
    {
        if (disposing) reader?.Dispose();
        base.Dispose(disposing);
    }
}
