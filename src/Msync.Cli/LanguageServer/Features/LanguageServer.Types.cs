using Msync.Compiler;
using Msync.Compiler.Syntax;

namespace Msync.Cli;

internal sealed partial class LanguageServer
{
    private static List<ProtocolCompletionItem> TypeCompletions(SourceText source, int offset, EditorContext? context)
    {
        var selected = TypeCompletion.Find(source.Text, offset);
        SourceSpan span = selected.Span;
        var range = source.ProtocolRange(span.Start, span.Length);
        List<ProtocolCompletionItem> items = [];
        foreach (var candidate in TypeCompletion.Candidates(selected, context))
            items.Add(new(candidate.Name, candidate.SemanticRole == "keyword" ? 14 : 7,
                new(range, candidate.Name), candidate.Signature, ProtocolDocumentation.Markdown(candidate.Description)));
        return items;
    }
}
