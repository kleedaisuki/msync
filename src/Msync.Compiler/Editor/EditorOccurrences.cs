using System.Collections;
using Msync.Core;
using SourceSpan = Msync.Compiler.Syntax.SourceSpan;

namespace Msync.Compiler;

public readonly record struct EditorTokenRole(SourceSpan Span, string Role);

// Keep semantic presentation on demand. Diagnostics have no reason to format
// every signature, and highlighting needs roles rather than member trees.
internal sealed class EditorOccurrences : IReadOnlyList<SemanticOccurrence>
{
    private readonly EditorSyntaxIndex syntax;
    private readonly EditorSemanticIndex contexts;
    private readonly Lazy<IReadOnlyList<SemanticOccurrence>> all;

    internal EditorOccurrences(EditorSyntaxIndex syntax, EditorSemanticIndex contexts)
    {
        this.syntax = syntax;
        this.contexts = contexts;
        all = new(() => Project());
    }

    public int Count => all.Value.Count;
    public SemanticOccurrence this[int index] => all.Value[index];
    public IEnumerator<SemanticOccurrence> GetEnumerator() => all.Value.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    internal SemanticOccurrence? At(int offset)
    {
        SemanticOccurrence? selected = null;
        foreach (var occurrence in syntax.Occurrences)
            if (Contains(occurrence.Span)) Select(occurrence);
        foreach (var occurrence in contexts.Occurrences(Contains)) Select(occurrence);
        return selected is null ? null : Present(selected);

        bool Contains(SourceSpan span) => span.Start <= offset && offset < span.End;

        void Select(SemanticOccurrence candidate)
        {
            // Semantic entries replace the lexical entry at the same span.
            // Equal-length overlapping spans retain the full projection's start ordering.
            if (selected is null || candidate.Span.Length < selected.Span.Length
                || candidate.Span.Length == selected.Span.Length && candidate.Span.Start <= selected.Span.Start)
                selected = candidate;
        }
    }

    internal IReadOnlyList<EditorTokenRole> TokenRoles()
    {
        Dictionary<SourceSpan, string> roles = [];
        foreach (var item in syntax.Occurrences)
            if (item.SemanticRole is "function" or "type" || item.Type is "Object" or "Object?")
                roles[item.Span] = item.SemanticRole;
        foreach (var (span, role) in contexts.TokenRoles())
            if (role is null) roles.Remove(span);
            else roles[span] = role;
        return roles.Select(pair => new EditorTokenRole(pair.Key, pair.Value)).ToArray();
    }

    private SemanticOccurrence Present(SemanticOccurrence occurrence)
    {
        if (occurrence.Type != "Type" || occurrence.SemanticRole != "type"
            || LanguageTypes.TryResolve(occurrence.Signature, out _)) return occurrence;
        var concept = contexts.ConceptsAt(occurrence.Span.Start).Concat(EditorCompiler.StandardConceptBindings)
            .FirstOrDefault(item => item.Name == occurrence.Signature || item.Signature == occurrence.Signature);
        return concept is null ? occurrence : occurrence with
        { Signature = concept.Signature, Description = concept.Description, Members = concept.Members };
    }

    private IReadOnlyList<SemanticOccurrence> Project()
    {
        var occurrences = syntax.Occurrences.ToDictionary(item => item.Span);
        foreach (var occurrence in contexts.Occurrences()) occurrences[occurrence.Span] = occurrence;
        foreach (var (span, occurrence) in occurrences.ToArray())
        {
            var presented = Present(occurrence);
            if (!ReferenceEquals(presented, occurrence)) occurrences[span] = presented;
        }
        return occurrences.Values.OrderBy(item => item.Span.Start).ThenBy(item => item.Span.Length).ToArray();
    }
}
