using System.Collections.Immutable;
using System.Diagnostics;
using Msync.Compiler.Semantics;
using Msync.Core;
using Msync.Hir;
using SourceSpan = Msync.Compiler.Syntax.SourceSpan;

namespace Msync.Compiler;

internal sealed partial class SemanticObservationBuilder
{
    internal sealed class SessionIndex
    {
        // Accepted HIR nodes append monotonically. Editor/failed transactions never advance this prefix.
        internal readonly Dictionary<HirLocationId, HirNodeId> Initializers = [];
        internal readonly Dictionary<HirTemplateId, HirSourceRange> TemplateOrigins = [];
        internal int Nodes { get; private set; }

        internal int Extend(HirBuilder hir, int end)
        {
            Debug.Assert(Nodes <= end && end <= hir.Nodes.Count);
            int scanned = end - Nodes;
            for (int index = Nodes; index < end; ++index)
            {
                HirNode node = hir.Nodes[index];
                if (node.Kind is HirKind.Scope or HirKind.AllocateScope && hir.Scopes[node.Data].Self is { } self)
                    Initializers.TryAdd(self, new(index));
                if (node.Kind != HirKind.Declare || node.Children.Count == 0) continue;
                HirNodeId initializer = hir.Edges[node.Children.Start];
                Initializers[new(node.Data)] = initializer;
                if (hir.Nodes[initializer.Value] is { Kind: HirKind.TemplateClosure } closure)
                    TemplateOrigins.TryAdd(hir.TemplateClosures[closure.Data].Template, node.Source);
            }
            Nodes = end;
            return scanned;
        }
    }

    internal static SemanticObservationView DescribeSession(BoundProgram program, SemanticContext context,
        SessionIndex index, int acceptedNodeCount, CompilationTrace? trace = null)
    {
        SemanticObservationBuilder projection = new(program, default, indexSource: false, index, acceptedNodeCount, trace);
        var attributes = trace is null ? null : new Dictionary<string, string>
        { ["source.file"] = program.Hir.Sources[projection.source.Value].Name };
        var bindings = trace is null ? projection.ProjectSessionValues(context, null)
            : trace.MeasureDetailed("compiler.session.describe.values", (projection, context, trace),
                static state => state.projection.ProjectSessionValues(state.context, state.trace), attributes: attributes,
                metrics: static result => new Dictionary<string, ulong> { ["bindings"] = (ulong)result.Count });
        SemanticTypeTables tables = trace is null ? SemanticTypeTables.From(program.Hir)
            : trace.MeasureDetailed("compiler.session.describe.types", program.Hir, SemanticTypeTables.From, attributes: attributes,
                metrics: static result => new Dictionary<string, ulong>
                { ["types"] = (ulong)result.Types.Length, ["locations"] = (ulong)result.Locations.Length,
                    ["functions"] = (ulong)result.Functions.Length, ["templates"] = (ulong)result.Templates.Length });
        tables = tables with { ConceptNames = projection.ConceptNames(), AssociatedTypes = projection.AssociatedTypes() };
        SemanticVisibility visible = new(new SourceSpan(0, 0), true, 0,
            bindings, projection.Concepts(program.RootConcepts));
        return new(tables, projection.source, projection.values.ToImmutableArray(), [], [visible], [], [], [], []);
    }

    private ImmutableDictionary<string, SemanticBindingView> ProjectSessionValues(SemanticContext context, CompilationTrace? trace)
    {
        var bindings = ImmutableDictionary.CreateBuilder<string, SemanticBindingView>(StringComparer.Ordinal);
        foreach (var (name, original) in program.Exports)
        {
            HirLocationId location = context.Location(original);
            SemanticValue value = context.Values.GetValueOrDefault(location) ?? BoundValue(original);
            bindings.Add(name, new(name, location, Value(value, context), Parameter(original)));
        }
        trace?.Metric("source.indexes", 0);
        trace?.Metric("initializers.nodes", initializersIndexed ? initializerNodeCount : 0);
        trace?.Metric("initializers.nodes.scanned", initializerNodesScanned);
        trace?.Metric("initializers.nodes.reused", initializerNodesReused);
        trace?.Metric("values", values.Count);
        return bindings.ToImmutable();
    }
}
