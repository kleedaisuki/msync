using Msync.Compiler;

namespace Msync.Cli;

internal sealed record EditorDocument(SourceText Source, int Version, long Generation)
{
    private EditorLexeme[]? literals;
    public EditorAnalysis? Analysis { get; set; }
    public EditorAnalysisSession? AnalysisSession { get; init; }
    public SemanticTokenSnapshot? PreviousSemanticTokens { get; init; }
    public int[]? SemanticTokenValues { get; set; }
    public ProtocolTokenData? SemanticTokenData { get; set; }
    public EditorDocument(string text, int version, long generation) : this(new SourceText(text), version, generation) { }

    internal IReadOnlyList<EditorLexeme> TokenLexemes(TelemetrySpan? trace)
    {
        var parsed = Analysis?.Lexemes;
        var result = parsed ?? EditorLexemes.Scan(Source.Text);
        trace?.SetAttribute("lexical.source", parsed is null ? "scan" : "revision");
        trace?.SetMetric("lexical.lexemes", result.Count);
        return result;
    }

    internal EditorLexeme[] LiteralLexemes(TelemetrySpan? trace)
    {
        var indexed = Volatile.Read(ref literals);
        trace?.SetAttribute("lexical.literal_index", indexed is null ? "build" : "reuse");
        if (indexed is null)
        {
            var built = CompletionLiterals.From(TokenLexemes(trace));
            indexed = Interlocked.CompareExchange(ref literals, built, null) ?? built;
        }
        trace?.SetMetric("lexical.literals", indexed.Length);
        return indexed;
    }
}

internal sealed record SemanticTokenSnapshot(string ResultId, int[] Values);
