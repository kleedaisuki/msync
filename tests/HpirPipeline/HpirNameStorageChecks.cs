using Msync.Core.Llvm;

internal static class HpirNameStorageChecks
{
    internal static int Run()
    {
        LlvmContext context = new();
        LlvmModule module = new("names", context);
        var integer = LlvmType.GetInt64Ty(context);
        var signature = LlvmFunctionType.Get(integer, []);
        var first = LlvmFunction.Create(signature, LlvmLinkage.InternalLinkage, "value", module);
        var second = LlvmFunction.Create(signature, LlvmLinkage.InternalLinkage, "value", module);
        Require(first.Name == "value" && second.Name == "value.1", "Global collision spelling changed.");
        Require(ReferenceEquals(module.GetFunction("value"u8), first), "Raw-byte lookup lost its owner.");
        byte[] raw = [0xc0];
        first.SetName(raw);
        raw[0] = 0xc1;
        second.SetName(raw);
        Require(first.Name == second.Name && !first.NameBytes.Span.SequenceEqual(second.NameBytes.Span),
            "Invalid UTF-8 byte-distinct names must retain their common replacement spelling without aliasing.");
        Require(ReferenceEquals(module.GetFunction(new byte[] { 0xc0 }), first)
            && ReferenceEquals(module.GetFunction(new byte[] { 0xc1 }), second), "Symbol keys must own their original bytes.");
        var firstText = first.Name;
        Require(ReferenceEquals(firstText, first.Name), "A decoded name should be retained by its immutable entry.");
        second.TakeName(first);
        Require(!first.HasName && second.Name == firstText
            && ReferenceEquals(module.GetFunction(new byte[] { 0xc0 }), second), "Taking a name must transfer the cached entry and table owner.");
        second.SetName("renamed");
        Require(second.Name == "renamed" && module.GetFunction(new byte[] { 0xc0 }) is null,
            "Renaming must replace the cached text and remove the old byte key.");

        LlvmModule nvptx = new("ptx", context) { TargetTriple = new("nvptx64-nvidia-cuda") };
        _ = LlvmFunction.Create(signature, LlvmLinkage.InternalLinkage, "kernel", nvptx);
        var duplicate = LlvmFunction.Create(signature, LlvmLinkage.InternalLinkage, "kernel", nvptx);
        Require(duplicate.Name == "kernel1", "NVPTX's no-dot suffix changed.");

        context.NonGlobalValueMaxNameSize = 2;
        var left = LlvmFunction.Create(signature, LlvmLinkage.InternalLinkage, "left", module);
        var right = LlvmFunction.Create(signature, LlvmLinkage.InternalLinkage, "right", module);
        var leftBlock = new LlvmBasicBlock(context, "", left);
        var rightBlock = new LlvmBasicBlock(context, "", right);
        var one = LlvmConstantInt.Get(integer, 1);
        var a = new LlvmBinaryOperator(LlvmOpcode.Add, one, one);
        var b = new LlvmBinaryOperator(LlvmOpcode.Add, one, one);
        leftBlock.Append(a); leftBlock.Append(b);
        a.SetName(new byte[] { 0xe7, 0x8c, 0xab });
        b.SetName(new byte[] { 0xe7, 0x8c, 0xab });
        Require(a.NameBytes.Span.SequenceEqual(new byte[] { 0xe7, 0x8c })
            && b.NameBytes.Span.SequenceEqual(new byte[] { 0xe7, (byte)'2' }),
            "Byte truncation must retain skipped uniqueness counters, even across a UTF-8 boundary.");
        var occupant = new LlvmBinaryOperator(LlvmOpcode.Add, one, one);
        rightBlock.Append(occupant);
        occupant.SetName(a.NameBytes.Span);
        _ = a.Name;
        a.RemoveFromParent();
        rightBlock.Append(a);
        Require(a.NameBytes.Span.SequenceEqual(new byte[] { 0xe7, (byte)'2' }),
            "Reinsertion into another function must resolve collisions and replace cached spelling.");
        Require(ReferenceEquals(right.ValueSymbolTable!.Lookup(a.NameBytes.Span), a), "Reinserted byte key lost its value.");

        var longName = new string('x', 2048);
        var wide = LlvmFunction.Create(signature, LlvmLinkage.InternalLinkage, longName, module);
        var wideDuplicate = LlvmFunction.Create(signature, LlvmLinkage.InternalLinkage, longName, module);
        Require(wide.Name == longName && wideDuplicate.Name == longName + ".2", "Long-name heap scratch changed uniqueness spelling.");
        CheckTelemetry();
        return 13;
    }

    private static void CheckTelemetry()
    {
        List<Msync.Core.CompilationObservation> observations = [];
        var trace = new Msync.Core.CompilationTrace(observations.Add, includeOptimizerPasses: true);
        var graph = Msync.Hir.LlvmHirLowerer.Lower(Msync.Compiler.Compiler.Analyze("fn add(value: Number) { value + 1 }; add(2)", "name-owner.msync"), trace);
        var counts = observations.SelectMany(row => row.Metrics ?? new Dictionary<string, ulong>())
            .Where(item => item.Key.StartsWith("llvm.names.", StringComparison.Ordinal))
            .GroupBy(item => item.Key).ToDictionary(group => group.Key, group => group.Aggregate(0UL, (sum, item) => sum + item.Value));
        Require(counts.GetValueOrDefault("llvm.names.created") > 1, "Name creation counts must accumulate in the owning lowering phase.");
        trace.Run("after.names", graph, static graph => { _ = graph.Entry.Name; _ = graph.Entry.Name; });
        Require(observations.Last().Metrics?.Keys.All(key => !key.StartsWith("llvm.names.", StringComparison.Ordinal)) != false,
            "A completed lowering must release its context-local observer.");
    }

    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
}
