using System.Collections.Immutable;
using Msync.Compiler.Syntax;
using Msync.Core;
using Msync.Core.Hpir;
using Msync.Compiler.Semantics;
using Msync.Hir;

namespace Msync.Compiler.Session;

// Semantic generations own declarations and facts; the lowering session owns
// physical slots. A pending generation is published only after execution reports
// which exported locations were actually initialized.
internal sealed partial class SemanticSession(string sourceName, int optimization)
{
    private readonly HirBuilder workspace = new();
    private readonly LlvmHirLoweringSession lowering = new();
    private readonly SemanticInstanceCache instances = new();
    private BoundProgram? accepted;
    private SemanticContext? facts;
    private PendingSubmission? pending;
    private SemanticObservationView? descriptions;
    private SemanticObservationBuilder.SessionIndex? descriptionIndex;
    private int descriptionNodes;
    private SemanticSessionSites? acceptedSites;
    private SemanticSessionDispatch dispatches = new();

    private sealed record PendingSubmission(BoundProgram Program, SemanticContext Facts,
        HirLoweringLayout Layout, SemanticSessionDispatch Dispatches);

    public IReadOnlyCollection<string> BindingNames => accepted?.Exports.Keys.ToArray() ?? [];

    public HpirSessionSubmission CompilePhysical(string source, Document? document = null, CompilationTrace? trace = null,
        string? sourceIdentity = null)
    {
        using var transaction = workspace.BeginTransaction();
        using var additions = instances.BeginAdditions();
        BoundProgram bound = Compiler.Bind(Binder(), source, sourceIdentity ?? sourceName, document, trace);
        SemanticSessionDispatch nextDispatches = dispatches.Fork();
        SemanticAnalyzer analyzer = new(bound, codeCache: instances, sessionDispatch: nextDispatches);
        HirModule module = Compiler.Analyze(analyzer, facts, trace);
        LlvmHirLoweringResult graph = trace is null ? lowering.LowerPhysical(module, bound.SessionShadows, null)
            : trace.MeasureDetailed("compiler.lower", (lowering, module, shadows: bound.SessionShadows, trace),
                static state => state.lowering.LowerPhysical(state.module, state.shadows, state.trace),
                metrics: static lowered => new Dictionary<string, ulong>
                {
                    ["functions"] = (ulong)lowered.SourceFunctions.Count,
                    ["blocks"] = (ulong)lowered.Module.Functions.Sum(function => function.BasicBlocks.Count),
                    ["instructions"] = (ulong)lowered.Module.Functions.Sum(function => function.BasicBlocks.Sum(block => block.Instructions.Count)),
                    ["types"] = (ulong)lowered.Types.Count,
                    ["layouts"] = (ulong)lowered.Layouts.Count,
                    ["session.cells"] = (ulong)lowered.SessionCells.Count
                });
        graph = Compiler.OptimizeLlvm(graph, optimization, trace);
        Compiler.PrepareOptimizedHpirGraph(graph, optimization, trace);
        var retirements = PlanRetirements(bound, graph.SessionGeneration!, trace);
        var (submission, layout) = lowering.EmitPhysical(graph, trace);
        pending = new(bound, analyzer.FinalState, layout, nextDispatches);
        additions.Commit();
        transaction.Commit();
        return submission with
        {
            Program = submission.Program with { OptimizationLevel = optimization },
            Retirements = retirements
        };
    }

    private List<HpirSessionRetirement>? PlanRetirements(BoundProgram bound, LlvmHirLoweringSession.Generation generation,
        CompilationTrace? trace)
    {
        if (accepted is null || generation.ShadowPaths is null) return null;
        return trace is null ? Retirements(bound, generation) :
            trace.MeasureDetailed("compiler.session.retirement_plan", (owner: this, bound, generation),
                static state => state.owner.Retirements(state.bound, state.generation),
                metrics: static plan => new Dictionary<string, ulong> { ["roots.candidates"] = (ulong)(plan?.Count ?? 0) });
    }

    private List<HpirSessionRetirement>? Retirements(BoundProgram bound, LlvmHirLoweringSession.Generation generation)
    {
        List<HpirSessionRetirement>? result = null;
        foreach (var (name, previous) in bound.SessionShadows)
        {
            if (!accepted!.Exports.TryGetValue(name, out var visible) || previous != visible
                || generation.CapturedRoots.Contains(previous)
                || workspace.Locations[previous.Value].Kind == HirLocationKind.Import) continue;
            int replacement = generation.Roots[bound.Exports[name]].Slot;
            int old = generation.Roots[previous].Slot;
            var path = generation.ShadowPaths!.FirstOrDefault(path => path[0] == replacement);
            (result ??= []).Add(new(old, path is null ? [replacement] : [.. path.Where(slot => slot != old)]));
        }
        return result;
    }

    internal string? SourceText(string identity)
    {
        for (int i = workspace.Sources.Count - 1; i >= 0; --i)
            if (workspace.Sources[i].Name == identity)
                return workspace.Sources[i].Text;
        return null;
    }

    internal SemanticEditorResult AnalyzeEditor(string source, Document? document = null,
        CompilationTrace? trace = null)
    {
        using var transaction = workspace.BeginTransaction();
        using var additions = instances.BeginAdditions();
        BoundProgram bound = Compiler.Bind(Binder(observations: true, editorMode: true), source, sourceName, document, trace);
        SemanticObservationBuilder observations = new(bound);
        SourceDiagnostic? diagnostic = bound.Diagnostics.FirstOrDefault();
        SemanticAnalyzer analyzer = new(bound, observations, instances, dispatches.Fork()) { Trace = trace?.Detail };
        try { analyzer.AnalyzeForEditor(facts); }
        catch (CompileException error)
        {
            diagnostic ??= error.Diagnostic;
        }
        return new(observations.Freeze(), diagnostic);
    }

    public IReadOnlyList<SemanticMember> DescribeBindings(CompilationTrace? trace = null)
    {
        if (accepted is null || facts is null) return [];
        descriptions ??= SemanticObservationBuilder.DescribeSession(accepted, facts,
            descriptionIndex ??= new(), descriptionNodes, trace?.Detail);
        EditorSemanticIndex index = new(descriptions, trace: trace?.Detail);
        return trace?.Detail is not { } detail ? index.At(0).Bindings
            : detail.MeasureDetailed("compiler.session.describe.bindings", index, static current => current.At(0).Bindings,
                metrics: static result => new Dictionary<string, ulong> { ["bindings"] = (ulong)result.Count });
    }

    public IReadOnlyList<SemanticMember> DescribeConcepts(CompilationTrace? trace = null)
    {
        if (accepted is null || facts is null) return [];
        descriptions ??= SemanticObservationBuilder.DescribeSession(accepted, facts,
            descriptionIndex ??= new(), descriptionNodes, trace?.Detail);
        EditorSemanticIndex index = new(descriptions);
        return trace?.Detail is not { } detail ? index.ConceptsAt(0)
            : detail.MeasureDetailed("compiler.session.describe.concepts", index, static current => current.ConceptsAt(0),
                metrics: static result => new Dictionary<string, ulong> { ["concepts"] = (ulong)result.Count });
    }

    public void AcceptSubmission(Func<int, HpirSessionValue?> observe, CompilationTrace? trace = null)
    {
        if (pending is not { } submission) return;
        accepted = submission.Program;
        dispatches = submission.Dispatches;
        acceptedSites = new(accepted, submission.Layout);
        facts = submission.Facts.QueryFork();
        var readyInputs = RefreshPhysical(submission.Layout, observe, trace);
        lowering.AcceptInputStorage(readyInputs, trace);
        facts.DetachFacts();
        pending = null;
        descriptions = null;
        descriptionNodes = workspace.Nodes.Count;
    }

    public void ReconcileSubmission(Func<int, bool> initialized, Func<int, HpirSessionValue?> observe,
        CompilationTrace? trace = null)
    {
        if (pending is not { } submission) return;
        var exports = accepted?.Exports ?? ImmutableDictionary<string, HirLocationId>.Empty;
        foreach (var shadow in submission.Program.SessionShadows)
            Admit(shadow.Name, shadow.Location);
        foreach (var (name, location) in submission.Program.Exports)
            Admit(name, location);
        accepted = submission.Program;
        dispatches = submission.Dispatches;
        accepted.Exports = exports;
        dispatches.Reconcile();
        acceptedSites = new(accepted, submission.Layout);
        facts = submission.Facts.QueryFork();
        var readyInputs = RefreshPhysical(submission.Layout, observe, trace);
        lowering.AcceptInputStorage(readyInputs, trace);
        facts.DetachFacts();
        pending = null;
        descriptions = null;
        descriptionNodes = workspace.Nodes.Count;

        void Admit(string name, HirLocationId location)
        {
            if (exports.TryGetValue(name, out var prior) && prior == location) return;
            if (submission.Layout.Locations.TryGetValue(new(submission.Program.Entry, location), out int slot)
                && initialized(slot)) exports = exports.SetItem(name, location);
        }
    }

    private IReadOnlySet<int>? RefreshPhysical(HirLoweringLayout layout, Func<int, HpirSessionValue?> resolve, CompilationTrace? trace)
    {
        if (trace?.Detail is not { } detail) return RefreshPhysicalCore(layout, resolve, null);
        return detail.Measure("compiler.session.observe_physical", (owner: this, layout, resolve, detail),
            static work => work.owner.RefreshPhysicalCore(work.layout, work.resolve, work.detail));
    }

    private IReadOnlySet<int>? RefreshPhysicalCore(HirLoweringLayout layout, Func<int, HpirSessionValue?> resolve, CompilationTrace? trace)
    {
        BoundProgram program = accepted!;
        SemanticContext context = facts!;
        List<(HirLocationId Location, HpirSessionValue Value)>? references = null;
        int scalars = 0, callables = 0, snapshots = 0;
        HashSet<int>? readyInputs = null;
        foreach (HirLocationId location in program.Exports.Values)
        {
            if (!layout.Locations.TryGetValue(new(program.Entry, location), out int slot)
                || resolve(slot) is not { } value) continue;
            if (value.InputReadyStorage) (readyInputs ??= []).Add(slot);
            if (value.Kind is TypeKind.Function or TypeKind.Scope)
                (references ??= []).Add((location, value));
            else if (value.Kind == TypeKind.Range)
            {
                if (context.Values.TryGetValue(location, out var range))
                    context.Values[location] = range with { SessionSnapshot = value.Snapshot };
                if (value.Snapshot.HasValue) ++snapshots;
            }
            else
            {
                context.Values[location] = ReadScalar(program, value);
                ++scalars;
            }
        }
        trace?.Metric("scalars", scalars);
        trace?.Metric("range.snapshots", snapshots);
        if (references is null) return readyInputs;
        ScopeRecovery? recovery = null;
        foreach (var (location, observed) in references)
        {
            SemanticValue hint = context.Values.GetValueOrDefault(location)
                ?? new(program.Hir.Locations[location.Value].StorageType, HirNodeId.None);
            SemanticValue current;
            if (observed.Scope is { } scope)
            {
                recovery ??= new(program, context, acceptedSites!,
                    (prior, value) => ReadCallable(layout, prior, value));
                current = recovery.Read(hint, scope);
            }
            else
            {
                current = ReadCallable(layout, hint, observed);
                dispatches.ObserveRoot(location, hint, current);
                ++callables;
            }
            context.Values[location] = current;
        }
        trace?.Metric("callables", callables);
        trace?.Metric("scope.instances", recovery?.Count ?? 0);
        trace?.Metric("scope.fields", recovery?.Fields ?? 0);
        return readyInputs;
    }

    private SemanticValue ReadCallable(HirLoweringLayout layout, SemanticValue hint, HpirSessionValue observed)
    {
        BoundProgram program = accepted!;
        SemanticContext context = facts!;
        SemanticCallable actual;
        if (observed.Text is { } native) actual = new(NativeName: native);
        else
        {
            int code = checked((int)observed.Bits - 1);
            if (!layout.Callables.TryGetValue(code, out var identity))
                throw new InvalidOperationException("A retained HPIR function has no producer-owned callable identity.");
            HirTemplateId? template = identity.IsTemplate ? new(identity.Value) : program.Hir.Functions[identity.Value].Template;
            if (template is null) return hint;
            var prior = hint.Callables.IsDefaultOrEmpty ? null : hint.Callables.FirstOrDefault(item => item.Template == template);
            var definition = program.Hir.Templates[template.Value.Value];
            var captures = ImmutableArray.CreateBuilder<SemanticCapture>(definition.Captures.Length);
            for (int index = 0; index < definition.Captures.Length; ++index)
            {
                var capture = definition.Captures[index];
                var previous = prior is not null && !prior.Captures.IsDefaultOrEmpty && index < prior.Captures.Length
                    ? prior.Captures[index] : null;
                HirLocationId source = previous?.Source ?? capture.SourceLocation;
                SemanticValue value = context.Values.GetValueOrDefault(source) ?? previous?.Value
                    ?? new(program.Hir.Locations[source.Value].StorageType, HirNodeId.None);
                captures.Add(new(source, value, capture.Mode));
            }
            actual = new(template, Captures: captures.ToImmutable(), RuntimeIdentity: identity);
        }
        return new(program.Hir.Type(TypeRef.Function), HirNodeId.None, Callables: [actual]);
    }

    private SourceBinder Binder(bool observations = false, bool editorMode = false) => accepted is null
        ? new(workspace, observations: observations, editorMode: editorMode, isSession: true)
        : new(accepted, observations: observations, editorMode: editorMode);
}
