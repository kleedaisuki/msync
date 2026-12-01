namespace Msync.Cli;

internal sealed partial class LanguageServer
{
    private static List<ProtocolCompletionItem> BuiltinItems(SourceText source, BuiltinCompletionContext context,
        IReadOnlyList<SourceCompletionItem> candidates)
    {
        var range = source.ProtocolRange(context.Start, context.Length);
        List<ProtocolCompletionItem> items = new(candidates.Count);
        foreach (var candidate in candidates)
        {
            int kind = context.Kind == BuiltinCompletionKind.Root ? 9 : candidate.IsDirectory ? 19
                : context.Kind is BuiltinCompletionKind.SearchPath or BuiltinCompletionKind.SourceFile ? 17 : 6;
            int newline = candidate.Detail.IndexOf('\n');
            items.Add(new(candidate.Label, kind, new(range, candidate.Replacement),
                newline < 0 ? candidate.Detail : candidate.Detail[..newline], ProtocolDocumentation.Markdown(candidate.Detail),
                candidate.FilterText ?? candidate.Label));
        }
        return items;
    }
}
