using Msync.Core.Native;
using Msync.Compiler.Syntax;
using Msync.Core;
using System.Collections;
using SourceSpan = Msync.Compiler.Syntax.SourceSpan;

namespace Msync.Compiler;

public enum EditorReceiverKind { Member, PathJoin }
public sealed record EditorContext(IReadOnlyList<SemanticMember> Bindings, SemanticMember? Receiver,
    EditorReceiverKind ReceiverKind = EditorReceiverKind.Member, NativeConnection? PhysicalEndpoint = null, bool HasPhysicalOwner = false)
{
    internal bool BindingsProjected => Bindings is not DeferredBindings deferred || deferred.IsValueCreated;
    public bool IsTypePosition { get; init; }
    public bool CanDeclareAssociatedType { get; init; }
    public bool IsGlobalImport { get; init; }
}

internal sealed class DeferredBindings(Func<IReadOnlyList<SemanticMember>> build) : IReadOnlyList<SemanticMember>
{
    private readonly Lazy<IReadOnlyList<SemanticMember>> members = new(build);
    internal bool IsValueCreated => members.IsValueCreated;
    public int Count => members.Value.Count;
    public SemanticMember this[int index] => members.Value[index];
    public IEnumerator<SemanticMember> GetEnumerator() => members.Value.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

internal readonly record struct EditorPathFlowStart(int Selections, int Leaves);
