using System.Text.Json.Nodes;
using Msync.Compiler;
using Msync.Compiler.Syntax;

namespace Msync.Cli;

internal sealed partial class LanguageServer
{
    private static JsonArray NameCompletions(SourceText source, int offset, JsonArray items)
    {
        SourceSpan span = NameSyntax.SpanAt(source.Text, offset);
        var range = source.RangeElement(span.Start, span.Length);
        foreach (var item in items)
            if (item is JsonObject completion && completion["label"] is { } label)
                completion["textEdit"] = new JsonObject { ["range"] = JsonObject.Create(range), ["newText"] = label.GetValue<string>() };
        return items;
    }

    private static JsonArray TypeCompletions(SourceText source, int offset, EditorContext? context)
    {
        var selected = TypeCompletion.Find(source.Text, offset);
        SourceSpan span = selected.Span;
        var range = source.RangeElement(span.Start, span.Length);
        JsonArray items = [];
        foreach (var candidate in TypeCompletion.Candidates(selected, context))
            items.Add((JsonNode)new JsonObject
            {
                ["label"] = candidate.Name,
                ["kind"] = candidate.SemanticRole == "keyword" ? 14 : 7,
                ["detail"] = candidate.Signature,
                ["documentation"] = Documentation(candidate.Description),
                ["textEdit"] = new JsonObject { ["range"] = JsonObject.Create(range), ["newText"] = candidate.Name }
            });
        return items;
    }
}
