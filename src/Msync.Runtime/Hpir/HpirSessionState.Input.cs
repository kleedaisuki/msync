using System.Numerics;
using Msync.Core;
using Msync.Core.Hpir;

namespace Msync.Runtime.Hpir;

internal sealed unsafe partial class HpirSessionState
{
    internal Exception? PublishCompletedInputs(HpirProgram program, HpirWork owner, HpirDiagnostics diagnostics,
        RuntimeProfile.HpirCensus? census)
    {
        if (!owner.HasTrackedInputCells || storedTextSlots is not { Count: > 0 } slots) return null;
        List<Exception>? failures = null;
        foreach (int slot in slots)
        {
            if (!cells.TryGetValue(slot, out var cell) || *(byte*)cell.Flag == 0) continue;
            nint address = cell.Aliased ? *(nint*)cell.Address : cell.Address;
            nint storage = address + (cell.Union?.PointerOffset ?? 0);
            nint completion = *(nint*)storage;
            if (!owner.TryInputCell(completion, out var site)) continue;
            try { PublishInputSlot(program, owner, diagnostics, census, slot, cell, storage, completion, site); }
            catch (Exception error) { (failures ??= []).Add(error); }
        }
        return failures?.Count switch
        {
            null or 0 => null,
            1 => failures[0],
            _ => new AggregateException("HPIR completed input publication failed.", failures)
        };
    }

    private void PublishInputSlot(HpirProgram program, HpirWork owner, HpirDiagnostics diagnostics,
        RuntimeProfile.HpirCensus? census, int slot, PersistentGlobal cell, nint storage, nint address, HpirWorkSite site)
    {
        using RuntimeTimelineScope? trace = site.Begin("hpir.session.input_publish");
        trace?.SetMetric("session.slot", slot);
        var completion = (HpirTextCompletion*)address;
        try
        {
            nint text;
            if (completion->Kind == HpirTextCompletionKind.Ready)
            {
                text = completion->Text;
                trace?.SetAttribute("input.publication", "reuse_ready");
            }
            else if (completion->Kind == HpirTextCompletionKind.Input
                && owner.TryCompletedInput(completion->Job, out string? contents))
            {
                int job = completion->Job;
                text = contents is null ? 0 : PublishInputText(program, diagnostics, census, site, contents, trace);
                *completion = new(text);
                bool released = owner.ReleasePublishedInput(job);
                trace?.SetMetric("work.input_result_released", released ? 1 : 0);
                trace?.SetAttribute("input.publication", contents is null ? "completed_null" : "completed_text");
            }
            else
            {
                trace?.SetAttribute("input.publication", "unavailable");
                return;
            }
            *(nint*)storage = text;
            if (cell.Union is not null)
                *(byte*)(storage - cell.Union.Value.PointerOffset) = (byte)BitOperations.TrailingZeroCount((uint)(text == 0 ? TypeKind.Null : TypeKind.String));
            normalizedInputSlots.Add(slot);
            trace?.SetAttribute("input.slot", "normalized");
            trace?.SetMetric("input.characters", text == 0 ? 0 : HpirTextStorage.Read(text).Length);
        }
        catch (Exception error)
        {
            Exception failure = error is MsyncException ? error
                : new MsyncException($"Cannot publish completed standard input: {error.Message}", site.Source, error)
                    { DiagnosticCode = "E0300" };
            trace?.Fail(failure);
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private nint PublishInputText(HpirProgram program, HpirDiagnostics diagnostics, RuntimeProfile.HpirCensus? census,
        HpirWorkSite site, string text, RuntimeTimelineScope? trace)
    {
        int layout = program.TextLayout;
        int elements = HpirTextStorage.Elements(text.Length);
        HpirHeap.Allocation allocation;
        try { allocation = heap!.Allocate(layout, elements, clear: false); }
        catch (OutOfMemoryException error)
        {
            SourceSpan? origin = site.Source ?? diagnostics.Source(site.Function, site.Instruction);
            throw new MsyncException($"HPIR guest heap could not allocate layout {layout} ({elements} elements of {program.Layouts[layout].Size} payload bytes)",
                origin, error) { DiagnosticCode = "E0300" };
        }
        int function = site.Function >= 0 ? site.Function : program.EntryPoint;
        long payload = (long)program.Layouts[layout].Size * elements;
        census?.For(function).HeapAllocation(payload, allocation);
        HpirTextStorage.Write(allocation.Address, text.AsSpan());
        trace?.SetMetric("allocation.layout", layout);
        trace?.SetMetric("allocation.payload_bytes", payload);
        trace?.SetMetric("allocation.reserved_bytes", allocation.ReservedBytes);
        trace?.SetMetric("allocation.reused", allocation.Reused ? 1 : 0);
        return allocation.Address;
    }
}
