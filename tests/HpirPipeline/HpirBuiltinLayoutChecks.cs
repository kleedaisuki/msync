using System.Reflection;
using Msync.Compiler;
using Msync.Compiler.Semantics;
using Msync.Core;
using Msync.Core.Hpir;
using Msync.Core.Llvm;
using Msync.Core.Native;
using Msync.Hir;
using Msync.Runtime;
using Msync.Runtime.Hpir;

internal static class HpirBuiltinLayoutChecks
{
    internal static void Run()
    {
        var (module, _) = Lower("0");
        var metadata = new LlvmNativeMetadata(module);
        var fields = new NativeCodeField[] { new("value", metadata.RuntimeType(TypeRef.Number)) };
        int ordinary = metadata.AddLayout(fields);
        int builtin = metadata.AddBuiltinLayout(fields);
        if (ordinary == builtin || metadata.AddLayout(fields) != ordinary || metadata.AddBuiltinLayout(fields) != builtin)
            throw new Exception("User and fixed native layout domains were not independently interned");
        var fork = (LlvmNativeMetadata)typeof(LlvmNativeMetadata).GetMethod("Fork", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(metadata, [module])!;
        if (fork.AddLayout(fields) != ordinary || fork.AddBuiltinLayout(fields) != builtin)
            throw new Exception("Metadata fork lost either interning domain");
        if (!metadata.Layouts[ordinary].Fields.SequenceEqual(metadata.Layouts[builtin].Fields))
            throw new Exception("Domain separation changed declared geometry");
        List<CompilationObservation> records = [];
        var trace = new CompilationTrace(records.Add, true);
        trace.Run("layout-test", metadata, value => { _ = value.AddBuiltinLayout(fields, trace); _ = value.AddBuiltinLayout([new("fresh", fields[0].Type)], trace); });
        var observed = records.Single(record => record.Name == "layout-test").Metrics!;
        if (observed["layout.builtin.cache_hits"] != 1 || observed["layout.builtin.cache_misses"] != 1 || observed["layout.builtin.lookups"] != 2)
            throw new Exception("Builtin layout domain/cache work was not attributed");
        Console.WriteLine("PASS independent user/native ids, repeated hits, exact fields, fork identities and cache telemetry");

        var (_, regex) = Lower("let found? = $std::regex::find(\"a😀bc\", \"(?<part>b)\"); if found is null { 0 } else { found::index }");
        var ids = Internal<(int Match, int Group)?>(regex, "RegexFindLayouts")!.Value;
        Check(regex, ids.Match, [0UL, 8UL, 16UL, 24UL], HpirRegexResultImports.MatchBytes);
        Check(regex, ids.Group, [0UL, 8UL, 16UL, 24UL, 32UL], HpirRegexResultImports.GroupBytes);
        Console.WriteLine("PASS real regex.find Match32/Group40 byte geometry");
        var (_, enumeration) = Lower("let rows = $std::ranges::enumerate([\"a\", \"b\"]); for row in rows { $std::io::println(row::value); };");
        var enumerated = Internal<IReadOnlyDictionary<TypeKind, int>>(enumeration, "EnumeratedLayouts");
        Check(enumeration, enumerated[TypeKind.String], [0UL, 8UL], 16);
        Console.WriteLine("PASS real enumerate String record16 byte geometry");

        Run("let found? = $std::regex::find(\"a😀bc\", \"(?<part>b)\"); if found is not null { $std::io::println(found::index as String); };", "2\n");
        Run("let rows = $std::ranges::enumerate([\"a\", \"b\"]); for row in rows { $std::io::println(row::index as String); $std::io::println(row::value); };", "0\na\n1\nb\n");
        Console.WriteLine("PASS real regex.find/enumerate pipeline, wire8 roundtrip and exact runtime output");
    }

    static T Internal<T>(object source, string name) => (T)source.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(source)!;
    static void Check(LlvmHirLoweringResult graph, int id, ulong[] offsets, ulong bytes)
    {
        var structures = Internal<IReadOnlyDictionary<int, LlvmStructType>>(graph, "PhysicalStructs");
        var type = structures[id];
        var layout = graph.Module.DataLayout.GetStructLayout(type);
        if (graph.Module.DataLayout.GetTypeAllocSize(type).GetFixedValue() != bytes
            || offsets.Where((offset, index) => layout.GetElementOffset((uint)index).GetFixedValue() != offset).Any())
            throw new Exception("Fixed native record byte geometry changed");
        if (!Internal<IReadOnlySet<int>>(graph, "BuiltinRecordLayouts").Contains(id)) throw new Exception("Native record escaped its domain");
    }
    static (HirModule Module, LlvmHirLoweringResult Graph) Lower(string source)
    {
        var workspace = new HirBuilder();
        BoundProgram bound = Compiler.Bind(new SourceBinder(workspace, isSession: true), source, "<layout-domain>", null, null);
        var analyzer = new SemanticAnalyzer(bound);
        HirModule module = Compiler.Analyze(analyzer, null, null);
        return (module, new LlvmHirLoweringSession().LowerPhysical(module, bound.SessionShadows, null));
    }

    static void Run(string source, string expected)
    {
        var portable = Compiler.LowerHpir(Compiler.Analyze(source, "<builtin-abi>"), 2);
        using var wire = new MemoryStream();
        HpirArtifact.WriteProduced(HpirBinding.Prepare(portable, new(Environment.CurrentDirectory, Environment.CurrentDirectory)), wire);
        wire.Position = 0;
        var program = HpirArtifact.ReadTrusted(wire);
        using var output = new StringWriter { NewLine = "\n" };
        _ = HpirExecutor.Run(program, new ExecutionOptions(Output: output));
        if (output.ToString() != expected) throw new Exception("Fixed native layout output changed: " + output);
    }
}
