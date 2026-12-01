using Msync.Core;
using Msync.Core.Native;
using NativePathValue = Msync.Core.Native.NativePath;

namespace Msync.Runtime.Native;

public static partial class NativeHostIO
{
    internal static async ValueTask TransferPathBatchAsync(NativePathValue[] sources, NativePathValue destination,
        NativeRuntimeContext context, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (context.DryRun)
        {
            await context.Output.WriteLineAsync($"Range<Path> -> {destination}");
            return;
        }
        if (sources.Length == 0) return;
        ValidatePathNames(sources);

        bool replace = IsReplacement(destination);
        var remote = sources.Where(path => Remote(path).HasValue).ToArray();
        if (Remote(destination) is { } target)
        {
            if (remote.Length == sources.Length && remote.All(path => Remote(path) == target))
                await CopyRemoteAsync(remote, destination, context, true, replace, true, token);
            else if (remote.Length == 0)
                await UploadPayloadAsync(sources, null, destination, context, true, replace, true, token);
            else
                await RelayPathsAsync(sources, destination, context, true, replace, true, token);
            return;
        }
        if (remote.Length == 0)
        {
            if (replace) await ReplaceLocalCohortAsync(sources, destination, context, token);
            else if (OperatingSystem.IsLinux())
                await Task.Run(() => CopyLocalSmallCohortAsync(sources, destination, context, token), token);
            else
                foreach (var source in sources)
                    await CopyLocalPathAsync(source, PhysicalTargetPath(destination, source, context, true),
                        context, true, false, token);
            return;
        }
        if (remote.Length == sources.Length && remote.All(path => path.Connection == remote[0].Connection))
            await DownloadAsync(remote, destination, context, true, replace, token);
        else
            await CopyMixedLocalCohortAsync(sources, destination, context, replace, token);
    }

    private static async Task CopyLocalSmallCohortAsync(NativePathValue[] sources, NativePathValue destination,
        NativeRuntimeContext context, CancellationToken token)
    {
        using var trace = context.Timeline?.Begin("file.cohort.local");
        trace?.SetAttribute("destination.raw", destination.Raw);
        trace?.SetMetric("cohort.selected", sources.Length);
        long admitted = 0, fallback = 0;
        using var cohort = new TransferFiles.SmallFileCohort(token, context.BufferSize, context.Timeline);
        try
        {
            string root = context.LocalPath(destination);
            trace?.SetAttribute("destination.resolved_path", root);
            for (int index = 0; index < sources.Length; index++)
            {
                NativePathValue source = sources[index];
                string target, input;
                {
                    using var project = context.Timeline?.Begin("file.cohort.project");
                    project?.SetAttribute("source.raw", source.Raw);
                    project?.SetAttribute("destination.raw", destination.Raw);
                    project?.SetMetric("cohort.source_index", index);
                    try
                    {
                        target = PhysicalTargetPath(destination, source, context, true);
                        project?.SetAttribute("destination.resolved_path", target);
                        input = context.LocalPath(source);
                        project?.SetAttribute("source.resolved_path", input);
                    }
                    catch (Exception error) { project?.Fail(error); cohort.Finish(); throw; }
                }
                if (cohort.TryCopy(input, target, root, index)) { admitted++; continue; }
                fallback++;
                await CopyLocalPathAsync(source, target, context, true, false, token);
            }
            cohort.Finish();
        }
        catch (Exception error) { trace?.Fail(error); throw; }
        finally
        {
            trace?.SetMetric("cohort.admitted", admitted);
            trace?.SetMetric("cohort.queued", cohort.QueuedFiles);
            trace?.SetMetric("cohort.same_nodes", cohort.SameNodes);
            trace?.SetMetric("cohort.probe_barriers", cohort.ProbeBarriers);
            trace?.SetMetric("cohort.fallbacks", fallback);
        }
    }

    private static void ValidatePathNames(IReadOnlyList<NativePathValue> sources)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            string name = Basename(source);
            if (!names.Add(name)) throw new MsyncException($"Selected sources collide at destination name '{name}'.");
        }
    }
}
