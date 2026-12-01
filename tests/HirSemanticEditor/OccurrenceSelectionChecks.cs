using System.Reflection;
using Msync.Compiler;
using Msync.Compiler.Syntax;

internal static class OccurrenceSelectionChecks
{
    internal static void Run(Action<bool, string> require)
    {
        string[] sources =
        [
            "let value = 7; value;",
            "fn identity(value) { value }; let number = identity(7); let text = identity(\"Klee\"); text;",
            "object Named { item: 7 }; let record = object { text: \"Klee\" }; record::text; Named::item;",
            "concept Product { first?: typename First, second?: typename Second, copy: fn(value: First) -> First, };",
            "fn unfinished(argument) { let local = object { item: 7 }; local::",
            "let kept = 7; let broken: Missing = true; kept;",
            "# astral 😀\r\nlet name = \"a😀\r\nb\";\rlet number = 42;\r\nname;",
            "let ready = $std::bool::both(true, false); ready;",
            "object Project { root: ./source, new: fn() { object { root: ./source } }, copy: fn(file: Path, destination: Path) { file -> destination } }; let make = Project::new; let instance = make(); let choose = Project::copy; choose(instance::root, ./destination);"
        ];
        foreach (string source in sources)
            Check(EditorCompiler.Analyze(source, "occurrence-selection.msync"), source.Length, require);

        CheckSynthetic([new(2, 5), new(0, 5), new(3, 5)], 9, require);
        CheckSynthetic([new(0, 10), new(4, 2), new(5, 1)], 12, require);
        CheckSynthetic([new(0, 2), new(2, 2), new(6, 0)], 8, require);

        const string overwritten = "let value = 7; value;";
        EditorAnalysis semantic = EditorCompiler.Analyze(overwritten, "occurrence-override.msync");
        ReplaceSyntax(semantic, [new(new(4, 5), "String", "lexical-only", "must be overridden")]);
        require(semantic.OccurrenceAt(5)?.Signature != "lexical-only", "Semantic occurrence replaces an equal-span lexical entry");
        Check(semantic, overwritten.Length, require);
    }

    private static void CheckSynthetic(SourceSpan[] spans, int length, Action<bool, string> require)
    {
        EditorAnalysis analysis = EditorCompiler.Analyze("", "synthetic-occurrences.msync");
        ReplaceSyntax(analysis, spans.Select((span, index) => new SemanticOccurrence(span, "Number", $"entry-{index}", "synthetic")).ToArray());
        Check(analysis, length, require);
    }

    private static void ReplaceSyntax(EditorAnalysis analysis, SemanticOccurrence[] occurrences)
    {
        object deferred = analysis.Occurrences;
        FieldInfo field = deferred.GetType().GetField("syntax", BindingFlags.Instance | BindingFlags.NonPublic)!;
        object syntax = field.GetValue(deferred)!;
        syntax.GetType().GetProperty("Occurrences")!.SetValue(syntax, occurrences);
    }

    private static void Check(EditorAnalysis analysis, int length, Action<bool, string> require)
    {
        SemanticOccurrence[] all = analysis.Occurrences.ToArray();
        for (int offset = -1; offset <= length + 1; ++offset)
        {
            SemanticOccurrence? expected = all.Where(item => item.Span.Start <= offset && offset < item.Span.End)
                .OrderBy(item => item.Span.Start).ThenBy(item => item.Span.Length).MinBy(item => item.Span.Length);
            SemanticOccurrence? actual = analysis.OccurrenceAt(offset);
            require(Same(expected, actual), $"Direct occurrence agrees with full projection at UTF-16 offset {offset}");
        }
    }

    private static bool Same(SemanticOccurrence? expected, SemanticOccurrence? actual)
    {
        if (expected is null || actual is null) return expected == actual;
        return expected.Span == actual.Span && expected.Type == actual.Type
            && expected.Signature == actual.Signature && expected.Description == actual.Description
            && expected.SemanticRole == actual.SemanticRole && expected.KnownText == actual.KnownText
            && expected.KnownPath?.ToString() == actual.KnownPath?.ToString()
            && expected.Endpoint?.ToString() == actual.Endpoint?.ToString()
            && (expected.Members ?? []).Select(member => (member.Name, member.Type, member.Signature, member.Description, member.SemanticRole))
                .SequenceEqual((actual.Members ?? []).Select(member => (member.Name, member.Type, member.Signature, member.Description, member.SemanticRole)));
    }
}
