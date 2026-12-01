using System.Collections.Concurrent;
using Msync.Runtime;

internal static class PublicationQueueChecks
{
    internal static async Task RunAsync()
    {
        if (!OperatingSystem.IsLinux()) return;
        string root = Path.GetFullPath(Path.Combine(".temp", "publication-queue", Guid.NewGuid().ToString("N")));
        string source = Path.Combine(root, "source"), target = Path.Combine(root, "target");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(target);
        try
        {
            for (int index = 0; index < 32; index++)
            {
                string path = Path.Combine(source, $"{index:D3}-可莉.bin");
                await File.WriteAllBytesAsync(path, new byte[index == 31 ? 65537 : index % 2 == 0 ? 65536 : 17]);
                File.SetUnixFileMode(path, (UnixFileMode)(index % 2 == 0 ? 0x1e8 : 0x1a0));
                new NativeTimestamp(1_700_000_000, 123_456_789 + index).Apply(path);
            }
            File.SetUnixFileMode(source, (UnixFileMode)0x1e8);
            new NativeTimestamp(1_700_000_001, 123_456_789).Apply(source, directory: true);
            string sentinel = Path.Combine(target, ".msync-unrelated");
            await File.WriteAllTextAsync(sentinel, "receiver-owned");
            string blocked = Path.Combine(target, "017-可莉.bin");
            Directory.CreateDirectory(blocked);
            await File.WriteAllTextAsync(Path.Combine(blocked, "receiver-owned"), "retain");
            ConcurrentBag<RuntimeTimelineRecord> failed = [];
            try
            {
                await TransferFiles.CopyNodeAsync(source, target, default, timeline: new(failed.Add, "publication-failure"));
                throw new InvalidOperationException("Publication into a directory unexpectedly succeeded");
            }
            catch (IOException) { }
            for (int index = 0; index < 17; index++) VerifyFile(index);
            for (int index = 18; index < 32; index++)
                Require(!File.Exists(Path.Combine(target, $"{index:D3}-可莉.bin")), "ordered failure stops the published prefix");
            Require(File.ReadAllText(Path.Combine(blocked, "receiver-owned")) == "retain", "receiver obstruction retained");
            VerifyStages();
            VerifyQueue(failed);
            Require(failed.Any(row => row.Name == "file.publish" && row.Outcome == "error" && row.Error is IOException),
                "publication failure retains its concrete owning cause");
            Directory.Delete(blocked, recursive: true);
            ConcurrentBag<RuntimeTimelineRecord> recovered = [];
            await TransferFiles.CopyNodeAsync(source, target, default, timeline: new(recovered.Add, "publication-recovery"));
            for (int index = 0; index < 32; index++) VerifyFile(index);
            FileMetadata before = NativeFileMetadata.Capture(source), after = NativeFileMetadata.Capture(target);
            Require(before.Mode == after.Mode && before.Modified == after.Modified, "directory metadata follows child publication");
            VerifyStages();
            VerifyQueue(recovered);
            Require(recovered.Count(row => row.Name == "file.sync") == 32
                && recovered.Count(row => row.Name == "file.publish") == 32, "one sync and publication per file across the eligibility boundary");
            Console.WriteLine("PASS publication queue: eight bounded stages, four flush workers; 64KiB boundary, ordered failure and retry preserve bytes/modes/nanoseconds/sentinels");

            void VerifyFile(int index)
            {
                string name = $"{index:D3}-可莉.bin";
                string original = Path.Combine(source, name), installed = Path.Combine(target, name);
                FileMetadata expected = NativeFileMetadata.Capture(original), actual = NativeFileMetadata.Capture(installed);
                Require(File.ReadAllBytes(original).AsSpan().SequenceEqual(File.ReadAllBytes(installed))
                    && expected.Mode == actual.Mode && expected.Modified == actual.Modified, "exact file payload/mode/nanoseconds: " + name);
            }

            void VerifyStages()
            {
                Require(File.ReadAllText(sentinel) == "receiver-owned", "unrelated stage retained");
                Require(Directory.EnumerateFileSystemEntries(target, ".msync-*").SequenceEqual([sentinel]), "all and only owned stages removed");
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static void VerifyQueue(ConcurrentBag<RuntimeTimelineRecord> records)
    {
        RuntimeTimelineRecord[] waits = records.Where(row => row.Name == "file.publication.wait").ToArray();
        Require(waits.All(row => row.Metrics["queue.capacity"] == 8 && row.Metrics["queue.depth"] <= 8)
            && waits.Any(row => row.Metrics["queue.depth"] == 8), "actual publication depth is bounded at eight");
        RuntimeTimelineRecord[] starts = records.Where(row => row.Name == "file.sync.worker.start").ToArray();
        Require(starts.Length == 4 && starts.All(row => row.Metrics["workers.capacity"] == 4), "exactly four lazily owned workers");
        Require(records.Count(row => row.Name == "file.sync.workers.stop" && row.Outcome == "ok" && row.Metrics["workers.count"] == 4) == 1,
            "all four workers join once on success and failure");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
