using Msync.Compiler;
using Msync.Core;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Msync.Cli;

internal sealed partial class LanguageServer(Func<string, string> format, LanguageServerObservation? observation = null)
{
    private readonly Dictionary<string, EditorDocument> documents = new(StringComparer.Ordinal);
    private readonly JsonRpcTransport transport = new(observation);
    private bool semanticRefreshSupported;
    private bool semanticDeltaSupported;
    private bool semanticRefreshPending;
    private bool semanticRefreshDirty;
    private bool hierarchicalDocumentSymbols;
    private bool completionResolveDocumentation;
    private long serverRequest;
    private static readonly string[] Keywords = ["let", "global", "fn", "object", "concept", "typename", "as", "native", "if", "else", "for", "in", "match", "return", "break", "continue", "loop", "release", "acquire", "acqrel", "null", "true", "false", "is", "not", "and", "or", "exists", "decltype", .. LanguageTypes.Names];

    private JsonNode? Handle(string method, JsonElement p, string? requestParent = null)
    {
        if (method == "initialize")
        {
            InitializeAuthentication(p);
            hierarchicalDocumentSymbols = p.TryGetProperty("capabilities", out var symbolCapabilities)
                && symbolCapabilities.TryGetProperty("textDocument", out var textDocumentCapabilities)
                && textDocumentCapabilities.TryGetProperty("documentSymbol", out var symbolOptions)
                && symbolOptions.TryGetProperty("hierarchicalDocumentSymbolSupport", out var hierarchy)
                && hierarchy.ValueKind == JsonValueKind.True;
            completionResolveDocumentation = ResolvesDocumentation(p);
            semanticRefreshSupported = p.TryGetProperty("capabilities", out var capabilities)
                && capabilities.TryGetProperty("workspace", out var workspace)
                && workspace.TryGetProperty("semanticTokens", out var tokens)
                && tokens.TryGetProperty("refreshSupport", out var refresh) && refresh.ValueKind == JsonValueKind.True;
            semanticDeltaSupported = SupportsSemanticTokenDelta(capabilities);
            JsonNode response = JsonNode.Parse("""
            {"capabilities":{"positionEncoding":"utf-16","textDocumentSync":{"openClose":true,"change":2},"documentFormattingProvider":true,"codeActionProvider":true,"completionProvider":{"resolveProvider":true,"triggerCharacters":[":","$","/","\\","@"]},"hoverProvider":true,"definitionProvider":true,"documentSymbolProvider":true,"semanticTokensProvider":{"legend":{"tokenTypes":["keyword","function","variable","type","string","comment","protocol","endpoint","operator","namespace","controlKeyword","regexp","number"],"tokenModifiers":[]},"full":true}},"serverInfo":{"name":"msync","version":""}}
            """)!;
            response["serverInfo"]!["version"] = ProductVersion.Current;
            if (semanticDeltaSupported)
                response["capabilities"]!["semanticTokensProvider"]!["full"] = new JsonObject { ["delta"] = true };
            return response;
        }
        if (method == "shutdown") return null;
        if (method == "completionItem/resolve") return ResolveCompletion(p, requestParent);
        if (method == "msync/stdlibSource")
        {
            string uri = p.GetProperty("uri").GetString()!;
            return JsonValue.Create(StandardSource(uri));
        }
        string documentUri = p.TryGetProperty("textDocument", out JsonElement td) ? td.GetProperty("uri").GetString()! : "";
        EditorDocument document = documents.GetValueOrDefault(documentUri) ?? new("", 0, 0);
        string text = document.Source.Text;
        if (method == "textDocument/formatting")
        {
            try { return new JsonArray(new JsonObject { ["range"] = document.Source.Range(0, text.Length), ["newText"] = format(text) }); }
            catch (Msync.Compiler.Syntax.SyntaxException) { return new JsonArray(); }
        }
        if (method == "textDocument/completion")
            return CompletionResponse(Completions(document, Offset(document.Source, p.GetProperty("position")),
                lazyDocumentation: completionResolveDocumentation));
        if (method == "textDocument/semanticTokens/full") return SemanticTokens(document, documentUri, requestParent);
        if (method == "textDocument/semanticTokens/full/delta")
            return SemanticTokens(document, documentUri, requestParent, p.GetProperty("previousResultId").GetString());
        if (method == "textDocument/documentSymbol") return Symbols(documentUri, document);
        if (method == "textDocument/definition") return Definition(document, p);
        if (method == "textDocument/hover") return Hover(document, p, documentUri, requestParent);
        if (method == "textDocument/codeAction") return CodeActions(documentUri, document, p);
        return null;
    }

    private static List<ProtocolCompletionItem> Completions(EditorDocument document, int offset, EditorContext? context = null,
        bool lazyDocumentation = false)
    {
        context ??= document.Analysis?.At(offset, includeBindingMembers: false);
        if (document.Analysis?.IsTypePosition(offset) == true) return TypeCompletions(document.Source, offset, context);
        var span = Msync.Compiler.Syntax.NameSyntax.SpanAt(document.Source.Text, offset);
        var range = document.Source.ProtocolRange(span.Start, span.Length);
        if (context?.IsGlobalImport == true)
            return MemberCompletions(context.Bindings, range, document.Generation, offset, lazyDocumentation);
        var items = MemberCompletions(CompletionMembers(context).Where(member => !member.IsConstraint),
            range, document.Generation, offset, lazyDocumentation);
        if (context?.Receiver is not null && context.ReceiverKind == EditorReceiverKind.Member)
            return items;
        foreach (string keyword in Keywords)
            items.Add(new(keyword, 14, new(range, keyword), Documentation: keyword == "global"
                ? ProtocolDocumentation.Markdown("Explicitly import prior definition-time ancestor locations inside a function; no caller or future lookup.") : null));
        return items;
    }

    private static IEnumerable<SemanticMember> CompletionMembers(EditorContext? context) =>
        context?.Receiver is { } receiver && context.ReceiverKind == EditorReceiverKind.Member
            ? receiver.Members ?? []
            : (context?.Bindings ?? []).Concat(EditorCompiler.BuiltinBindings).DistinctBy(binding => binding.Name, StringComparer.Ordinal);

    private static List<ProtocolCompletionItem> MemberCompletions(IEnumerable<SemanticMember> members,
        ProtocolRange range, long generation, int offset, bool lazyDocumentation)
    {
        ProtocolCompletionData? data = lazyDocumentation ? new(generation, offset) : null;
        List<ProtocolCompletionItem> items = [];
        foreach (var member in members)
        {
            int kind = member.SemanticRole switch { "function" => 3, "type" => 7, _ => member.Type is "Function" or "Function?" ? 3 : 6 };
            items.Add(new(member.Name, kind, new(range, member.Name), member.Signature,
                lazyDocumentation ? null : ProtocolDocumentation.Markdown(member.Description), Data: data));
        }
        return items;
    }

    private static JsonNode CompletionResponse(List<ProtocolCompletionItem> items) =>
        ProtocolCompletionConverter.Response(items);

    private static JsonObject Documentation(string text) => new() { ["kind"] = "markdown", ["value"] = text };

    private static List<ProtocolCompletionItem> SourceItems(SourceText source, SourceCompletionContext context,
        IReadOnlyList<SourceCompletionItem> candidates, List<ProtocolCompletionItem>? items = null)
    {
        items ??= [];
        var range = source.ProtocolRange(context.Start, context.Length);
        foreach (var item in candidates)
        {
            var documentation = item.Detail.StartsWith("String", StringComparison.Ordinal)
                ? ProtocolDocumentation.Markdown("A String preserves literal text, including whitespace. On the left of `->` it writes that text. Keep a Path prefix such as `./`, or bind the completed value with a `Path` annotation, when you intend to read a file.")
                : (ProtocolDocumentation?)null;
            items.Add(new(item.Label, context.Kind == SourceCompletionKind.Ssh ? 18 : item.IsDirectory ? 19 : 17,
                new(range, item.Replacement), item.Detail, documentation,
                item.FilterText ?? context.Qualifier + (context.Quoted ? "\"" : "") + item.Label));
        }
        return items;
    }

    private static JsonNode? Definition(EditorDocument document, JsonElement parameters)
    {
        int offset = Offset(document.Source, parameters.GetProperty("position"));
        var definitions = document.Analysis?.DefinitionsAt(offset) ?? [];
        if (definitions.Count == 0) return null;
        JsonObject Location(EditorLocation location) => new()
        {
            ["uri"] = DocumentUri(location.SourceName),
            ["range"] = new SourceText(location.Source).Range(location.Span.Start, location.Span.Length)
        };
        return definitions.Count == 1 ? Location(definitions[0])
            : new JsonArray(definitions.Select(location => (JsonNode)Location(location)).ToArray());
    }

    internal static string StandardSource(string uri)
    {
        string file = new Uri(uri).AbsolutePath.Split('/')[^1];
        var assembly = typeof(LanguageServer).Assembly;
        string? resource = assembly.GetManifestResourceNames().FirstOrDefault(name => name.EndsWith("." + file, StringComparison.Ordinal));
        if (resource is null) return "";
        using Stream stream = assembly.GetManifestResourceStream(resource)!;
        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }

}
