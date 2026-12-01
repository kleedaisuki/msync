using Msync.Core;
using Msync.Core.Llvm;
using Msync.Optimization.Llvm;

internal static class SroaDriverChecks
{
    internal static int Run()
    {
        DeadAllocas();
        HeapAllocationsRemainHeapAllocations();
        StoredAddressPromotionDependency();
        DirectPromotionAdmission(false);
        DirectPromotionAdmission(true);
        SelfStoredAddressRemainsEscaped();
        return 6;
    }

    private static void DeadAllocas()
    {
        var context = new LlvmContext();
        var module = new LlvmModule("sroa-dead-worklist", context);
        var i32 = LlvmType.GetInt32Ty(context);
        var function = LlvmFunction.Create(LlvmFunctionType.Get(i32), LlvmLinkage.InternalLinkage, "dead", module);
        var entry = new LlvmBasicBlock(context, "entry", function);
        var builder = new LlvmTransformBuilder(entry);
        var dead = new LlvmAllocaInstruction(i32, LlvmConstantInt.Get(i32, 1));
        entry.Append(dead);
        builder.CreateRet(LlvmConstantInt.Get(i32, 17));
        var result = LlvmSroa.Run(function, new(function));
        Program.Require(result.Changed && !result.CFGChanged && dead.Parent is null && entry.Instructions.Count == 1,
            "SROA must drain the dead alloca worklist without rewriting the represented CFG or return.");
    }

    private static void HeapAllocationsRemainHeapAllocations()
    {
        var context = new LlvmContext();
        var module = new LlvmModule("sroa-heap-ownership", context);
        var i64 = LlvmType.GetInt64Ty(context);
        var function = LlvmFunction.Create(LlvmFunctionType.Get(LlvmType.GetPointerTy(context)),
            LlvmLinkage.InternalLinkage, "heap", module);
        var entry = new LlvmBasicBlock(context, "entry", function);
        var heap = new LlvmHeapAllocInst(LlvmConstantInt.Get(i64, 8), new(8));
        entry.Append(heap);
        entry.Append(new LlvmReturnInstruction(context, heap));
        var result = LlvmSroa.Run(function, new(function));
        Program.Require(!result.Changed && !result.CFGChanged && ReferenceEquals(heap.Parent, entry) &&
            ReferenceEquals(((LlvmReturnInstruction)entry.GetTerminator()).ReturnValue, heap),
            "SROA must not reinterpret project HeapAlloc or its escaping identity as an alloca.");
    }

    private static void StoredAddressPromotionDependency()
    {
        var context = new LlvmContext();
        var module = new LlvmModule("sroa-promotion-dependency", context);
        var i32 = LlvmType.GetInt32Ty(context);
        var pointer = LlvmPointerType.Get(context);
        var function = LlvmFunction.Create(LlvmFunctionType.Get(i32), LlvmLinkage.InternalLinkage, "dependency", module);
        var entry = new LlvmBasicBlock(context, "entry", function);
        var one = LlvmConstantInt.Get(i32, 1);
        var holder = new LlvmAllocaInstruction(pointer, one);
        var target = new LlvmAllocaInstruction(i32, one);
        entry.Append(holder);
        entry.Append(target);
        var answer = LlvmConstantInt.Get(i32, 42);
        entry.Append(new LlvmStoreInstruction(answer, target));
        entry.Append(new LlvmStoreInstruction(target, holder));
        var indirect = new LlvmLoadInstruction(pointer, holder);
        entry.Append(indirect);
        var result = new LlvmLoadInstruction(i32, indirect);
        entry.Append(result);
        entry.Append(new LlvmReturnInstruction(context, result));
        var changed = LlvmSroa.Run(function, new(function));
        Program.Require(changed.Changed && changed.Promoted && !changed.CFGChanged &&
            holder.Parent is null && target.Parent is null && entry.Instructions.Count == 1 &&
            ReferenceEquals(((LlvmReturnInstruction)entry.GetTerminator()).ReturnValue, answer),
            "Promoting a pointer holder must requeue the earlier-analyzed target whose stored address stopped escaping.");
    }

    private static void DirectPromotionAdmission(bool reinterpret)
    {
        var context = new LlvmContext();
        var module = new LlvmModule("sroa-direct-admission", context);
        var i64 = LlvmType.GetInt64Ty(context);
        LlvmType allocatedType = reinterpret ? LlvmType.GetDoubleTy(context) : i64;
        var function = LlvmFunction.Create(LlvmFunctionType.Get(i64), LlvmLinkage.InternalLinkage, "admission", module);
        var entry = new LlvmBasicBlock(context, "entry", function);
        var storage = new LlvmAllocaInstruction(allocatedType, LlvmConstantInt.Get(i64, 1));
        entry.Append(storage);
        var answer = LlvmConstantInt.Get(i64, 42);
        entry.Append(new LlvmStoreInstruction(answer, storage));
        var load = new LlvmLoadInstruction(i64, storage);
        entry.Append(load);
        entry.Append(new LlvmReturnInstruction(context, load));
        var observations = new List<CompilationObservation>();
        var trace = new CompilationTrace(observations.Add, includeOptimizerPasses: true);
        var result = LlvmSroa.Run(function, new(function), trace: trace);
        var metrics = observations.Single(item => item.Name == "optimizer.pass.llvm-sroa").Metrics!;
        Program.Require(result.Promoted && ReferenceEquals(((LlvmReturnInstruction)entry.GetTerminator()).ReturnValue, answer) &&
            metrics.GetValueOrDefault("sroa.direct_promotion.accepted") == (reinterpret ? 0UL : 1UL) &&
            metrics.GetValueOrDefault("sroa.direct_promotion.requires_slice_analysis") == (reinterpret ? 1UL : 0UL),
            "Same-width access through a different allocated type must take the ordinary slice path, while exact types promote directly.");
    }

    private static void SelfStoredAddressRemainsEscaped()
    {
        var context = new LlvmContext();
        var module = new LlvmModule("sroa-self-store", context);
        var pointer = LlvmPointerType.Get(context);
        var i32 = LlvmType.GetInt32Ty(context);
        var function = LlvmFunction.Create(LlvmFunctionType.Get(pointer), LlvmLinkage.InternalLinkage, "self", module);
        var entry = new LlvmBasicBlock(context, "entry", function);
        var storage = new LlvmAllocaInstruction(pointer, LlvmConstantInt.Get(i32, 1));
        entry.Append(storage);
        entry.Append(new LlvmStoreInstruction(storage, storage));
        var load = new LlvmLoadInstruction(pointer, storage);
        entry.Append(load);
        entry.Append(new LlvmReturnInstruction(context, load));
        var observations = new List<CompilationObservation>();
        var trace = new CompilationTrace(observations.Add, includeOptimizerPasses: true);
        LlvmSroa.Run(function, new(function), trace: trace);
        var metrics = observations.Single(item => item.Name == "optimizer.pass.llvm-sroa").Metrics!;
        Program.Require(storage.Parent is not null && metrics.GetValueOrDefault("sroa.direct_promotion.accepted") == 0 &&
            metrics.GetValueOrDefault("sroa.direct_promotion.requires_slice_analysis") == 1,
            "An alloca storing its own address still escapes even though allocated and accessed pointer types match.");
    }
}
