using System.Runtime.CompilerServices;

namespace Msync.Runtime.Hpir;

internal sealed unsafe partial class HpirHeap
{
    internal SessionReferenceLease BeginSessionReferences() => new(this);

    internal readonly ref struct SessionReferenceLease(HpirHeap owner)
    {
        public void Dispose()
        {
            // Publication can allocate after this read-only walk. Never carry
            // its allocation snapshot into the next collector's owner lookup.
            owner.slabsIndexed = owner.objectsIndexed = false;
            owner.indexedObjects = 0;
        }
    }

    internal nint ResolveSessionOwner(nint address)
    {
        if (address == 0) return 0;
        nuint pointer = (nuint)address;
        if (!objectsIndexed)
        {
            if (!slabsIndexed) IndexSlabs();
            if (!BelongsToSlab(pointer)) return 0;
            IndexObjects();
        }
        int index = Nearest(pointer, slabCount, indexedObjects);
        if (index < slabCount) return 0;
        nuint candidate = pointerIndex[index];
        return pointer - candidate <= ((Block*)candidate - 1)->Size - HeaderBytes ? (nint)candidate : 0;
    }

    internal (int Count, nuint Stride) SessionElements(nint owner)
    {
        Block* block = (Block*)owner - 1;
        return (block->Count < 0 ? 1 : block->Count, Stride(layouts[block->Layout]));
    }

    internal long PushSessionReferences(nint owner, Stack<nint> pending)
    {
        Block* block = (Block*)owner - 1;
        var shape = layouts[block->Layout];
        int exact = shape.PointerOffsets.Count, borrowed = shape.BorrowOffsets.Count;
        if ((exact | borrowed) == 0) return 0;
        var (count, stride) = SessionElements(owner);
        byte* data = (byte*)owner;
        for (int item = 0; item < count; ++item, data += stride)
        {
            for (int field = 0; field < exact; ++field)
            {
                nint pointer = Unsafe.ReadUnaligned<nint>(data + shape.PointerOffsets[field]);
                if (pointer != 0) pending.Push(pointer);
            }
            for (int field = 0; field < borrowed; ++field)
            {
                nint pointer = Unsafe.ReadUnaligned<nint>(data + shape.BorrowOffsets[field]);
                if (pointer != 0) pending.Push(pointer);
            }
        }
        return ((long)exact + borrowed) * count;
    }
}
