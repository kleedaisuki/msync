using Msync.Compiler;

namespace Msync.Cli;

internal static class CompletionLiterals
{
    internal static EditorLexeme[] From(IReadOnlyList<EditorLexeme> lexemes)
    {
        List<EditorLexeme>? literals = null;
        foreach (EditorLexeme lexeme in lexemes)
            if (lexeme.Kind is EditorLexemeKind.String or EditorLexemeKind.Regex or EditorLexemeKind.Comment)
                (literals ??= []).Add(lexeme);
        return literals?.ToArray() ?? [];
    }

    internal static bool Contains(EditorLexeme[] literals, int offset)
    {
        int lower = FirstAtOrAfter(literals, offset);
        if (lower == 0) return false;
        EditorLexeme candidate = literals[lower - 1];
        return offset < candidate.Span.End || offset == candidate.Span.End
            && (!candidate.Complete || candidate.Kind == EditorLexemeKind.Comment);
    }

    internal static int ScanStart(string text, int caret, EditorLexeme[] literals, out int firstLiteral)
    {
        int end = caret;
        while (true)
        {
            int newline = text.AsSpan(0, end).LastIndexOfAny('\r', '\n');
            if (newline < 0)
            {
                firstLiteral = 0;
                return 0;
            }
            firstLiteral = FirstAtOrAfter(literals, newline);
            if (firstLiteral == 0 || literals[firstLiteral - 1].Span.End <= newline) return newline + 1;
            // A literal shields its internal newlines. Start at the nearest
            // real boundary before its opener to preserve path context.
            end = literals[firstLiteral - 1].Span.Start;
        }
    }

    private static int FirstAtOrAfter(EditorLexeme[] literals, int offset)
    {
        int lower = 0, upper = literals.Length;
        while (lower < upper)
        {
            int middle = lower + (upper - lower) / 2;
            if (literals[middle].Span.Start < offset) lower = middle + 1;
            else upper = middle;
        }
        return lower;
    }
}
