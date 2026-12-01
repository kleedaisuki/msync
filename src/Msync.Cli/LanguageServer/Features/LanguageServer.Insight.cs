using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Msync.Cli;

internal sealed partial class LanguageServer
{
    private static bool ResolvesDocumentation(JsonElement parameters)
    {
        foreach (string name in new[] { "capabilities", "textDocument", "completion", "completionItem", "resolveSupport", "properties" })
            if (parameters.ValueKind != JsonValueKind.Object || !parameters.TryGetProperty(name, out parameters)) return false;
        return parameters.ValueKind == JsonValueKind.Array
            && parameters.EnumerateArray().Any(property => property.ValueKind == JsonValueKind.String && property.GetString() == "documentation");
    }

    private JsonObject ResolveCompletion(JsonElement parameters, string? parent)
    {
        using var trace = observation?.BeginCompletionResolve(parent);
        long allocated = trace is null ? 0 : GC.GetAllocatedBytesForCurrentThread();
        try
        {
            JsonObject item = BuildResolvedCompletion(parameters, trace);
            trace?.SetMetric("managed.allocated_bytes", trace is null ? 0 : GC.GetAllocatedBytesForCurrentThread() - allocated);
            trace?.Complete();
            return item;
        }
        catch (Exception error) { trace?.Fail(error); throw; }
    }

    private JsonObject BuildResolvedCompletion(JsonElement parameters, TelemetrySpan? trace)
    {
        long copied = trace is null ? 0 : Stopwatch.GetTimestamp();
        // The returned DOM owns its backing document, independently of the input PDU.
        JsonObject item = parameters.ValueKind == JsonValueKind.Object
            ? JsonObject.Create(parameters.Clone())! : JsonNode.Parse(parameters.GetRawText())!.AsObject();
        trace?.SetMetric("completion.resolve.copy_ns", (long)Stopwatch.GetElapsedTime(copied).TotalNanoseconds);
        trace?.SetAttribute("completion.resolve.copy", "owned-element");
        trace?.SetAttribute("completion.resolve.outcome", "foreign-data");
        if (!parameters.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array || data.GetArrayLength() != 3
            || data[0].ValueKind != JsonValueKind.String || data[0].GetString() != "msync") return item;
        long generation = data[1].GetInt64();
        trace?.SetMetric("document.generation", generation);
        var entry = documents.FirstOrDefault(candidate => candidate.Value.Generation == generation);
        var document = entry.Value;
        trace?.SetAttribute("completion.resolve.outcome", "stale-generation");
        if (document?.Analysis is null) return item;
        if (trace is not null) LanguageServerObservation.ResolveDocument(trace, entry.Key, document);
        string label = parameters.GetProperty("label").GetString()!;
        int offset = data[2].GetInt32();
        trace?.SetMetric("completion.source_offset", offset);
        long lookup = trace is null ? 0 : Stopwatch.GetTimestamp();
        var member = document.Analysis.Resolve(offset, label);
        trace?.SetAttribute("completion.resolve.lookup", "semantic");
        if (member is null && label.StartsWith('$'))
        {
            member = Msync.Compiler.EditorCompiler.BuiltinBindings.FirstOrDefault(candidate => candidate.Name == label);
            trace?.SetAttribute("completion.resolve.lookup", "builtin");
        }
        trace?.SetMetric("completion.resolve.lookup_ns", (long)Stopwatch.GetElapsedTime(lookup).TotalNanoseconds);
        if (member is not null)
        {
            long rendered = trace is null ? 0 : Stopwatch.GetTimestamp();
            item["documentation"] = Documentation(member.Description);
            trace?.SetMetric("completion.resolve.render_ns", (long)Stopwatch.GetElapsedTime(rendered).TotalNanoseconds);
            trace?.SetMetric("completion.resolve.documentation_utf16_units", member.Description.Length);
        }
        trace?.SetAttribute("completion.resolve.outcome", member is null ? "not-found" : "documented");
        return item;
    }

    private JsonNode? Hover(EditorDocument document, JsonElement parameters, string uri, string? parent)
    {
        using var trace = observation?.BeginHover(parent, uri, document);
        long allocated = trace is null ? 0 : GC.GetAllocatedBytesForCurrentThread();
        try
        {
            int offset = Offset(document.Source, parameters.GetProperty("position"));
            trace?.SetMetric("hover.source_offset", offset);
            trace?.SetAttribute("hover.lookup", "single-match");
            JsonNode? result = BuildHover(document, offset, trace);
            trace?.SetMetric("managed.allocated_bytes", trace is null ? 0 : GC.GetAllocatedBytesForCurrentThread() - allocated);
            trace?.Complete();
            return result;
        }
        catch (Exception error) { trace?.Fail(error); throw; }
    }

    private static JsonNode? BuildHover(EditorDocument document, int offset, TelemetrySpan? trace)
    {
        var occurrence = document.Analysis?.OccurrenceAt(offset);
        trace?.SetMetric("hover.occurrence_selected", occurrence is null ? 0 : 1);
        if (occurrence is not null)
        {
            trace?.SetAttribute("hover.kind", "semantic");
            trace?.SetMetric("hover.selected_offset", occurrence.Span.Start);
            trace?.SetMetric("hover.selected_length", occurrence.Span.Length);
            return new JsonObject
            {
                ["contents"] = new JsonObject { ["kind"] = "markdown", ["value"] = $"```msync\n{occurrence.Signature}\n```\n\n{occurrence.Description}" },
                ["range"] = document.Source.Range(occurrence.Span.Start, occurrence.Span.Length)
            };
        }
        string word = Word(document.Source.Text, offset);
        string? help = word switch
        {
            "object" => "```msync\nobject Name { member: value, optional?: null }\n```\n\nNamed objects are shared singletons; anonymous `object { ... }` creates a fresh Object. Access or assign fields with `Name::member`. Field values are mutable; their inferred types stay fixed. Add `?` to admit Null. An Object is not a filesystem Connection.",
            "fn" => "```msync\nfn name(parameter: Type) -> Type { result }\n```\n\nOmit annotations for generic inference. A final expression returns its value; `;` discards it. Closures share captured binding locations, so later assignments are visible.",
            "concept" => "```msync\nconcept Named { Base, member: typename Item, operation: fn(value: Item) -> Item };\n```\n\nDescribe a structural contract over existing values. Compose named concepts with base names and introduce associated types inline with `typename`. Parameters and return values may use the contract without a new runtime type.",
            "typename" => "```msync\nconcept Product { first?: typename First, second?: typename Second, };\n```\n\nIntroduce an associated type at its first requirement. Later requirements can reuse that name, including function parameters, results and Range elements. The compiler infers it from the constrained value; no runtime type is created.",
            "as" => "```msync\nexpression as Type\n```\n\nExplicit conversion to the target type. Only Path and String convert implicitly. The selected conversion runs once and reports invalid runtime data.",
            "global" => "```msync\nglobal root, .codex;\n```\n\nInside a function, explicitly import prior definition-time ancestor binding locations. The nearest ancestor wins; callers and future declarations are not searched. Imported values stay mutable with fixed storage types. Existing implicit captures remain valid.",
            "let" => "```msync\nlet name = value;\nname = replacement;\n```\n\nBind a mutable value with a fixed inferred or declared type. A new `let` shadows rather than updates the previous binding. Use `let name? = value;` to admit Null.",
            "decltype" => "```msync\ndecltype(expression)\n```\n\nInfer the expression’s type without executing its effects.",
            "null" => "`Null` is a value type. Use `value is null` to test and refine a nullable binding; postfix `value?` also means **is null**.",
            _ => null
        };
        trace?.SetAttribute("hover.kind", help is null ? "none" : "keyword");
        return help is null ? null : new JsonObject { ["contents"] = new JsonObject { ["kind"] = "markdown", ["value"] = help } };
    }

    private static JsonArray CodeActions(string uri, EditorDocument document, JsonElement parameters)
    {
        JsonArray actions = [];
        if (document.Analysis?.Diagnostic is not { Fix: { } fix } diagnostic) return actions;
        if (diagnostic.SourceName != uri) return actions;
        JsonElement requested = parameters.GetProperty("range");
        int start = Offset(document.Source, requested.GetProperty("start"));
        int end = Offset(document.Source, requested.GetProperty("end"));
        if (end < diagnostic.Span.Start || start > diagnostic.Span.End) return actions;
        actions.Add((JsonNode)new JsonObject
        {
            ["title"] = fix.Title,
            ["kind"] = "quickfix",
            ["isPreferred"] = true,
            ["edit"] = new JsonObject
            {
                ["documentChanges"] = new JsonArray(new JsonObject
                {
                    ["textDocument"] = new JsonObject { ["uri"] = uri, ["version"] = document.Version },
                    ["edits"] = new JsonArray(new JsonObject { ["range"] = document.Source.Range(fix.Span.Start, fix.Span.Length), ["newText"] = fix.Replacement })
                })
            }
        });
        return actions;
    }
}
