using Msync.Compiler.Semantics;
using Msync.Compiler.Syntax;
using Msync.Core;

namespace Msync.Compiler;

internal sealed record SemanticEditorResult(SemanticObservationView View, SourceDiagnostic? Diagnostic)
{
    internal EditorPrefix.Seed? PrefixSeed { get; init; }
}

internal static class SemanticEditorCompiler
{
    public static SemanticEditorResult Analyze(string source, string sourceName, Document document,
        CancellationToken cancellationToken = default, CompilationTrace? trace = null, bool retainPrefix = false)
    {
        BoundProgram bound = Compiler.Bind(new SourceBinder(observations: true, editorMode: true, cancellationToken: cancellationToken),
            source, sourceName, document, trace);
        SemanticObservationBuilder observations = new(bound, cancellationToken);
        SourceDiagnostic? diagnostic = bound.Diagnostics.FirstOrDefault();
        SemanticInstanceCache? instances = retainPrefix ? new() : null;
        var analyzer = new SemanticAnalyzer(bound, observations, instances) { Trace = trace?.Detail };
        try { analyzer.AnalyzeForEditor(); }
        catch (CompileException error)
        {
            diagnostic ??= error.Diagnostic;
        }
        var view = observations.Freeze(trace);
        EditorPrefix.Seed? seed = null;
        if (retainPrefix)
        {
            if (diagnostic is not null) trace?.Metric("prefix.seed.rejected.diagnostic", 1);
            else if (!EditorPrefix.Independent(document)) trace?.Metric("prefix.seed.rejected.syntax_dependency", 1);
            else seed = EditorPrefix.Capture(bound, analyzer, instances!, trace);
        }
        return new(view, diagnostic) { PrefixSeed = seed };
    }
}
