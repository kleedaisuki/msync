namespace Msync.Runtime.Hpir;

internal sealed partial class HpirWork
{
    private Dictionary<nint, HpirWorkSite>? inputCells;

    internal bool HasTrackedInputCells => inputCells is { Count: > 0 };

    internal void TrackInputCell(nint address, HpirWorkSite site, HpirHeap heap)
    {
        if (!SessionWork) return;
        (inputCells ??= [])[address] = site;
        heap.TrackWork(this);
    }

    internal bool TryInputCell(nint address, out HpirWorkSite site)
    {
        site = default;
        return inputCells?.TryGetValue(address, out site) == true;
    }

    internal bool TryCompletedInput(int id, out string? value)
    {
        value = null;
        if (!jobs.TryGetValue(id, out Job? job) || job.Kind != HpirWorkKind.Input
            || job is not Job<string?> input || !input.Result.IsCompletedSuccessfully) return false;
        value = input.Result.GetAwaiter().GetResult();
        return true;
    }

    internal bool ReleasePublishedInput(int id)
    {
        if (!jobs.TryGetValue(id, out Job? job) || job.Kind != HpirWorkKind.Input
            || !job.Completion.IsCompletedSuccessfully) return false;
        jobs.Remove(id);
        Detach(job);
        job.Dispose();
        return true;
    }

    private void ForgetInputCells(HpirHeap heap)
    {
        if (inputCells is null) return;
        List<nint>? expired = null;
        foreach (nint address in inputCells.Keys)
            if (!heap.IsMarked(address)) (expired ??= []).Add(address);
        if (expired is null) return;
        foreach (nint address in expired) inputCells.Remove(address);
    }
}
