using Msync.Core.Hpir;

namespace Msync.Runtime.Hpir;

internal static unsafe partial class HpirFuture
{
    internal static bool HasPendingSessionDependency(nint pointer) => pointer != 0
        && ((Header*)pointer)->Operation is not (HpirFutureOperation.Ready or HpirFutureOperation.HostNumber
            or HpirFutureOperation.HostBool or HpirFutureOperation.GuestNumber
            or HpirFutureOperation.ProcessExit or HpirFutureOperation.ProcessSuccess);

    internal sealed class SessionRetention(HpirWork owner)
    {
        private readonly HashSet<nint> visited = [];
        private readonly Stack<(nint Address, bool Text)> pending = [];

        internal int Roots { get; private set; }
        internal int ScalarNodes { get; private set; }
        internal int TextNodes { get; private set; }
        internal int SharedNodes { get; private set; }
        internal int ReadyNodes { get; private set; }
        internal int OpaqueNodes { get; private set; }
        internal int Inputs { get; private set; }
        internal int FileReads { get; private set; }

        internal void Retain(nint root)
        {
            ++Roots;
            Push(root, text: false);
            while (pending.TryPop(out var node))
            {
                if (!visited.Add(node.Address)) { ++SharedNodes; continue; }
                if (node.Text) RetainText(node.Address);
                else RetainScalar(node.Address);
            }
        }

        private void Push(nint pointer, bool text)
        {
            if (pointer != 0) pending.Push((pointer, text));
        }

        private void RetainScalar(nint pointer)
        {
            var header = (Header*)pointer;
            HpirFutureOperation operation = header->Operation;
            if (operation == HpirFutureOperation.Ready) { ++ReadyNodes; return; }
            ++ScalarNodes;
            if (operation is HpirFutureOperation.TextIsNull or HpirFutureOperation.TextParseNumber or HpirFutureOperation.TextParseBool)
            {
                Push(header->Left, text: true);
                return;
            }
            if (operation is HpirFutureOperation.HostNumber or HpirFutureOperation.HostBool or HpirFutureOperation.GuestNumber
                or HpirFutureOperation.ProcessExit or HpirFutureOperation.ProcessSuccess) return;
            if (operation is not (>= HpirFutureOperation.Add and <= HpirFutureOperation.BoolNotEqual
                or HpirFutureOperation.MathNumber or HpirFutureOperation.MathBool or HpirFutureOperation.MathTriple
                or HpirFutureOperation.ScalarIsNull))
            {
                ++OpaqueNodes;
                return;
            }
            Push(header->Left, text: false);
            Push(header->Right, text: false);
            if (operation == HpirFutureOperation.MathTriple) Push(((MathTriple*)pointer)->ThirdDependency, text: false);
        }

        private void RetainText(nint pointer)
        {
            var cell = (HpirTextCompletion*)pointer;
            if (cell->Kind == HpirTextCompletionKind.Ready) { ++ReadyNodes; return; }
            ++TextNodes;
            if (cell->Kind is HpirTextCompletionKind.Input or HpirTextCompletionKind.FileRead)
            {
                if (!owner.RetainTextRead(cell->Job, pointer)) return;
                if (cell->Kind == HpirTextCompletionKind.Input) ++Inputs;
                else ++FileReads;
                return;
            }
            if (cell->Kind == HpirTextCompletionKind.Concat)
            {
                var concat = (HpirTextConcat*)pointer;
                if ((cell->Job & 1) != 0) Push(cell->Dependency, text: true);
                if ((cell->Job & 2) != 0) Push(concat->Right, text: true);
                return;
            }
            if (cell->Kind is not (HpirTextCompletionKind.ProcessStdout or HpirTextCompletionKind.ProcessStderr)) ++OpaqueNodes;
        }
    }
}
