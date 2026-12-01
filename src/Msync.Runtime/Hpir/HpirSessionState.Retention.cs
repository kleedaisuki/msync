using System.Runtime.CompilerServices;

namespace Msync.Runtime.Hpir;

internal sealed unsafe partial class HpirSessionState
{
    private readonly record struct ScopeRetention(long Roots, long Objects, long References, long Fields,
        long PendingFields, long SharedObjects, long Unresolved);

    private ScopeRetention RetainScopeDependencies(HpirWork owner, ref HpirFuture.SessionRetention? dependencies,
        HpirWorkSite site)
    {
        if (heap is null) return default;
        using RuntimeTimelineScope? trace = site.Begin("hpir.session.retain_scope_dependencies");
        using var references = heap.BeginSessionReferences();
        Stack<nint>? pending = null;
        long roots = 0, objects = 0, edges = 0, fields = 0, pendingFields = 0, shared = 0, unresolved = 0;
        try
        {
            foreach (var cell in cells.Values)
                if (*(byte*)cell.Flag != 0) { (pending ??= new()).Push(cell.Address); ++roots; }
            foreach (var global in statics.Values)
                if (*(byte*)global.Flag != 0) { (pending ??= new()).Push(global.Address); ++roots; }
            if (pending is null) return default;
            HashSet<nint> visited = [];
            while (pending.TryPop(out nint pointer))
            {
                nint address = heap.ResolveSessionOwner(pointer);
                if (address == 0) { ++unresolved; continue; }
                if (!visited.Add(address)) { ++shared; continue; }
                ++objects;
                if (scopeLayouts.TryGetValue(HpirHeap.LayoutOf(address), out var shape))
                {
                    var (count, stride) = heap.SessionElements(address);
                    byte* item = (byte*)address;
                    for (int element = 0; element < count; ++element, item += stride)
                    {
                        foreach (var field in shape)
                        {
                            ++fields;
                            if (field.Completion < 0) continue;
                            nint scalar = Unsafe.ReadUnaligned<nint>(item + field.Completion);
                            if (!HpirFuture.HasPendingSessionDependency(scalar)) continue;
                            (dependencies ??= new(owner)).Retain(scalar);
                            ++pendingFields;
                        }
                    }
                }
                edges += heap.PushSessionReferences(address, pending);
            }
            return new(roots, objects, edges, fields, pendingFields, shared, unresolved);
        }
        catch (Exception error) { trace?.Fail(error); throw; }
        finally
        {
            trace?.SetMetric("roots.initialized_storage", roots);
            trace?.SetMetric("roots.objects", objects);
            trace?.SetMetric("roots.references", edges);
            trace?.SetMetric("roots.fields", fields);
            trace?.SetMetric("roots.pending_fields", pendingFields);
            trace?.SetMetric("roots.shared_objects", shared);
            trace?.SetMetric("roots.nonheap_references", unresolved);
        }
    }
}
