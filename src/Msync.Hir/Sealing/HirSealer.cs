using System.Collections.Immutable;
using Msync.Core;

namespace Msync.Hir;

public sealed record HirSealingResult(HirModule Module, ImmutableArray<HirNodeId> NodeMap);

/// <summary>Retains finalized semantic bodies, discarding abandoned binding/query construction.</summary>
public static class HirSealer
{
    public static HirModule Seal(HirModule module) => new Compaction(new Source(module)).Run(includeMap: false).Module;

    public static HirSealingResult Compact(HirModule module) => new Compaction(new Source(module)).Run(includeMap: true);

    internal static HirModule Seal(HirBuilder builder, HirFunctionId entry, bool isSession,
        ImmutableArray<HirSessionDispatch> dispatches,
        IReadOnlyDictionary<HirNodeId, Msync.Core.Hpir.HpirSessionSnapshot>? snapshots,
        CompilationTrace? trace) => new Compaction(new Source(builder, entry, isSession, dispatches, snapshots), trace).Run(false).Module;

    private sealed record SealedArenas(
        ImmutableArray<HirNode> Nodes,
        ImmutableArray<HirNodeId> Edges,
        ImmutableArray<HirFunction> Functions,
        ImmutableArray<HirTemplate> Templates,
        ImmutableArray<HirLiteral> Literals,
        ImmutableArray<HirCall> Calls,
        ImmutableArray<HirClosure> Closures,
        ImmutableArray<HirTemplateClosure> TemplateClosures,
        ImmutableArray<HirScopeConstruction> Scopes,
        ImmutableArray<HirFor> Fors,
        ImmutableArray<HirMatch> Matches,
        ImmutableArray<HirBarrier> Barriers,
        ImmutableArray<HirFunctionAdaptation> Adaptations);

    private sealed class Source
    {
        internal readonly HirModule? Frozen;
        private readonly HirBuilder? builder;
        private readonly HirFunctionId entry;
        private readonly bool isSession;
        private readonly ImmutableArray<HirSessionDispatch> dispatches;
        internal readonly IReadOnlyDictionary<HirNodeId, Msync.Core.Hpir.HpirSessionSnapshot>? SessionSnapshots;
        internal readonly IReadOnlyList<HirNode> Nodes;
        internal readonly IReadOnlyList<HirNodeId> Edges;
        internal readonly IReadOnlyList<HirFunction> Functions;
        internal readonly IReadOnlyList<HirTemplate> Templates;
        internal readonly IReadOnlyList<HirLiteral> Literals;
        internal readonly IReadOnlyList<HirCall> Calls;
        internal readonly IReadOnlyList<HirClosure> Closures;
        internal readonly IReadOnlyList<HirTemplateClosure> TemplateClosures;
        internal readonly IReadOnlyList<HirScopeConstruction> Scopes;
        internal readonly IReadOnlyList<HirFor> Fors;
        internal readonly IReadOnlyList<HirMatch> Matches;
        internal readonly IReadOnlyList<HirBarrier> Barriers;
        internal readonly IReadOnlyList<HirFunctionAdaptation> Adaptations;

        internal Source(HirModule module)
        {
            Frozen = module;
            SessionSnapshots = module.SessionSnapshots;
            Nodes = module.Nodes.IsDefault ? ImmutableArray<HirNode>.Empty : module.Nodes;
            Edges = module.Edges.IsDefault ? ImmutableArray<HirNodeId>.Empty : module.Edges;
            Functions = module.Functions.IsDefault ? ImmutableArray<HirFunction>.Empty : module.Functions;
            Templates = module.Templates.IsDefault ? ImmutableArray<HirTemplate>.Empty : module.Templates;
            Literals = module.Literals.IsDefault ? ImmutableArray<HirLiteral>.Empty : module.Literals;
            Calls = module.Calls.IsDefault ? ImmutableArray<HirCall>.Empty : module.Calls;
            Closures = module.Closures.IsDefault ? ImmutableArray<HirClosure>.Empty : module.Closures;
            TemplateClosures = module.TemplateClosures.IsDefault ? ImmutableArray<HirTemplateClosure>.Empty : module.TemplateClosures;
            Scopes = module.Scopes.IsDefault ? ImmutableArray<HirScopeConstruction>.Empty : module.Scopes;
            Fors = module.Fors.IsDefault ? ImmutableArray<HirFor>.Empty : module.Fors;
            Matches = module.Matches.IsDefault ? ImmutableArray<HirMatch>.Empty : module.Matches;
            Barriers = module.Barriers.IsDefault ? ImmutableArray<HirBarrier>.Empty : module.Barriers;
            Adaptations = module.Adaptations.IsDefault ? ImmutableArray<HirFunctionAdaptation>.Empty : module.Adaptations;
        }

        internal Source(HirBuilder builder, HirFunctionId entry, bool isSession,
            ImmutableArray<HirSessionDispatch> dispatches,
            IReadOnlyDictionary<HirNodeId, Msync.Core.Hpir.HpirSessionSnapshot>? snapshots)
        {
            this.builder = builder;
            this.entry = entry;
            this.isSession = isSession;
            this.dispatches = dispatches;
            SessionSnapshots = snapshots;
            Nodes = builder.Nodes;
            Edges = builder.Edges;
            Functions = builder.Functions;
            Templates = builder.Templates;
            Literals = builder.Literals;
            Calls = builder.Calls;
            Closures = builder.Closures;
            TemplateClosures = builder.TemplateClosures;
            Scopes = builder.Scopes;
            Fors = builder.Fors;
            Matches = builder.Matches;
            Barriers = builder.Barriers;
            Adaptations = builder.Adaptations;
        }

        internal ReadOnlySpan<HirNodeId> Children(HirNode node) => Frozen is { } module
            ? module.Children(node)
            : System.Runtime.InteropServices.CollectionsMarshal.AsSpan(builder!.Edges)
                .Slice(node.Children.Start, node.Children.Count);

        internal HirModule Materialize(SealedArenas arenas,
            IReadOnlyDictionary<HirNodeId, Msync.Core.Hpir.HpirSessionSnapshot>? snapshots)
        {
            if (Frozen is { } module) return module with
            {
                Nodes = arenas.Nodes,
                Edges = arenas.Edges,
                Functions = arenas.Functions,
                Templates = arenas.Templates,
                Literals = arenas.Literals,
                Calls = arenas.Calls,
                Closures = arenas.Closures,
                TemplateClosures = arenas.TemplateClosures,
                Scopes = arenas.Scopes,
                Fors = arenas.Fors,
                Matches = arenas.Matches,
                Barriers = arenas.Barriers,
                Adaptations = arenas.Adaptations,
                SessionSnapshots = snapshots
            };
            return new(builder!.Sources.ToImmutableArray(), builder.Types.ToImmutableArray(), builder.Locations.ToImmutableArray(),
                arenas.Functions, arenas.Templates, arenas.Nodes, arenas.Edges, arenas.Literals,
                builder.ScopeLayouts.ToImmutableArray(), builder.Signatures.ToImmutableArray(),
                arenas.Calls, arenas.Closures, arenas.Scopes, arenas.Fors, arenas.Matches, arenas.Barriers,
                arenas.Adaptations, entry, builder.Exports.ToImmutableArray(), isSession, arenas.TemplateClosures,
                builder.Concepts.ToImmutableArray())
            {
                UnresolvedImports = builder.UnresolvedImports.ToImmutableArray(),
                SessionDispatches = dispatches,
                SessionSnapshots = snapshots
            };
        }
    }

    private sealed class Arena(int length, string name)
    {
        private readonly bool[] live = new bool[length];
        public int[] Map { get; private set; } = [];
        public int Count { get; private set; }
        public bool Complete => Count == live.Length;

        public bool Mark(int id)
        {
            if ((uint)id >= (uint)live.Length)
                throw new MsyncException($"Invalid Typed HIR: {name} identity {id} is outside its arena.");
            if (live[id]) return false;
            live[id] = true;
            Count++;
            return true;
        }

        public void Number()
        {
            Map = new int[live.Length];
            int next = 0;
            for (int i = 0; i < live.Length; i++) Map[i] = live[i] ? next++ : -1;
        }

        public ImmutableArray<T> Copy<T>(IReadOnlyList<T> input, Func<T, T>? rewrite = null)
        {
            if (Complete && rewrite is null) return input is ImmutableArray<T> frozen ? frozen : input.ToImmutableArray();
            var result = ImmutableArray.CreateBuilder<T>(Count);
            for (int i = 0; i < live.Length; i++)
                if (live[i]) result.Add(rewrite is null ? input[i] : rewrite(input[i]));
            return result.MoveToImmutable();
        }
    }

    private sealed class Compaction(Source module, CompilationTrace? trace = null)
    {
        private readonly Arena nodes = new(module.Nodes.Count, "node");
        private readonly Arena literals = new(module.Literals.Count, "literal");
        private readonly Arena calls = new(module.Calls.Count, "call");
        private readonly Arena closures = new(module.Closures.Count, "closure");
        private readonly Arena templates = new(module.TemplateClosures.Count, "template closure");
        private readonly Arena scopes = new(module.Scopes.Count, "scope construction");
        private readonly Arena fors = new(module.Fors.Count, "for");
        private readonly Arena matches = new(module.Matches.Count, "match");
        private readonly Arena barriers = new(module.Barriers.Count, "barrier");
        private readonly Arena adaptations = new(module.Adaptations.Count, "function adaptation");
        private readonly Stack<HirNodeId> pending = new();
        private int edgeCount;

        private Arena[] Arenas => [nodes, literals, calls, closures, templates, scopes, fors, matches, barriers, adaptations];

        public HirSealingResult Run(bool includeMap)
        {
            if (trace is null) Mark();
            else trace.Run("compiler.hir.seal.reachability", this, static state => state.Mark());
            Arena[] arenas = Arenas;
            bool unchanged = arenas.All(arena => arena.Complete) && CanonicalEdges();
            if (unchanged && !includeMap && module.Frozen is { } frozen) return new(frozen, []);
            if (trace is null) foreach (var arena in arenas) arena.Number();
            else trace.Run("compiler.hir.seal.numbering", arenas, static rows =>
            { foreach (var arena in rows) arena.Number(); });
            ImmutableArray<HirNodeId> map = [];
            if (includeMap)
            {
                var nodeMap = ImmutableArray.CreateBuilder<HirNodeId>(nodes.Map.Length);
                foreach (int id in nodes.Map) nodeMap.Add(new(id));
                map = nodeMap.MoveToImmutable();
            }
            return new(unchanged && module.Frozen is { } original ? original : Materialize(), map);
        }

        private void Mark()
        {
            foreach (var function in module.Functions) { Add(function.Body); Captures(function.Captures); }
            foreach (var template in module.Templates) { Add(template.Body); Captures(template.Captures); }
            while (pending.TryPop(out var id)) Visit(module.Nodes[id.Value]);
            trace?.Metric("hir.nodes.scanned", nodes.Count);
            trace?.Metric("hir.nodes.input", module.Nodes.Count);
            trace?.Metric("hir.edges.live", edgeCount);
            trace?.Metric("hir.function.roots", module.Functions.Count);
            trace?.Metric("hir.template.roots", module.Templates.Count);
        }

        private bool CanonicalEdges()
        {
            int offset = 0;
            foreach (var node in module.Nodes)
            {
                if (node.Children.Start != offset) return false;
                offset += node.Children.Count;
            }
            return offset == module.Edges.Count;
        }

        private void Add(HirNodeId id)
        {
            if (nodes.Mark(id.Value)) pending.Push(id);
        }

        private void Captures(ImmutableArray<HirCapture> captures)
        {
            foreach (var capture in captures.AsSpan())
                if (capture.Mode == HirCaptureMode.Value) Add(capture.SourceValue);
        }

        private void Visit(HirNode node)
        {
            var children = node.Children;
            if (children.Start < 0 || children.Count < 0 || children.Start > module.Edges.Count - children.Count)
                throw new MsyncException("Invalid Typed HIR: live node child range is outside the edge arena.");
            edgeCount += children.Count;
            foreach (var child in module.Children(node)) Add(child);
            switch (node.Kind)
            {
                case HirKind.Literal: literals.Mark(node.Data); break;
                case HirKind.Call: calls.Mark(node.Data); break;
                case HirKind.Closure:
                    if (closures.Mark(node.Data)) Captures(module.Closures[node.Data].Captures);
                    break;
                case HirKind.TemplateClosure:
                    if (templates.Mark(node.Data)) Captures(module.TemplateClosures[node.Data].Captures);
                    break;
                case HirKind.Scope or HirKind.AllocateScope: scopes.Mark(node.Data); break;
                case HirKind.For: fors.Mark(node.Data); break;
                case HirKind.Match:
                    if (matches.Mark(node.Data)) MatchDependencies(module.Matches[node.Data]);
                    break;
                case HirKind.Barrier: barriers.Mark(node.Data); break;
                case HirKind.AdaptFunction: adaptations.Mark(node.Data); break;
            }
        }

        private void MatchDependencies(HirMatch match)
        {
            foreach (var arm in match.Arms)
            {
                Add(arm.Value);
                if (arm.Pattern.Kind == HirPatternKind.Literal) literals.Mark(arm.Pattern.Data);
            }
        }

        private HirNodeId Node(HirNodeId id) => new(nodes.Map[id.Value]);
        private ImmutableArray<HirCapture> RewriteCaptures(ImmutableArray<HirCapture> captures)
        {
            if (captures.IsDefaultOrEmpty) return captures;
            var result = ImmutableArray.CreateBuilder<HirCapture>(captures.Length);
            foreach (var capture in captures)
                result.Add(capture.Mode == HirCaptureMode.Value ? capture with { SourceValue = Node(capture.SourceValue) } : capture);
            return result.MoveToImmutable();
        }

        private HirModule Materialize()
        {
            if (trace is null) return Rewrite();
            return trace.MeasureDetailed("compiler.hir.freeze", this, static state => state.Rewrite(),
                metrics: static result => new Dictionary<string, ulong>
                {
                    ["hir.nodes.materialized"] = (ulong)result.Nodes.Length,
                    ["hir.edges.materialized"] = (ulong)result.Edges.Length,
                    ["hir.templates.materialized"] = (ulong)result.Templates.Length
                });
        }

        private HirModule Rewrite()
        {
            var edges = ImmutableArray.CreateBuilder<HirNodeId>(edgeCount);
            var rewrittenNodes = nodes.Copy(module.Nodes, node => RewriteNode(node, edges));
            var snapshots = module.SessionSnapshots?.Where(pair => !Node(pair.Key).IsNone)
                .ToDictionary(pair => Node(pair.Key), pair => pair.Value);
            return module.Materialize(new(rewrittenNodes, edges.MoveToImmutable(),
                [.. module.Functions.Select(function => function with { Body = Node(function.Body), Captures = RewriteCaptures(function.Captures) })],
                [.. module.Templates.Select(template => template with { Body = Node(template.Body), Captures = RewriteCaptures(template.Captures) })],
                literals.Copy(module.Literals), calls.Copy(module.Calls),
                closures.Copy(module.Closures, closure => closure with { Captures = RewriteCaptures(closure.Captures) }),
                templates.Copy(module.TemplateClosures, closure => closure with { Captures = RewriteCaptures(closure.Captures) }),
                scopes.Copy(module.Scopes), fors.Copy(module.Fors), matches.Copy(module.Matches, RewriteMatch),
                barriers.Copy(module.Barriers), adaptations.Copy(module.Adaptations)), snapshots);
        }

        private HirMatch RewriteMatch(HirMatch match) => new([.. match.Arms.Select(arm => arm with
        {
            Value = Node(arm.Value),
            Pattern = arm.Pattern.Kind == HirPatternKind.Literal
                ? arm.Pattern with { Data = literals.Map[arm.Pattern.Data] } : arm.Pattern
        })]);

        private HirNode RewriteNode(HirNode node, ImmutableArray<HirNodeId>.Builder edges)
        {
            var children = new HirEdgeRange(edges.Count, node.Children.Count);
            foreach (var child in module.Children(node)) edges.Add(Node(child));
            int data = node.Kind switch
            {
                HirKind.Literal => literals.Map[node.Data],
                HirKind.Call => calls.Map[node.Data],
                HirKind.Closure => closures.Map[node.Data],
                HirKind.TemplateClosure => templates.Map[node.Data],
                HirKind.Scope or HirKind.AllocateScope => scopes.Map[node.Data],
                HirKind.For => fors.Map[node.Data],
                HirKind.Match => matches.Map[node.Data],
                HirKind.Barrier => barriers.Map[node.Data],
                HirKind.AdaptFunction => adaptations.Map[node.Data],
                _ => node.Data
            };
            return node with { Children = children, Data = data };
        }
    }
}
