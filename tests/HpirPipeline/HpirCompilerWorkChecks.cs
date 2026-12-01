using Msync.Compiler;
using Msync.Core;
using Msync.Core.Hpir;
using Msync.Runtime.Hpir;

internal static class HpirCompilerWorkChecks
{
    internal static void Run()
    {
        Check("captured-alias", """
            let root = object { n: 4 };
            let alias = root;
            fn bump(step: Number) -> Number { alias::n = alias::n + step; root::n };
            bump(3) * 10 + root::n
            """, 77, requireWork: true);
        Check("call-and-field", """
            fn ten(value: Number) -> Number { value * 10 };
            let item = object { n: 2 };
            let alias = item;
            alias::n = 7;
            ten(item::n) + 1
            """, 71);
        Check("branch-owner", """
            fn choose(flag: Bool) { if flag { object { n: 4 } } else { object { n: 8 } } };
            let first = choose(true);
            let second = first;
            second::n = 9;
            first::n
            """, 9);
        Console.WriteLine("PASS compiler work preserves captured aliases, calls and branch owners through portable and bound HPIR");
    }

    private static void Check(string name, string source, double expected, bool requireWork = false)
    {
        List<CompilationObservation> observations = [];
        var trace = new CompilationTrace(observations.Add, includeOptimizerPasses: true);
        var analysis = Compiler.Analyze(source, name + ".msync", trace);
        HpirProgram portable = Cycle(Compiler.LowerHpir(analysis, 2, trace));
        HpirProgram linked = HpirBinding.Prepare(portable,
            new(Environment.CurrentDirectory, Environment.CurrentDirectory));
        foreach (var program in new[] { linked, Cycle(linked) })
        {
            double actual = BitConverter.UInt64BitsToDouble(HpirExecutor.Run(program));
            if (actual != expected) throw new Exception($"{name}: expected {expected}, got {actual}");
        }
        if (requireWork && (!observations.Any(row => row.Metrics?.GetValueOrDefault("gep.index_view") > 0) ||
            !observations.Any(row => row.Metrics?.GetValueOrDefault("simplify.call.argument_view") > 0)))
            throw new Exception($"{name}: missing indexed GEP/call work attribution");
    }

    private static HpirProgram Cycle(HpirProgram program)
    {
        using MemoryStream stream = new();
        HpirArtifact.WriteProduced(program, stream);
        stream.Position = 0;
        return HpirArtifact.ReadTrusted(stream);
    }
}
