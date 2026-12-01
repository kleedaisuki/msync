using Msync.Compiler.Semantics;
using Msync.Compiler.Syntax;
using Msync.Core;
using Msync.Hir;
using SourceSpan = Msync.Compiler.Syntax.SourceSpan;

namespace Msync.Compiler;

internal sealed class EditorPrefixChanged : Exception;

// One stable lexical cut, not an unbounded history of edited functions. The
// retained arena is owned by the document's analysis worker. Every trial suffix
// is transactional, and only its immutable editor projection can escape.
internal sealed class EditorPrefix(string text, int statementCount, BoundProgram bound,
    SemanticContext facts, SemanticInstanceCache instances, EditorAnalysis projection)
{
    internal sealed record Seed(BoundProgram Bound, SemanticContext Facts, SemanticInstanceCache Instances);

    internal static Seed? Capture(BoundProgram bound, SemanticAnalyzer analyzer,
        SemanticInstanceCache instances, CompilationTrace? trace) => trace?.Detail is not { } detail
            ? CaptureCore(bound, analyzer, instances, null)
            : detail.MeasureDetailed("editor.prefix.capture", (bound, analyzer, instances, detail),
                static state => CaptureCore(state.bound, state.analyzer, state.instances, state.detail));

    private static Seed? CaptureCore(BoundProgram bound, SemanticAnalyzer analyzer,
        SemanticInstanceCache instances, CompilationTrace? trace)
    {
        SemanticContext final = analyzer.FinalState;
        string? rejected = bound.Diagnostics.Count != 0 ? "diagnostic"
            : bound.WrittenLocations.Count != 0 ? "written_location"
            : bound.StandardLocations.Count != 0 ? "standard_dependency"
            : bound.NextSingleton != 0 ? "singleton"
            : analyzer.InspectedInvocationGraph ? "invocation_graph"
            : final.Returns.Count != 0 ? "return"
            : final.CellWrites.Count != 0 || final.FieldWrites.Count != 0 || final.IndexedWrites.Count != 0 ? "write"
            : bound.Hir.Types[bound.Hir.Functions[bound.Entry.Value].Result.Value].RuntimeType.Kind == TypeKind.Never ? "never" : null;
        if (rejected is not null)
        {
            trace?.Metric("prefix.seed.rejected." + rejected, 1);
            return null;
        }
        SemanticContext facts = final.QueryFork();
        facts.DetachFacts();
        trace?.Metric("prefix.seed.retained", 1);
        trace?.Metric("prefix.seed.templates", bound.Templates.Count);
        trace?.Metric("prefix.seed.hir_nodes", bound.Hir.Nodes.Count);
        trace?.Metric("prefix.seed.locations", bound.Hir.Locations.Count);
        return new(bound, facts, instances);
    }

    internal static bool Independent(Document document)
    {
        return document.Statements.All(IndependentNode);

        static bool IndependentNode(Node node) => node switch
        {
            AssignmentExpr or GlobalStatement or NativeDeclaration or ScopeDeclaration
                or ScopeExpr { Name: not null } or UnaryExpr { Operator: "$", Operand: NameExpr { Name: "std" } } => false,
            _ => SyntaxTraversal.Children(node).All(IndependentNode)
        };
    }

    internal static EditorPrefix? Create(string previous, EditorParseResult old, string source,
        EditorParseResult parsed, string sourceName, CancellationToken cancellationToken, CompilationTrace? trace = null,
        Seed? seed = null, EditorAnalysis? projection = null)
    {
        if (old.Error is not null || !Independent(parsed.Document)) return null;
        int matching = 0;
        while (matching < old.Document.Statements.Count && matching < parsed.Document.Statements.Count)
        {
            SourceSpan span = old.Document.Statements[matching].Span;
            if (span != parsed.Document.Statements[matching].Span
                || !previous.AsSpan(span.Start, span.Length).SequenceEqual(source.AsSpan(span.Start, span.Length))) break;
            matching++;
        }
        if (matching == 0 || matching == parsed.Document.Statements.Count) return null;
        int end = parsed.Document.Statements[matching - 1].Span.End;
        if (parsed.Error is { } error && error.Span.Start < end) return null;
        if (source[end - 1] is not (';' or '}')) return null;
        string prefixText = source[..end];
        // Inter-statement comments and trivia can affect declaration help.
        if (!previous.AsSpan().StartsWith(prefixText, StringComparison.Ordinal)) return null;
        trace?.Metric("prefix.statements", matching);
        if (seed is not null && projection is not null && matching == old.Document.Statements.Count)
        {
            // The analyzed document differs from this cut only in trailing trivia.
            // Join delegates every position at or after the cut to the new suffix.
            trace?.Metric("prefix.reused_revision", 1);
            return new(prefixText, matching, seed.Bound, seed.Facts, seed.Instances, projection);
        }
        trace?.Metric("prefix.rebuilt_revision", 1);
        var prefix = Slice(parsed, 0, matching, 0, end, keepError: false);
        var bound = Compiler.Bind(new SourceBinder(observations: true, editorMode: true, cancellationToken: cancellationToken),
            prefixText, sourceName, prefix.Document, trace);
        if (bound.Diagnostics.Count != 0 || bound.WrittenLocations.Count != 0
            || bound.StandardLocations.Count != 0 || bound.NextSingleton != 0) return null;
        var observations = new SemanticObservationBuilder(bound, cancellationToken);
        SemanticInstanceCache instances = new();
        var analyzer = new SemanticAnalyzer(bound, observations, instances) { Trace = trace?.Detail };
        try { analyzer.AnalyzeForEditor(); }
        catch (CompileException) { return null; }
        Seed? captured = Capture(bound, analyzer, instances, trace);
        if (captured is null) return null;
        EditorAnalysis prefixProjection = EditorCompiler.ProjectSemantic(prefixText, sourceName, prefix,
            new(observations.Freeze(trace), null));
        return new(prefixText, matching, bound, captured.Facts, instances, prefixProjection);
    }

    internal bool Matches(string source, EditorParseResult parsed) =>
        parsed.Document.Statements.Count > statementCount
        && parsed.Document.Statements[statementCount - 1].Span.End == text.Length
        && source.AsSpan().StartsWith(text, StringComparison.Ordinal)
        && (parsed.Error is null || parsed.Error.Span.Start >= text.Length);

    internal EditorAnalysis? Analyze(string source, EditorParseResult parsed, string sourceName,
        CancellationToken cancellationToken, CompilationTrace? trace = null)
    {
        var suffix = Slice(parsed, statementCount, parsed.Document.Statements.Count - statementCount,
            text.Length, source.Length, keepError: true);
        trace?.Metric("prefix.suffix_statements", suffix.Document.Statements.Count);
        if (!Independent(suffix.Document))
        {
            trace?.Metric("prefix.rejected.dependent_suffix", 1);
            return null;
        }
        using var transaction = bound.Hir.BeginTransaction();
        using var additions = instances.BeginAdditions();
        var appended = Compiler.Bind(new SourceBinder(bound, observations: true, editorMode: true, appendDocument: true,
            cancellationToken: cancellationToken), source, sourceName, suffix.Document, trace);
        if (appended.WrittenLocations.Count != 0 || appended.StandardLocations.Count != 0
            || appended.NextSingleton != 0)
        {
            trace?.Metric("prefix.rejected.bound_dependency", 1);
            return null;
        }
        var observations = new SemanticObservationBuilder(appended, cancellationToken);
        var analyzer = new SemanticAnalyzer(appended, observations, instances,
            reusedEditorTemplates: bound.Templates.Count) { Trace = trace?.Detail };
        SourceDiagnostic? diagnostic = appended.Diagnostics.FirstOrDefault();
        try { analyzer.AnalyzeForEditor(facts); }
        catch (EditorPrefixChanged)
        {
            trace?.Metric("prefix.rejected.new_template_instance", 1);
            return null;
        }
        catch (CompileException error) { diagnostic ??= error.Diagnostic; }
        var analysis = EditorCompiler.ProjectSemantic(source, sourceName, suffix, new(observations.Freeze(trace), diagnostic));
        return EditorAnalysis.Join(projection, analysis, text.Length, sourceName, source);
    }

    private static EditorParseResult Slice(EditorParseResult parsed, int start, int count,
        int from, int to, bool keepError) => new(
        new(parsed.Document.Statements.Skip(start).Take(count).ToArray(), new(from, to - from))
        { EditorError = keepError ? parsed.Error : null },
        keepError ? parsed.Error : null, keepError ? parsed.IncompleteStart : null)
        {
            RegexSpans = parsed.RegexSpans.Where(span => span.Start >= from && span.End <= to).ToArray(),
            Tokens = parsed.Tokens.Where(token => token.Kind == TokenKind.Number
                && token.Span.Start >= from && token.Span.End <= to).ToArray()
        };
}
