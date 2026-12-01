using Msync.Compiler;
using Msync.Core;
using Msync.Runtime;
using Msync.Runtime.Hpir;

internal static class HpirSessionDescriptionChecks
{
    internal static void Run()
    {
        var compiler = new CompilerSession("<session-description>", 2);
        using var execution = new HpirExecutionSession(new(Output: TextWriter.Null));
        Submit("""
            # Original callable documentation.
            fn kept() { 1 };
            let state = object { text: "before" };
            let alias = state;
            null
            """);
        var queued = compiler.CompilePhysical("""
            # Queued callable documentation.
            fn queued() { 2 };
            null
            """);
        var (first, initial) = Describe();
        Require(!first.Any(item => item.Name == "queued") &&
            first.Single(item => item.Name == "kept").Description.Contains("Original callable", StringComparison.Ordinal),
            "A pending compilation must not publish bindings or replace accepted callable documentation.");
        Require(initial.GetValueOrDefault("initializers.nodes.scanned") > 0 &&
            initial.GetValueOrDefault("initializers.nodes.reused") == 0,
            "The initial session description must scan only its accepted structural prefix.");
        _ = execution.Execute(queued);
        compiler.AcceptPhysicalSubmission(execution.ObserveBinding);
        var (accepted, extended) = Describe();
        Require(accepted.Single(item => item.Name == "queued").Description.Contains("Queued callable", StringComparison.Ordinal) &&
            extended.GetValueOrDefault("initializers.nodes.reused") == initial["initializers.nodes"] &&
            extended.GetValueOrDefault("initializers.nodes.scanned") + extended.GetValueOrDefault("initializers.nodes.reused") ==
                extended.GetValueOrDefault("initializers.nodes"),
            "Acceptance must extend the prior prefix exactly once and discover appended template origins.");
        _ = compiler.AnalyzeEditor("fn speculative() { 99 }; speculative()");
        try
        {
            _ = compiler.CompilePhysical("let discarded = object { n: 1 }; discarded::missing");
            throw new InvalidOperationException("Expected a missing member to fail compilation.");
        }
        catch (CompileException error) when (error.Diagnostic.Code == "E0205" && error.SourceName == "<session-description>") { }
        Submit("alias::text = \"after\"; null");
        var (changed, afterFailure) = Describe();
        Require(Text(changed, "state") == "after" && Text(changed, "alias") == "after" &&
            !changed.Any(item => item.Name is "discarded" or "speculative") &&
            afterFailure.GetValueOrDefault("initializers.nodes.reused") == extended["initializers.nodes"],
            "Speculative/editor rollback must not advance the index, and each accepted alias value must remain fresh.");
        var failed = compiler.CompilePhysical("""
            alias::text = "partial";
            let prefix = object { text: "visible" };
            let broken = "not-a-number" as Number;
            let unreachable = 77;
            null
            """);
        try
        {
            _ = execution.Execute(failed);
            throw new InvalidOperationException("Expected a source-attributed conversion failure.");
        }
        catch (MsyncException error) when (error.Span?.Source == "<session-description>")
        {
            compiler.ReconcilePhysicalSubmission(execution.IsInitialized, execution.ObserveBinding);
        }
        var (reconciled, _) = Describe();
        Require(Text(reconciled, "state") == "partial" && Text(reconciled, "alias") == "partial" &&
            Text(reconciled, "prefix") == "visible" && !reconciled.Any(item => item.Name == "unreachable"),
            "Failure reconciliation must publish initialized prefix roots and fresh alias mutations only.");
        Submit("""
            # Replacement callable documentation.
            fn kept() { 3 };
            kept()
            """);
        var (replaced, _) = Describe();
        Require(replaced.Single(item => item.Name == "kept").Description.Contains("Replacement callable", StringComparison.Ordinal),
            "Structural index reuse must not cache a shadowed callable's old presentation.");
        Console.WriteLine("PASS session description structural prefixes, pending acceptance, rollback, mutation/aliases, failure reconciliation and callable shadowing");

        void Submit(string source)
        {
            _ = execution.Execute(compiler.CompilePhysical(source));
            compiler.AcceptPhysicalSubmission(execution.ObserveBinding);
        }

        (IReadOnlyList<SemanticMember>, IReadOnlyDictionary<string, ulong>) Describe()
        {
            List<CompilationObservation> observations = [];
            var trace = new CompilationTrace(observations.Add, true);
            var members = compiler.DescribeBindings(trace);
            _ = compiler.DescribeConcepts(trace);
            return (members, observations.Single(item => item.Name == "compiler.session.describe.values").Metrics!);
        }
    }

    private static string? Text(IReadOnlyList<SemanticMember> members, string name) =>
        members.Single(item => item.Name == name).Members!.Single(item => item.Name == "text").KnownText;

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
