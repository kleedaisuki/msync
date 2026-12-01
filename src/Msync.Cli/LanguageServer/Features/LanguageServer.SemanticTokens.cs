using System.Buffers;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Msync.Compiler;

namespace Msync.Cli;

internal sealed partial class LanguageServer
{
    private static readonly SearchValues<char> IdentifierChars =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_");

    private static bool SupportsSemanticTokenDelta(JsonElement capabilities) =>
        capabilities.ValueKind == JsonValueKind.Object
        && capabilities.TryGetProperty("textDocument", out var text) && text.ValueKind == JsonValueKind.Object
        && text.TryGetProperty("semanticTokens", out var tokens) && tokens.ValueKind == JsonValueKind.Object
        && tokens.TryGetProperty("requests", out var requests) && requests.ValueKind == JsonValueKind.Object
        && requests.TryGetProperty("full", out var full) && full.ValueKind == JsonValueKind.Object
        && full.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.True;

    private static string TokenResultId(EditorDocument document) => document.Generation.ToString(CultureInfo.InvariantCulture);

    private JsonObject SemanticTokens(EditorDocument document, string uri, string? requestParent,
        string? previousResultId = null)
    {
        using var trace = observation?.BeginSemanticTokens(requestParent, uri, document);
        try
        {
            JsonObject result = BuildSemanticTokens(document, previousResultId, trace);
            trace?.Complete();
            return result;
        }
        catch (Exception error) { trace?.Fail(error); throw; }
    }

    private JsonObject BuildSemanticTokens(EditorDocument document, string? previousResultId, TelemetrySpan? trace)
    {
        trace?.SetAttribute("semantic_tokens.projection", document.SemanticTokenValues is null && document.SemanticTokenData is null
            ? "build" : "reuse");
        if (!semanticDeltaSupported || document.Generation == 0)
            return new JsonObject { ["data"] = FullTokenData(document, trace).Response() };
        string resultId = TokenResultId(document);
        if (document.SemanticTokenValues is not null && previousResultId == resultId)
            return new() { ["resultId"] = resultId, ["edits"] = new JsonArray() };
        int[] values = document.SemanticTokenValues ??= EncodeSemanticTokens(document, trace);
        if (document.PreviousSemanticTokens is { } previous && previous.ResultId == previousResultId
            && TokenDelta(previous.Values, values, trace) is { } edits)
            return new() { ["resultId"] = resultId, ["edits"] = edits };
        return new() { ["resultId"] = resultId, ["data"] = FullTokenData(document, trace).Response() };
    }

    private static ProtocolTokenData FullTokenData(EditorDocument document, TelemetrySpan? trace)
    {
        bool reused = document.SemanticTokenData is not null;
        var data = document.SemanticTokenData ??= new(document.SemanticTokenValues ?? EncodeSemanticTokens(document, trace));
        trace?.SetAttribute("semantic_tokens.encoding", reused ? "reuse" : "build");
        trace?.SetMetric("semantic_tokens.encoded_bytes", data.Length);
        return data;
    }

    private static JsonArray? TokenDelta(ReadOnlySpan<int> previous, ReadOnlySpan<int> current, TelemetrySpan? trace)
    {
        int start = previous.CommonPrefixLength(current);
        var oldTail = previous[start..];
        var newTail = current[start..];
        int unchanged = 0;
        int limit = Math.Min(oldTail.Length, newTail.Length);
        while (unchanged < limit && oldTail[^(unchanged + 1)] == newTail[^(unchanged + 1)]) unchanged++;
        int removed = oldTail.Length - unchanged;
        int inserted = newTail.Length - unchanged;
        trace?.SetMetric("semantic_tokens.delta_removed", removed);
        trace?.SetMetric("semantic_tokens.delta_inserted", inserted);
        if (removed == 0 && inserted == 0) return [];
        // A delta edit has extra JSON fields. Send a full result when it
        // would avoid very little data, especially for short documents.
        if (current.Length - inserted < 16) return null;
        var edit = new JsonObject { ["start"] = start, ["deleteCount"] = removed };
        if (inserted != 0)
        {
            var data = new ProtocolTokenData(newTail[..inserted].ToArray());
            trace?.SetMetric("semantic_tokens.encoded_bytes", data.Length);
            edit["data"] = data.Response();
        }
        return new(edit);
    }

    private static int[] EncodeSemanticTokens(EditorDocument document, TelemetrySpan? trace)
    {
        SourceText source = document.Source;
        string text = source.Text;
        Dictionary<int, EditorTokenRole> inferred = [];
        foreach (var role in document.Analysis?.TokenRoles() ?? [])
            if (!inferred.TryGetValue(role.Span.Start, out var previous) || role.Span.Length < previous.Span.Length)
                inferred[role.Span.Start] = role;
        List<int> data = [];
        int line = 0, previousLine = 0, previousColumn = 0, wholeIdentifiers = 0, compoundLexemes = 0;
        foreach (EditorLexeme lexeme in document.TokenLexemes(trace))
        {
            int start = lexeme.Span.Start, length = lexeme.Span.Length;
            ReadOnlySpan<char> part = text.AsSpan(start, length);
            if (lexeme.Kind == EditorLexemeKind.Delimiter) continue;
            if (lexeme.Kind == EditorLexemeKind.Regex) AddToken(start, length, 11);
            else if (lexeme.Kind == EditorLexemeKind.Number) AddToken(start, length, 12);
            else if (lexeme.Kind == EditorLexemeKind.String) AddToken(start, length, 4);
            else if (lexeme.Kind == EditorLexemeKind.Comment) AddToken(start, length, 5);
            else if (part.IndexOf("://", StringComparison.Ordinal) is >= 0 and var separator)
            {
                AddToken(start, separator, 6);
                AddToken(start + separator, 3, 8);
                AddToken(start + separator + 3, length - separator - 3, 7);
            }
            else if (lexeme.Kind == EditorLexemeKind.Atom && (char.IsAsciiLetter(part[0]) || part[0] == '_')
                && !part.ContainsAnyExcept(IdentifierChars))
            {
                AddLexical(start, length);
                wholeIdentifiers++;
            }
            else
            {
                compoundLexemes++;
                foreach (ValueMatch match in TokenParts().EnumerateMatches(part))
                    AddLexical(start + match.Index, match.Length);
            }
        }
        trace?.SetMetric("semantic_tokens.roles", inferred.Count);
        trace?.SetMetric("semantic_tokens.tokens", data.Count / 5);
        trace?.SetMetric("semantic_tokens.whole_identifiers", wholeIdentifiers);
        trace?.SetMetric("semantic_tokens.compound_lexemes", compoundLexemes);
        return data.ToArray();

        void AddLexical(int index, int length)
        {
            ReadOnlySpan<char> token = text.AsSpan(index, length);
            bool keyword = IsKeyword(token);
            int type = token.SequenceEqual("?") || ControlFlow(token) ? 10
                : "?:-=!/$|@+*%<>".AsSpan().Contains(token[0]) ? 8
                : keyword ? char.IsUpper(token[0]) ? 3 : 0
                : index > 0 && text[index - 1] == '$' ? 9 : 2;
            if (!keyword)
            {
                if ((inferred.TryGetValue(index, out var semantic)
                    || index > 0 && text[index - 1] == '$'
                        && inferred.TryGetValue(index - 1, out semantic))
                    && semantic.Span.End == index + length)
                    type = semantic.Role switch { "function" => 1, "type" => 3, _ => 2 };
            }
            AddToken(index, length, type);
        }

        void AddToken(int offset, int length, int type)
        {
            int end = offset + length;
            while (offset < end)
            {
                int relative = text.AsSpan(offset, end - offset).IndexOfAny('\r', '\n');
                int newline = relative < 0 ? -1 : offset + relative;
                int tokenEnd = newline < 0 ? end : newline;
                if (tokenEnd > offset)
                {
                    int column = source.ColumnAt(offset, ref line);
                    data.Add(line - previousLine); data.Add(line == previousLine ? column - previousColumn : column);
                    data.Add(tokenEnd - offset); data.Add(type); data.Add(0);
                    previousLine = line; previousColumn = column;
                }
                offset = newline < 0 ? end : newline + (text[newline] == '\r' && newline + 1 < end && text[newline + 1] == '\n' ? 2 : 1);
            }
        }
    }

    private static bool ControlFlow(ReadOnlySpan<char> token) => token.SequenceEqual("if") || token.SequenceEqual("else")
        || token.SequenceEqual("match") || token.SequenceEqual("for") || token.SequenceEqual("in")
        || token.SequenceEqual("return") || token.SequenceEqual("break") || token.SequenceEqual("continue") || token.SequenceEqual("loop")
        || token.SequenceEqual("release") || token.SequenceEqual("acquire") || token.SequenceEqual("acqrel");

    private static bool IsKeyword(ReadOnlySpan<char> token)
    {
        if (token.SequenceEqual("type")) return true;
        foreach (string keyword in Keywords)
            if (token.SequenceEqual(keyword)) return true;
        return false;
    }

    [GeneratedRegex(@"[\p{L}_][\p{L}\p{N}_]*|::|->|=>|==|!=|\*\*|[?=/$|@+*%<>-]", RegexOptions.CultureInvariant)]
    private static partial Regex TokenParts();
}
