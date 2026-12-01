// SPDX-License-Identifier: Apache-2.0 WITH LLVM-exception
// LLVM a55e64432a516fd6507d3ecfba7407cfe425f940: Value.h use-list iteration.
namespace Msync.Core.Llvm;

public abstract partial class LlvmValue
{
    internal UseRange UseEdges => new(this);

    internal readonly struct UseRange(LlvmValue value)
    {
        public UseEnumerator GetEnumerator() => new(value);
    }

    internal struct UseEnumerator(LlvmValue value) : IDisposable
    {
        private byte state;
        public LlvmUse Current { get; private set; } = null!;

        public bool MoveNext()
        {
            if (state == 2) return false;
            // Read the head lazily and the yielded edge's Next only when resumed, as the public iterator does.
            LlvmUse? next = state == 0 ? value.FirstUse : Current.Next;
            state = next is null ? (byte)2 : (byte)1;
            if (next is null) return false;
            Current = next;
            return true;
        }

        public void Dispose() => state = 2;
    }
}
