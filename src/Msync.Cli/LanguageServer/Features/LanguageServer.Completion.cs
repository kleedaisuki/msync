using Msync.Core.Native;
using Msync.Compiler;
using Msync.Core;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Msync.Cli;

internal sealed partial class LanguageServer
{
    private SourceCompletionService? completionService;

    private void BeginCompletion(JsonNode id, JsonElement parameters, EditorDocument document)
    {
        string uri = parameters.GetProperty("textDocument").GetProperty("uri").GetString()!;
        var service = completionService ??= new(PromptForSshAsync);
        JsonElement request = parameters.Clone();
        string? parent = observation?.RequestParent(id);
        BeginRequest(id, uri, RequestKind.Completion, document,
            async work => CompletionResponse(await (observation is null ? CollectCompletionItemsAsync(work, request, service)
                : CompletionItemsAsync(work, request, service, parent))));
    }

    private async Task<List<ProtocolCompletionItem>> CompletionItemsAsync(AsyncRequest work, JsonElement request, SourceCompletionService service, string? parent)
    {
        using var measured = observation?.BeginCompletion(parent, work.Uri, work.Document!);
        ProcessCounters? before = measured?.MeasureProcess();
        try
        {
            var items = await CollectCompletionItemsAsync(work, request, service, measured);
            measured?.SetMetric("completion.items", items.Count);
            measured?.SetAttribute("completion.encoding", "typed");
            measured?.Complete();
            return items;
        }
        catch (Exception error) { measured?.Fail(error); throw; }
        finally { measured?.RecordProcess(before); }
    }

    private async Task<List<ProtocolCompletionItem>> CollectCompletionItemsAsync(AsyncRequest work, JsonElement request,
        SourceCompletionService service, TelemetrySpan? trace = null)
    {
        EditorDocument document = work.Document!;
        int offset = Offset(document.Source, request.GetProperty("position"));
        trace?.SetAttribute("completion.binding_shape", "root-summary");
        var insight = document.Analysis?.At(offset, includeBindingMembers: false);
        if (insight?.IsGlobalImport == true || insight?.IsTypePosition == true)
            return Completions(document, offset, insight, completionResolveDocumentation);
        string? sourceFile = Uri.TryCreate(work.Uri, UriKind.Absolute, out var uri) && uri.IsFile ? uri.LocalPath : null;
        List<ProtocolCompletionItem>? items = null;
        EditorLexeme[] literals = document.LiteralLexemes(trace);
        var builtin = BuiltinCompletion.Find(document.Source.Text, offset, insight, literals);
        if (builtin is not null)
        {
            items = BuiltinItems(document.Source, builtin, BuiltinCompletion.Complete(builtin, Environment.CurrentDirectory, sourceFile));
            if (!BuiltinCompletion.IncludesDirectoryEntries(builtin)) return items;
        }
        var receiver = insight?.Receiver;
        var knownPath = receiver?.KnownPath ?? (receiver?.KnownText is { } text ? new NativePath(text) : null);
        var context = SourceCompletion.Find(document.Source.Text, offset,
            receiverPath: knownPath,
            unknownPathReceiver: (receiver?.Type is "Path" or "Path?" or "String" or "String?" or "unknown") && knownPath is null,
            physicalEndpoint: insight?.PhysicalEndpoint,
            unknownPhysicalOwner: insight?.HasPhysicalOwner == true && insight.PhysicalEndpoint is null,
            literals: literals,
            trace: trace,
            sourceFile: sourceFile);
        if (context is null)
        {
            trace?.SetAttribute("completion.source", "names");
            items ??= CompletionLiterals.Contains(literals, offset) ? [] : Completions(document, offset, insight, completionResolveDocumentation);
            trace?.SetAttribute("completion.lexical_bindings", insight?.BindingsProjected == false ? "undemanded" : "projected");
            return items;
        }
        trace?.SetAttribute("completion.source", context.Kind == SourceCompletionKind.Path ? "path" : "ssh");
        if (context.Kind == SourceCompletionKind.Path && insight is { Bindings.Count: > 0 })
        {
            var names = insight.Bindings.Where(binding => !binding.IsConstraint).Select(binding => binding.Name).ToHashSet(StringComparer.Ordinal);
            trace?.SetMetric("completion.path_binding_names", names.Count);
            context = context with { BoundNames = names };
        }
        return SourceItems(document.Source, context,
            await service.CompleteAsync(context, Environment.CurrentDirectory, HostContext.HomeDirectory, work.Cancellation.Token), items);
    }

}
