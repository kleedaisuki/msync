// SPDX-License-Identifier: Apache-2.0 WITH LLVM-exception
// LLVM a55e64432a516fd6507d3ecfba7407cfe425f940: AliasAnalysis.cpp AAResults and BatchAAResults.
using System.Diagnostics;
using Msync.Core.Llvm;
namespace Msync.Optimization.Llvm;

public sealed partial class LlvmAAResults
{
    internal readonly LlvmBasicAliasAnalysis Basic;
    internal readonly LlvmFunction Function;
    internal readonly LlvmDataLayout Layout;
    internal readonly Dictionary<string, ulong>? Metrics;
    public LlvmAAResults(LlvmFunction function, LlvmDataLayout? layout = null, LlvmDominatorTree? tree = null,
        Dictionary<string, ulong>? metrics = null)
    {
        Function = function;
        Layout = layout ?? function.Parent!.DataLayout;
        Metrics = metrics;
        Basic = new(function, Layout, tree, metrics);
    }
    internal void Count(string name)
    {
        if (Metrics is not null) Metrics[name] = Metrics.GetValueOrDefault(name) + 1;
    }
    public LlvmAliasResult Alias(LlvmMemoryLocation a, LlvmMemoryLocation b) => Alias(a, b, new(this));
    public LlvmAliasResult Alias(LlvmValue a, LlvmLocationSize aSize, LlvmValue b, LlvmLocationSize bSize) =>
        Alias(new LlvmMemoryLocation(a, aSize), new LlvmMemoryLocation(b, bSize));
    public LlvmAliasResult Alias(LlvmValue a, LlvmValue b) => Alias(LlvmMemoryLocation.GetBeforeOrAfter(a), LlvmMemoryLocation.GetBeforeOrAfter(b));
    internal LlvmAliasResult Alias(LlvmMemoryLocation a, LlvmMemoryLocation b, LlvmAAQueryInfo query, LlvmInstruction? context = null)
    {
        Debug.Assert(a.Ptr!.Type.IsPointerTy() && b.Ptr!.Type.IsPointerTy());
        Count("aa.alias.queries");
        ++query.Depth;
        LlvmAliasResult result;
        try { result = Basic.Alias(a, b, query, context); }
        finally { --query.Depth; }
        if (query.Depth == 0 && Metrics is not null) Count("aa.alias.result." + result.Kind);
        return result;
    }
    public LlvmModRefInfo GetModRefInfoMask(LlvmMemoryLocation location, bool ignoreLocals = false)
    {
        Count("aa.modref_mask.queries");
        var root = LlvmValueTracking.GetUnderlyingObject(location.Ptr!, metrics: Metrics);
        Count("aa.modref_mask.objects");
        if (TryGetModRefMaskLeaf(root, ignoreLocals, out var result))
        { Count("aa.modref_mask.scratch.deferred"); return result; }
        return GetCompositeModRefInfoMask(root, ignoreLocals);
    }
    internal LlvmModRefInfo GetModRefInfoMask(LlvmMemoryLocation location, LlvmAAQueryInfo query, bool ignoreLocals = false) =>
        GetModRefInfoMask(location, ignoreLocals);

    private bool TryGetModRefMaskLeaf(LlvmValue value, bool ignoreLocals, out LlvmModRefInfo result)
    {
        result = LlvmModRefInfo.NoModRef;
        if (ignoreLocals && value is LlvmAllocaInstruction)
        { Count("aa.modref_mask.leaf.ignored_local"); return true; }
        if (value is LlvmGlobalVariable global)
        {
            if (!global.IsConstant) result = LlvmModRefInfo.ModRef;
            Count(global.IsConstant ? "aa.modref_mask.leaf.constant_global" : "aa.modref_mask.leaf.mutable_global");
            return true;
        }
        if (value is LlvmSelectInstruction or LlvmPhiInstruction) return false;
        Count("aa.modref_mask.leaf.ordinary_object");
        result = LlvmModRefInfo.ModRef;
        return true;
    }

    private LlvmModRefInfo GetCompositeModRefInfoMask(LlvmValue root, bool ignoreLocals)
    {
        const int rootBudget = 8;
        if (root is LlvmPhiInstruction rootPhi && rootPhi.IncomingCount > rootBudget)
        { Count("aa.modref_mask.root_phi_limit"); return LlvmModRefInfo.ModRef; }
        Count("aa.modref_mask.scratch.created");
        var visited = new HashSet<LlvmValue>(ReferenceEqualityComparer.Instance) { root };
        var work = new List<LlvmValue>();
        PushModRefMaskChildren(root, work);
        if (work.Count == 0) return LlvmModRefInfo.NoModRef;
        // The peeled root consumed the first step of the original eight-step walk.
        int remaining = rootBudget - 1;
        do
        {
            var value = LlvmValueTracking.GetUnderlyingObject(work[^1], metrics: Metrics);
            work.RemoveAt(work.Count - 1);
            if (!visited.Add(value)) continue;
            Count("aa.modref_mask.objects");
            if (TryGetModRefMaskLeaf(value, ignoreLocals, out var result))
            { if (result != LlvmModRefInfo.NoModRef) return result; continue; }
            if (value is LlvmPhiInstruction phi)
                if (phi.IncomingCount > remaining) return LlvmModRefInfo.ModRef;
            PushModRefMaskChildren(value, work);
        } while (work.Count != 0 && --remaining != 0);
        if (work.Count != 0) { Count("aa.modref_mask.lookup_limit"); return LlvmModRefInfo.ModRef; }
        return LlvmModRefInfo.NoModRef;
    }
    private static void PushModRefMaskChildren(LlvmValue value, List<LlvmValue> work)
    {
        if (value is LlvmSelectInstruction select)
        { work.Add(select.TrueValue); work.Add(select.FalseValue); }
        else if (value is LlvmPhiInstruction phi)
            for (int index = 0; index < phi.IncomingCount; ++index) work.Add(phi.GetIncomingValue(index));
    }
    public LlvmMemoryEffects GetMemoryEffects(LlvmInstruction instruction)
    {
        if (instruction is LlvmHeapAllocInst)
        { Count("aa.heap.allocator_state_effects"); return LlvmMemoryEffects.InaccessibleMemOnly(); }
        if (instruction is not LlvmCallBase call) return new(GetModRefInfo(instruction, (LlvmMemoryLocation?)null));
        return LlvmMemoryEffects.CreateFromIntValue(call.GetMemoryEffects().Raw);
    }
    public LlvmMemoryEffects GetMemoryEffects(LlvmFunction function) =>
        LlvmMemoryEffects.CreateFromIntValue(function.GetMemoryEffects().Raw);
    public LlvmModRefInfo GetModRefInfo(LlvmInstruction instruction) => GetModRefInfo(instruction, (LlvmMemoryLocation?)null);
    public LlvmModRefInfo GetModRefInfo(LlvmInstruction instruction, LlvmMemoryLocation? location) => GetModRefInfo(instruction, location, new(this));
    public LlvmModRefInfo GetModRefInfo(LlvmInstruction first, LlvmInstruction second) => GetModRefInfo(first, second, new(this));
    public LlvmModRefInfo GetModRefInfo(LlvmInstruction instruction, LlvmCallBase call) => GetModRefInfo(instruction, call, new(this));
    public LlvmModRefInfo GetModRefInfo(LlvmCallBase first, LlvmCallBase second) => GetModRefInfo((LlvmInstruction)first, second, new(this));
}

public sealed class LlvmBatchAAResults
{
    private readonly LlvmAAResults results;
    private readonly LlvmCaptureAnalysis? captures;
    private LlvmAAQueryInfo? query;
    private LlvmAAQueryInfo Query
    {
        get
        {
            if (query is not null) return query;
            results.Count("aa.batch.query.created");
            return query = new(results, captures);
        }
    }
    internal Dictionary<string, ulong>? Metrics => results.Metrics;
    public LlvmBatchAAResults(LlvmAAResults results, LlvmCaptureAnalysis? captures = null)
    {
        this.results = results;
        this.captures = captures;
        results.Count("aa.batch.created");
    }
    public bool MayBeCrossIteration { get => Query.MayBeCrossIteration; set => Query.MayBeCrossIteration = value; }
    public bool UseDominatorTree { get => Query.UseDominatorTree; set => Query.UseDominatorTree = value; }
    public LlvmAliasResult Alias(LlvmMemoryLocation a, LlvmMemoryLocation b) => results.Alias(a, b, Query);
    public LlvmModRefInfo GetModRefInfoMask(LlvmMemoryLocation location, bool ignoreLocals = false) => results.GetModRefInfoMask(location, ignoreLocals);
    public LlvmModRefInfo GetModRefInfo(LlvmInstruction instruction) => GetModRefInfo(instruction, (LlvmMemoryLocation?)null);
    public LlvmModRefInfo GetModRefInfo(LlvmInstruction instruction, LlvmMemoryLocation? location) => results.GetModRefInfo(instruction, location, Query);
    public LlvmModRefInfo GetModRefInfo(LlvmInstruction first, LlvmInstruction second) => results.GetModRefInfo(first, second, Query);
    public LlvmModRefInfo GetModRefInfo(LlvmInstruction instruction, LlvmCallBase call) => results.GetModRefInfo(instruction, call, Query);
    public LlvmModRefInfo GetModRefInfo(LlvmCallBase first, LlvmCallBase second) => results.GetModRefInfo((LlvmInstruction)first, second, Query);
    public LlvmMemoryEffects GetMemoryEffects(LlvmInstruction instruction) => results.GetMemoryEffects(instruction);
}
