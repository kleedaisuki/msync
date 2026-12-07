using Msync.Core.Native;
using Msync.Core;
using Msync.Hir;
using SourceSpan = Msync.Compiler.Syntax.SourceSpan;

namespace Msync.Compiler;

internal sealed class EditorSemanticIndex(SemanticObservationView view,
    Func<string, NativePresentation?>? nativeMetadata = null, CompilationTrace? trace = null)
{

    public IReadOnlyList<SemanticOccurrence> Occurrences(Func<SourceSpan, bool>? select = null)
    {
        SemanticValuePresenter presenter = new(view, nativeMetadata);
        List<SemanticOccurrence> result = [];
        foreach (var group in OccurrenceGroups(select))
        {
            var observations = group.Any(item => item.Concrete)
                ? group.Where(item => item.Concrete).ToArray() : group.ToArray();
            string? name = observations.Select(item => item.Name).FirstOrDefault(item => item is not null);
            SemanticMember member = presenter.Describe(name ?? "", observations.Select(item => item.Value));
            if (observations.All(item => item.IsParameter) && member.Type.StartsWith("Object", StringComparison.Ordinal))
                member = member with { SemanticRole = "variable" };
            result.Add(new(group.Key, member.Type, member.Signature, member.Description,
                member.Members, member.Endpoint, member.SemanticRole, member.KnownPath, member.KnownText));
        }
        return result.OrderBy(item => item.Span.Start).ThenBy(item => item.Span.Length).ToArray();
    }

    private IEnumerable<IGrouping<SourceSpan, SemanticObservation>> OccurrenceGroups(Func<SourceSpan, bool>? select = null) =>
        view.Observations.Where(item => item.Span.Source == view.Source
            && (select is null || select(new(item.Span.Start, item.Span.Length))))
            .GroupBy(item => new SourceSpan(item.Span.Start, item.Span.Length));

    internal IEnumerable<(SourceSpan Span, string? Role)> TokenRoles()
    {
        foreach (var group in OccurrenceGroups())
        {
            bool concrete = group.Any(item => item.Concrete);
            string? role = null;
            bool parameter = true, unknown = false;
            TypeKind kinds = TypeKind.Never;
            HashSet<SemanticValueId>? expanded = null;
            foreach (var item in group)
            {
                if (concrete && !item.Concrete) continue;
                parameter &= item.IsParameter;
                Add(item.Value);
            }
            TypeKind nonNull = kinds & ~TypeKind.Null;
            bool scope = !unknown && nonNull == TypeKind.Scope;
            if (parameter && !unknown && (nonNull & TypeKind.Scope) != 0
                && ((int)nonNull & ((int)TypeKind.Scope - 1)) == 0) role = "variable";
            yield return (group.Key, scope || role is "function" or "type" ? role : null);

            void Add(SemanticValueId id)
            {
                SemanticValueView value = view.Value(id);
                if (!value.Alternatives.IsDefaultOrEmpty)
                {
                    if (!(expanded ??= []).Add(id)) return;
                    foreach (var part in value.Alternatives) Add(part);
                    return;
                }
                var runtime = value.CurrentType ?? view.Module.RuntimeType(value.Type);
                bool unresolved = value.IsUnknown || view.Module.Types[value.Type.Value].TypeParameter >= 0;
                string next = SemanticValuePresenter.Role(value, runtime, unresolved);
                kinds |= runtime.Kind;
                unknown |= unresolved;
                role = role is null || role == next ? next : "variable";
            }
        }
    }

    public EditorContext At(int offset, bool includeBindingMembers = true)
    {
        SemanticValuePresenter presenter = new(view, nativeMetadata, trace);
        var imports = ImportsAt(offset);
        if (imports.Length != 0)
            return new(DescribeBindings(imports.Select(item => item.Bindings), BindingPresenter()), null) { IsGlobalImport = true };
        var receivers = ReceiversAt(offset);
        var paths = PathOwnersAt(offset);
        SemanticConnectionView? endpoint = paths.Length == 0 ? null : paths[0].Endpoint;
        if (paths.Any(item => item.Endpoint != endpoint)) endpoint = null;
        SemanticMember? receiver = receivers.Length == 0 ? null : presenter.Describe("", receivers.Select(item => item.Value));
        if (receiver is not null && ProjectedModule(receivers) is { } module)
            receiver = receiver with
            {
                Members = (receiver.Members ?? []).Concat(SemanticStandardCatalog.ModuleMembers(module))
                    .DistinctBy(member => member.Name, StringComparer.Ordinal).ToArray()
            };
        var owner = SemanticValuePresenter.Connection(endpoint);
        if (paths.Length != 0 && receivers.Length != 0 && receivers[0].Kind == EditorReceiverKind.PathJoin)
        {
            var path = receiver!.KnownPath ?? (receiver.KnownText is { } text ? new NativePath(text) : null);
            receiver = receiver with { KnownPath = owner is not { } connection || path is not { } known
                || connection.Kind is ConnectionKind.Environment or ConnectionKind.SearchPath ? null : PathSemantics.Qualify(known, connection),
                KnownText = null };
        }
        // Member lists consume the receiver, while path disambiguation can also
        // ask for lexical names. Keep the latter query on its immutable revision.
        IReadOnlyList<SemanticMember> bindings = receiver is null ? Visible() : new DeferredBindings(Visible);
        return new(bindings, receiver,
            receivers.Length == 0 ? EditorReceiverKind.Member : receivers[0].Kind,
            owner, paths.Length != 0);

        IReadOnlyList<SemanticMember> Visible()
        {
            var contexts = ContextsAt(offset);
            trace?.Metric("bindings.visibility_contexts", contexts.Length);
            return DescribeBindings(contexts.Select(item => item.Bindings), BindingPresenter());
        }

        SemanticValuePresenter BindingPresenter() => includeBindingMembers ? presenter : new(view, nativeMetadata, trace, includeMembers: false);
    }

    public IReadOnlyList<SemanticMember> ConceptsAt(int offset)
    {
        var contexts = ContextsAt(offset);
        if (contexts.Length == 0) return [];
        return contexts[0].Concepts.Where(pair => contexts.All(item => item.Concepts.ContainsKey(pair.Key)))
            .Select(pair => Concept(pair.Value)).ToArray();
    }

    public SemanticMember? Resolve(int offset, string name)
    {
        SemanticValuePresenter presenter = new(view, nativeMetadata);
        if (name.StartsWith('$')) return null;
        var imports = ImportsAt(offset);
        if (imports.Length != 0) return ResolveBindings(imports.Select(item => item.Bindings).ToArray(), name, presenter);
        var receivers = ReceiversAt(offset);
        if (receivers.Length == 0)
            return ResolveBindings(ContextsAt(offset).Select(item => item.Bindings).ToArray(), name, presenter);
        var receiver = presenter.Describe("", receivers.Select(item => item.Value));
        return receiver.Members?.FirstOrDefault(item => item.Name == name)
            ?? (ProjectedModule(receivers) is { } module
                ? SemanticStandardCatalog.ModuleMembers(module).FirstOrDefault(item => item.Name == name) : null);
    }

    private static string? ProjectedModule(SemanticReceiver[] receivers) =>
        receivers[0].ProjectedModule is { } module && receivers.All(item => item.ProjectedModule == module)
            ? module : null;

    public IReadOnlyList<EditorLocation> DefinitionsAt(int offset)
    {
        var containing = view.References.Where(item => item.Span.Start <= offset && offset < item.Span.End).ToArray();
        if (containing.Length == 0) containing = view.References.Where(item => item.Span.End == offset).ToArray();
        if (containing.Length == 0) return [];
        int width = containing.Min(item => item.Span.Length);
        var selected = containing.Where(item => item.Span.Length == width).ToArray();
        if (selected.Any(item => item.Concrete)) selected = selected.Where(item => item.Concrete).ToArray();
        return selected.SelectMany(item => item.Definitions).Select(Location).Distinct().ToArray();
    }

    private SemanticVisibility[] ContextsAt(int offset)
    {
        List<SemanticVisibility>? selected = null;
        int width = int.MaxValue, point = int.MinValue;
        bool concrete = false;
        foreach (var item in view.Contexts)
        {
            if (item.Owner.Start > offset || item.Point > offset
                || offset > item.Owner.End || offset == item.Owner.End && !item.IncludesEnd) continue;
            if (item.Owner.Length > width || item.Owner.Length == width && item.Point < point) continue;
            if (selected is null || item.Owner.Length < width || item.Point > point || item.Concrete && !concrete)
            {
                selected ??= [];
                selected.Clear();
                width = item.Owner.Length;
                point = item.Point;
                concrete = item.Concrete;
            }
            if (!concrete || item.Concrete) selected.Add(item);
        }
        return selected?.ToArray() ?? [];
    }

    private SemanticReceiver[] ReceiversAt(int offset)
    {
        var containing = view.Receivers.Where(item => item.Span.Start <= offset && offset <= item.Span.End).ToArray();
        if (containing.Length == 0) return [];
        int width = containing.Min(item => item.Span.Length);
        var selected = containing.Where(item => item.Span.Length == width).ToArray();
        return selected.Any(item => item.Concrete) ? selected.Where(item => item.Concrete).ToArray() : selected;
    }

    private SemanticPathOwner[] PathOwnersAt(int offset)
    {
        var containing = view.PathOwners.Where(item => item.Span.Start <= offset && offset <= item.Span.End).ToArray();
        if (containing.Length == 0) return [];
        int width = containing.Min(item => item.Span.Length);
        int qualification = containing.Where(item => item.Span.Length == width).Max(item => item.QualificationWidth);
        var selected = containing.Where(item => item.Span.Length == width && item.QualificationWidth == qualification).ToArray();
        return selected.Any(item => item.Concrete) ? selected.Where(item => item.Concrete).ToArray() : selected;
    }

    private SemanticImport[] ImportsAt(int offset)
    {
        var selected = view.Imports.Where(item => item.Span.Start <= offset && offset <= item.Span.End).ToArray();
        return selected.Any(item => item.Concrete) ? selected.Where(item => item.Concrete).ToArray() : selected;
    }

    private static IReadOnlyList<SemanticMember> DescribeBindings(IEnumerable<IReadOnlyDictionary<string, SemanticBindingView>> variants,
        SemanticValuePresenter presenter)
    {
        var contexts = variants.ToArray();
        if (contexts.Length == 0) return [];
        if (contexts.Length == 1)
        {
            var bindings = new List<SemanticMember>(contexts[0].Count);
            foreach (var (name, value) in contexts[0])
            {
                if (name.StartsWith('$')) continue;
                var member = presenter.Describe(name, value.Value);
                bindings.Add(ParameterRole(member, value.IsParameter));
            }
            return bindings;
        }
        return contexts[0].Where(pair => !pair.Key.StartsWith('$') && contexts.All(item => item.ContainsKey(pair.Key)))
            .Select(pair => Binding(pair.Key, contexts.Select(item => item[pair.Key]).ToArray(), presenter)).ToArray();
    }

    private static SemanticMember? ResolveBindings(IReadOnlyList<IReadOnlyDictionary<string, SemanticBindingView>> contexts, string name,
        SemanticValuePresenter presenter) =>
        contexts.Count == 0 || contexts.Any(item => !item.ContainsKey(name)) ? null
            : Binding(name, contexts.Select(item => item[name]).ToArray(), presenter);

    private static SemanticMember Binding(string name, IReadOnlyList<SemanticBindingView> bindings, SemanticValuePresenter presenter)
    {
        var member = presenter.Describe(name, bindings.Select(item => item.Value));
        return ParameterRole(member, bindings.All(item => item.IsParameter));
    }

    private static SemanticMember ParameterRole(SemanticMember member, bool parameter) =>
        parameter && member.Type.StartsWith("Object", StringComparison.Ordinal) ? member with { SemanticRole = "variable" } : member;

    private static SemanticMember Concept(SemanticConceptView concept) =>
        new(concept.Name, "Type", concept.Signature, concept.Description, concept.Members,
            SemanticRole: "type")
        { IsConstraint = true };

    private EditorLocation Location(HirSourceRange range)
    {
        HirSource source = view.Module.Sources[range.Source.Value];
        return new(source.Name, source.Text ?? "", new(range.Start, range.Length));
    }

}
