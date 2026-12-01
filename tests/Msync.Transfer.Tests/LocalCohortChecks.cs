using System.Collections.Concurrent;
using Msync.Core;
using Msync.Runtime;
using Msync.Runtime.Native;
using NativePathValue = Msync.Core.Native.NativePath;

internal static class LocalCohortChecks
{
    private static readonly string[] Names = [.. Enumerable.Range(0, 24).Select(index => $"{index:D3}-可莉\n%\\.bin"), "024-large.bin"];

    internal static async Task RunAsync(bool expectQueued)
    {
        if (!OperatingSystem.IsLinux()) return;
        string root = Path.GetFullPath(Path.Combine(".temp", "local-cohort-checks", Guid.NewGuid().ToString("N")));
        string input = Path.Combine(root, "input"), output = Path.Combine(root, "output");
        Directory.CreateDirectory(input);
        Directory.CreateDirectory(output);
        try
        {
            for (int index = 0; index < Names.Length; index++)
            {
                string path = Path.Combine(input, Names[index]);
                byte[] data = new byte[index == 24 ? 65537 : index % 2 == 0 ? 65536 : 17];
                data.AsSpan().Fill((byte)index);
                await File.WriteAllBytesAsync(path, data);
                File.SetUnixFileMode(path, (UnixFileMode)(index % 2 == 0 ? 0x1e8 : 0x1a0));
                new NativeTimestamp(1_700_000_000, 123_456_789 + index).Apply(path);
            }
            File.SetUnixFileMode(output, (UnixFileMode)0x1e8);
            string sentinel = Path.Combine(output, ".msync-unrelated");
            await File.WriteAllTextAsync(sentinel, "receiver-owned");
            NativePathValue[] paths = Names.Select(name => new NativePathValue(Path.Combine("input", name), root)).ToArray();
            NativePathValue target = new("output/", root);
            string blocked = Path.Combine(output, Names[13]);
            Directory.CreateDirectory(blocked);
            await File.WriteAllTextAsync(Path.Combine(blocked, "receiver-owned"), "retain");
            ConcurrentBag<RuntimeTimelineRecord> failed = [];
            try
            {
                await Copy(paths, target, failed);
                throw new InvalidOperationException("Blocked local cohort unexpectedly succeeded");
            }
            catch (IOException error) when (error.Message.Contains("directory", StringComparison.OrdinalIgnoreCase)) { }
            for (int index = 0; index < 13; index++) VerifyFile(index);
            for (int index = 14; index < Names.Length; index++)
                Require(!File.Exists(Path.Combine(output, Names[index])), "later publication is absent after the obstruction");
            Require(File.ReadAllText(Path.Combine(blocked, "receiver-owned")) == "retain", "receiver obstruction retained");
            VerifyStages();
            VerifyWorkers(failed, expectQueued);
            Require(failed.Any(row => row.Name == "file.publish" && row.Outcome == "error" && row.Error is IOException),
                "blocked publish reports its concrete owning failure");
            Directory.Delete(blocked, recursive: true);
            ConcurrentBag<RuntimeTimelineRecord> recovered = [];
            await Copy(paths, target, recovered);
            for (int index = 0; index < Names.Length; index++) VerifyFile(index);
            VerifyStages();
            VerifyWorkers(recovered, expectQueued);
            Require(recovered.Count(row => row.Name == "file.sync" && row.Outcome == "ok") == Names.Length
                && recovered.Count(row => row.Name == "file.publish" && row.Outcome == "ok") == Names.Length,
                "one fsync and atomic publication per non-alias member across the size boundary");
            Require(File.GetUnixFileMode(output) == (UnixFileMode)0x1e8, "the flat destination keeps its own directory mode");

            Directory.Delete(output, recursive: true);
            Directory.CreateDirectory(output);
            await File.WriteAllTextAsync(sentinel, "receiver-owned");
            string denied = Path.Combine(input, Names[13]);
            File.SetUnixFileMode(denied, 0);
            try
            {
                try
                {
                    await Copy(paths, target, []);
                    throw new InvalidOperationException("Unreadable cohort source unexpectedly succeeded");
                }
                catch (UnauthorizedAccessException error) when (error.Message.Contains(Names[13], StringComparison.Ordinal)) { }
                for (int index = 0; index < 13; index++) VerifyFile(index);
                for (int index = 13; index < Names.Length; index++)
                    Require(!File.Exists(Path.Combine(output, Names[index])), "source failure publishes only its preceding prefix");
                VerifyStages();
            }
            finally { File.SetUnixFileMode(denied, (UnixFileMode)0x1a0); }
            await Copy(paths, target, []);
            for (int index = 0; index < Names.Length; index++) VerifyFile(index);
            VerifyStages();
            await CheckAliases(root);
            await CheckMixed(root);
            await CheckTraversalDependency(root);
            await CheckMissingTraversal(root, expectQueued);
            await CheckPublishedLeaf(root);
            Console.WriteLine("PASS local finite cohort: exact bytes/modes/nanoseconds/native spellings, publication and source-error prefixes/retries, owned stages, hardlink/same-node identity and mixed barriers");

            Task Copy(NativePathValue[] selected, NativePathValue destination, ConcurrentBag<RuntimeTimelineRecord> records)
            {
                NativeRuntimeContext context = new(new ExecutionOptions(WorkingDirectory: root) { Timeline = new(records.Add, "local-cohort") });
                return NativeHostIO.TransferPathBatchAsync(selected, destination, context, default).AsTask();
            }

            void VerifyFile(int index)
            {
                string source = Path.Combine(input, Names[index]), installed = Path.Combine(output, Names[index]);
                FileMetadata before = NativeFileMetadata.Capture(source), after = NativeFileMetadata.Capture(installed);
                Require(File.ReadAllBytes(source).AsSpan().SequenceEqual(File.ReadAllBytes(installed))
                    && before.Mode == after.Mode && before.Modified == after.Modified, "exact file: " + Names[index]);
            }

            void VerifyStages()
            {
                Require(File.ReadAllText(sentinel) == "receiver-owned", "receiver-owned sentinel retained");
                Require(Directory.EnumerateFileSystemEntries(output, ".msync-*").SequenceEqual([sentinel]), "all and only owned stages removed");
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static void VerifyWorkers(ConcurrentBag<RuntimeTimelineRecord> records, bool expectQueued)
    {
        int starts = records.Count(row => row.Name == "file.sync.worker.start");
        Require(starts == (expectQueued ? 4 : 0), "flat cohort execution uses only its expected scoped workers");
        if (!expectQueued) return;
        Require(records.Count(row => row.Name == "file.sync.workers.stop" && row.Outcome == "ok" && row.Metrics["workers.count"] == 4) == 1,
            "all four workers join once on success and failure");
        Require(records.Where(row => row.Name == "file.publication.wait").All(row => row.Metrics["queue.capacity"] == 8 && row.Metrics["queue.depth"] <= 8),
            "existing bounded publication queue reused");
    }

    private static async Task CheckAliases(string root)
    {
        string source = Path.Combine(root, "alias-input"), target = Path.Combine(root, "alias-output");
        Directory.CreateDirectory(source); Directory.CreateDirectory(target);
        await File.WriteAllTextAsync(Path.Combine(source, "replace"), "new bytes");
        await File.WriteAllTextAsync(Path.Combine(target, "replace"), "old bytes");
        NativeFileIdentity.CreateHardLink(Path.Combine(target, "old-alias"), Path.Combine(target, "replace"));
        await File.WriteAllTextAsync(Path.Combine(source, "same"), "same inode");
        NativeFileIdentity.CreateHardLink(Path.Combine(target, "same"), Path.Combine(source, "same"));
        await File.WriteAllTextAsync(Path.Combine(target, "self"), "receiver self");
        NativeRuntimeContext context = new(new ExecutionOptions(WorkingDirectory: root));
        NativePathValue[] paths = [new("alias-input/replace", root), new("alias-input/same", root), new("alias-output/self", root)];
        await NativeHostIO.TransferPathBatchAsync(paths, new("alias-output/", root), context, default);
        Require(File.ReadAllText(Path.Combine(target, "replace")) == "new bytes" && File.ReadAllText(Path.Combine(target, "old-alias")) == "old bytes",
            "atomic replacement leaves the old receiver hardlink inode intact");
        Require(NativeFileIdentity.Equivalent(Path.Combine(source, "same"), Path.Combine(target, "same")), "same-node no-op retains exact alias identity");
        Require(File.ReadAllText(Path.Combine(target, "self")) == "receiver self", "source in the destination remains a same-node no-op");
    }

    private static async Task CheckMixed(string root)
    {
        string source = Path.Combine(root, "mixed-input"), target = Path.Combine(root, "mixed-output");
        Directory.CreateDirectory(Path.Combine(source, "tree"));
        await File.WriteAllTextAsync(Path.Combine(source, "first"), "first");
        await File.WriteAllTextAsync(Path.Combine(source, "tree", "nested"), "nested");
        await File.WriteAllTextAsync(Path.Combine(source, "last"), "last");
        string link = "missing\n%可莉";
        File.CreateSymbolicLink(Path.Combine(source, "link"), link);
        NativeRuntimeContext context = new(new ExecutionOptions(WorkingDirectory: root));
        NativePathValue[] paths = [new("mixed-input/first", root), new("mixed-input/tree", root), new("mixed-input/link", root), new("mixed-input/last", root)];
        await NativeHostIO.TransferPathBatchAsync(paths, new("mixed-output/", root), context, default);
        Require(File.ReadAllText(Path.Combine(target, "first")) == "first" && File.ReadAllText(Path.Combine(target, "tree", "nested")) == "nested"
            && File.ReadAllText(Path.Combine(target, "last")) == "last" && new FileInfo(Path.Combine(target, "link")).LinkTarget == link,
            "directories and symbolic links preserve their legacy operations between file segments");
    }

    private static async Task CheckTraversalDependency(string root)
    {
        string source = Path.Combine(root, "traversal-input"), target = Path.Combine(root, "traversal-output");
        string external = Path.Combine(root, "external"), alias = Path.Combine(root, "traversal-alias");
        Directory.CreateDirectory(source); Directory.CreateDirectory(target); Directory.CreateDirectory(external);
        await File.WriteAllTextAsync(Path.Combine(source, "gate"), "regular replacement");
        await File.WriteAllTextAsync(Path.Combine(external, "later"), "not consumed after gate replacement");
        Directory.CreateSymbolicLink(Path.Combine(target, "gate"), external);
        Directory.CreateSymbolicLink(alias, Path.Combine(target, "gate"));
        NativeRuntimeContext context = new(new ExecutionOptions(WorkingDirectory: root));
        NativePathValue[] paths = [new("traversal-input/gate", root), new("traversal-alias/later", root)];
        try
        {
            await NativeHostIO.TransferPathBatchAsync(paths, new("traversal-output/", root), context, default);
            throw new InvalidOperationException("A later source must observe the earlier replacement of its intermediate directory link");
        }
        catch (IOException error) when (error.Message.Contains("later", StringComparison.Ordinal)) { }
        Require(File.ReadAllText(Path.Combine(target, "gate")) == "regular replacement" && !File.Exists(Path.Combine(target, "later")),
            "directory-link target publication is a dependency barrier, not a future-source snapshot");
        Require(!Directory.EnumerateFileSystemEntries(target, ".msync-*").Any(), "dependency failure removes owned stages");
    }

    private static async Task CheckMissingTraversal(string root, bool expectQueued)
    {
        string work = Path.Combine(root, "missing-traversal"), input = Path.Combine(work, "incoming"), output = Path.Combine(work, "out");
        Directory.CreateDirectory(input); Directory.CreateDirectory(output);
        await File.WriteAllTextAsync(Path.Combine(input, "gate"), "published regular file");
        Directory.CreateSymbolicLink(Path.Combine(work, "bridge"), Path.Combine(output, "gate"));
        NativePathValue later = new("bridge/later.txt", work), destination = new("out/", work);
        ConcurrentBag<RuntimeTimelineRecord> records = [];
        NativeRuntimeContext context = new(new ExecutionOptions(WorkingDirectory: work) { Timeline = new(records.Add, "missing-traversal") });
        IOException actual;
        try
        {
            await NativeHostIO.TransferPathBatchAsync([new("incoming/gate", work), later], destination, context, default);
            throw new InvalidOperationException("Missing intermediate source unexpectedly succeeded");
        }
        catch (IOException error) { actual = error; }
        IOException serial;
        try
        {
            await NativeHostIO.TransferPathAsync(later, destination, context, default);
            throw new InvalidOperationException("Serial intermediate source unexpectedly succeeded");
        }
        catch (IOException error) { serial = error; }
        Require(actual.GetType() == serial.GetType() && actual.HResult == serial.HResult && actual.Message == serial.Message,
            "pre-stage failure is reobserved after its prefix instead of reporting stale ENOENT");
        Require(File.ReadAllText(Path.Combine(output, "gate")) == "published regular file" && !File.Exists(Path.Combine(output, "later.txt")),
            "missing traversal retains the completed prefix only");
        Require(!Directory.EnumerateFileSystemEntries(output, ".msync-*").Any(), "missing traversal cleans owned stages");
        if (expectQueued)
            Require(records.Any(row => row.Name == "file.cohort.admission" && row.Outcome == "ok" && row.Error is null
                && row.Attributes.GetValueOrDefault("cohort.decision") == "prefix_reobserve" && row.Metrics["cohort.probe_barrier"] == 1),
                "provisional probe failure is a nonterminal barrier, not a fake terminal error");

        string blocked = Path.Combine(output, "first");
        Directory.CreateDirectory(blocked);
        await File.WriteAllTextAsync(Path.Combine(input, "first"), "must fail before gate");
        File.Delete(Path.Combine(output, "gate"));
        records.Clear();
        try
        {
            await NativeHostIO.TransferPathBatchAsync([new("incoming/first", work), new("incoming/gate", work), later], destination, context, default);
            throw new InvalidOperationException("A blocked earlier publication unexpectedly succeeded");
        }
        catch (IOException error)
        {
            Require(error.Message.Contains("first", StringComparison.Ordinal) && error.Message.Contains("directory", StringComparison.OrdinalIgnoreCase),
                "a failed prefix publication retains its first primary cause");
        }
        Require(Directory.Exists(blocked) && !File.Exists(Path.Combine(output, "gate")) && !File.Exists(Path.Combine(output, "later.txt")),
            "a failed reobservation barrier never publishes the later pending stage");
        Require(!Directory.EnumerateFileSystemEntries(output, ".msync-*").Any(), "failed barrier cleans its own stages");
        Require(records.Any(row => row.Name == "file.copy" && row.Outcome == "error"
            && row.Attributes.GetValueOrDefault("source.resolved_path") == Path.Combine(input, "first")), "first failing file remains the owning failure");
        Require(!records.Any(row => row.Error?.Message.Contains("later", StringComparison.Ordinal) == true),
            "a provisional later probe never replaces the earlier publication failure");
    }

    private static async Task CheckPublishedLeaf(string root)
    {
        string work = Path.Combine(root, "published-leaf"), input = Path.Combine(work, "incoming"), output = Path.Combine(work, "out");
        Directory.CreateDirectory(input); Directory.CreateDirectory(output);
        await File.WriteAllTextAsync(Path.Combine(input, "gate"), "newly available leaf");
        string target = Path.Combine(output, "gate");
        File.CreateSymbolicLink(Path.Combine(work, "leaf"), target);
        NativeRuntimeContext context = new(new ExecutionOptions(WorkingDirectory: work));
        await NativeHostIO.TransferPathBatchAsync([new("incoming/gate", work), new("leaf", work)], new("out/", work), context, default);
        Require(File.ReadAllText(Path.Combine(work, "leaf")) == "newly available leaf"
            && new FileInfo(Path.Combine(output, "leaf")).LinkTarget == target
            && File.ReadAllText(Path.Combine(output, "leaf")) == "newly available leaf",
            "a formerly dangling leaf sees the published source and retains native link spelling");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
