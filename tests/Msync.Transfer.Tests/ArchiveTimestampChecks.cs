using System.Diagnostics;
using System.Formats.Tar;
using System.Globalization;
using System.Text;
using Msync.Runtime;

internal static class ArchiveTimestampChecks
{
    internal static async Task RunAsync()
    {
        if (!OperatingSystem.IsLinux()) return;
        string root = Path.GetFullPath(Path.Combine(".temp", "archive-timestamps", Guid.NewGuid().ToString("N")));
        string source = Path.Combine(root, "source"), target = Path.Combine(root, "target");
        Directory.CreateDirectory(Path.Combine(source, "nested"));
        Directory.CreateDirectory(target);
        try
        {
            NativeTimestamp first = new(1_700_000_000, 123_456_789), second = new(1_700_000_000, 123_456_790);
            foreach (string name in new[] { "00-same", "01-same", "02-next-ns", "03-same-ns", "04-original", "nested/leaf", "long-" + new string('x', 180) + "可莉" })
            {
                string path = Path.Combine(source, name);
                await File.WriteAllTextAsync(path, name == "01-same" ? "" : name + " payload 🧪\n");
                File.SetUnixFileMode(path, name == "00-same" ? (UnixFileMode)0x1e9 : (UnixFileMode)0x1a0);
                (name is "02-next-ns" or "03-same-ns" ? second : first).Apply(path);
            }
            string link = Path.Combine(source, "link\n%0A");
            File.CreateSymbolicLink(link, "missing%0A\n");
            second.Apply(link, link: true);
            File.SetUnixFileMode(Path.Combine(source, "nested"), (UnixFileMode)0x1e8);
            first.Apply(Path.Combine(source, "nested"), directory: true);
            first.Apply(source, directory: true);
            List<string> nodes = [];
            Visit(source);
            int updates = 0;
            NativeTimestamp? previous = null;
            foreach (string node in nodes)
            {
                NativeTimestamp modified = NativeFileMetadata.Capture(node).Modified;
                if (previous != modified) updates++;
                previous = modified;
            }
            var records = new List<RuntimeTimelineRecord>();
            RuntimeTimeline timeline = new(records.Add, "archive-timestamps");
            byte[] archive;
            using (MemoryStream bytes = new())
            {
                await using (TarWriter writer = new(bytes, TarEntryFormat.Pax, leaveOpen: true))
                    await NativeTransferProtocol.NativeWriteArchiveNodeAsync(writer, source, "payload", default, timeline);
                archive = bytes.ToArray();
            }
            Require(GlobalHeaders(archive) == updates && updates < nodes.Count, "global mtime changes and exact nanosecond reuse");
            Require(records.Count(row => row.Name == "transport.archive.mtime") == updates
                && records.Where(row => row.Name == "transport.archive.write_entry").Sum(row => (long)row.Metrics["archive.mtime.global_reused"]) == nodes.Count - updates,
                "actual metadata phase and per-entry reuse census");
            var start = new ProcessStartInfo("tar") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add("-xpf"); start.ArgumentList.Add("-"); start.ArgumentList.Add("-C"); start.ArgumentList.Add(target);
            using Process process = Process.Start(start) ?? throw new IOException("Cannot start tar");
            Task<string> errors = process.StandardError.ReadToEndAsync();
            await process.StandardInput.BaseStream.WriteAsync(archive);
            process.StandardInput.Close();
            await process.WaitForExitAsync();
            Require(process.ExitCode == 0 && await errors == "", "independent GNU tar accepts the archive");
            foreach (string node in nodes)
            {
                string relative = Path.GetRelativePath(source, node);
                string installed = relative == "." ? Path.Combine(target, "payload") : Path.Combine(target, "payload", relative);
                FileMetadata before = NativeFileMetadata.Capture(node), after = NativeFileMetadata.Capture(installed);
                Require(before.Modified == after.Modified && before.Mode == after.Mode && before.IsLink == after.IsLink,
                    "nanosecond timestamp, mode and node kind: " + relative);
                if (before.IsLink) Require(new FileInfo(node).LinkTarget == new FileInfo(installed).LinkTarget, "dangling link target");
                else if (before.IsRegular) Require(File.ReadAllBytes(node).AsSpan().SequenceEqual(File.ReadAllBytes(installed)), "payload: " + relative);
            }
            using (MemoryStream fresh = new())
            {
                await using (TarWriter writer = new(fresh, TarEntryFormat.Pax, leaveOpen: true))
                    await NativeTransferProtocol.NativeWriteArchiveNodeAsync(writer, Path.Combine(source, "00-same"), "fresh", default, null);
                Require(GlobalHeaders(fresh.ToArray()) == 1, "another archive publishes its first timestamp independently");
            }
            string unreadable = Path.Combine(source, "00-same");
            File.SetUnixFileMode(unreadable, 0);
            try
            {
                using MemoryStream canceled = new();
                await using TarWriter writer = new(canceled, TarEntryFormat.Pax, leaveOpen: true);
                using CancellationTokenSource cancellation = new();
                cancellation.Cancel();
                try
                {
                    await NativeTransferProtocol.NativeWriteArchiveNodeAsync(writer, unreadable, "canceled",
                        cancellation.Token, timeline, timestamps: new() { Modified = first });
                    throw new InvalidOperationException("Canceled timestamp reuse opened a member");
                }
                catch (OperationCanceledException error) when (error.CancellationToken == cancellation.Token) { }
            }
            finally { File.SetUnixFileMode(unreadable, (UnixFileMode)0x1e9); }
            Console.WriteLine($"PASS archive timestamp transitions: {nodes.Count} entries, {updates} global updates; GNU extraction modes/nanosecond mtimes/links and independent owner passed");

            void Visit(string path)
            {
                nodes.Add(path);
                FileMetadata metadata = NativeFileMetadata.Capture(path);
                if (!metadata.IsDirectory || metadata.IsLink) return;
                foreach (string child in Directory.EnumerateFileSystemEntries(path).Order(StringComparer.Ordinal)) Visit(child);
            }
        }
        finally { Directory.Delete(root, true); }
    }

    private static int GlobalHeaders(byte[] bytes)
    {
        int position = 0, headers = 0;
        while (position + 512 <= bytes.Length && bytes[position] != 0)
        {
            ReadOnlySpan<byte> header = bytes.AsSpan(position, 512);
            int size = Convert.ToInt32(Encoding.ASCII.GetString(header.Slice(124, 12)).Trim('\0', ' '), 8);
            if (header[156] == (byte)'g') headers++;
            position += 512 + ((size + 511) & ~511);
        }
        return headers;
    }

    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}
