using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Msync.Runtime.Hpir;

internal sealed unsafe partial class HpirHeap
{
    private nuint* pointerIndex;
    private int pointerIndexCapacity, indexedObjects;
    private bool slabsIndexed, objectsIndexed;
    private long borrowCandidates, borrowMatches;
    // Bound the *whole collection's* prefix work; dense interiors then use the normal index.
    internal const int PrefixBudget = 32;
    private int prefixHeaders, prefixMatches, prefixAttempts;
    private BorrowIndexReason borrowIndexReason;
    internal enum BorrowIndexReason : byte { None, SmallHeap, DistantPointer, PrefixBudgetSpent }

    private nuint borrowedBase, borrowedExtent;
    private int borrowedIndex;
    private long borrowCacheHits, borrowAdjacentHits, borrowAdjacentSlowMarks;
    // Entries denote validated owners already marked in this collection.
    private const int BorrowOwnerCacheCapacity = 32;
    private BorrowOwnerCache borrowOwners;
    private long borrowOwnerProbes, borrowOwnerHits, borrowOwnerEvictions, borrowOwnerSearches;

    private struct BorrowOwner
    {
        internal nuint Base, Extent;
        internal int Index;
    }

    [InlineArray(BorrowOwnerCacheCapacity)]
    private struct BorrowOwnerCache
    {
        private BorrowOwner first;
    }

    // Generic by-location values can refer to a heap interior or a caller's stack.
    // Resolve only at collection; no side table is written by allocation or ordinary stores.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool MarkBorrow(nint address)
    {
        if (address == 0) return false;
        ++borrowCandidates;
        nuint pointer = (nuint)address;
        if (pointer - borrowedBase <= borrowedExtent)
        {
            ++borrowMatches;
            ++borrowCacheHits;
            return false;
        }
        int next = borrowedIndex + 1;
        if (borrowedBase != 0 && next < slabCount + indexedObjects)
        {
            nuint candidate = pointerIndex[next];
            Block* block = (Block*)candidate - 1;
            nuint header = block->Extent;
            nuint extent = (header & ~(Alignment - 1)) - HeaderBytes;
            if (pointer - candidate <= extent)
            {
                if ((header & NoTrace) == 0) return MarkAdjacent(candidate, extent, next);
                ++borrowMatches;
                bool marked = (header & Marked) == 0;
                if (marked) block->Extent = header | Marked;
                borrowedBase = candidate;
                borrowedExtent = extent;
                borrowedIndex = next;
                ++borrowCacheHits;
                ++borrowAdjacentHits;
                return marked;
            }
        }
        return FindBorrowOwner(pointer);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool MarkAdjacent(nuint candidate, nuint extent, int index)
    {
        ++borrowMatches;
        bool marked = Mark((nint)candidate);
        borrowedBase = candidate;
        borrowedExtent = extent;
        borrowedIndex = index;
        ++borrowCacheHits;
        ++borrowAdjacentHits;
        ++borrowAdjacentSlowMarks;
        return marked;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool FindBorrowOwner(nuint pointer)
    {
        if (!objectsIndexed)
        {
            if (!slabsIndexed) IndexSlabs();
            Slab* slab = ContainingSlab(pointer);
            if (slab == null) return false;
            if (slabCount <= 2) borrowIndexReason = BorrowIndexReason.SmallHeap;
            else if (prefixHeaders == PrefixBudget) borrowIndexReason = BorrowIndexReason.PrefixBudgetSpent;
            else if (pointer - (nuint)Data(slab) > PrefixBudget * MinBlockBytes)
                borrowIndexReason = BorrowIndexReason.DistantPointer;
            else if (TryPrefixOwner(slab, pointer, out bool retained)) return retained;
            else borrowIndexReason = BorrowIndexReason.PrefixBudgetSpent;
            IndexObjects();
        }

        // Mix aligned positions to avoid collisions between repeated allocation strides.
        int slot = (int)(((pointer >> 4) ^ (pointer >> 10)) & (BorrowOwnerCacheCapacity - 1));
        ref BorrowOwner cached = ref borrowOwners[slot];
        ++borrowOwnerProbes;
        if (pointer - cached.Base <= cached.Extent)
        {
            borrowedBase = cached.Base;
            borrowedExtent = cached.Extent;
            borrowedIndex = cached.Index;
            ++borrowMatches;
            ++borrowCacheHits;
            ++borrowOwnerHits;
            return false;
        }
        ++borrowOwnerSearches;
        int index = Nearest(pointer, slabCount, indexedObjects);
        if (index < slabCount) return false;
        nuint baseAddress = pointerIndex[index];
        // The aligned extent includes padding and one-past, but not the next object's payload.
        if (pointer - baseAddress > ((Block*)baseAddress - 1)->Size - HeaderBytes) return false;
        borrowMatches++;
        bool markedOwner = Mark((nint)baseAddress);
        borrowedBase = baseAddress;
        borrowedExtent = ((Block*)baseAddress - 1)->Size - HeaderBytes;
        borrowedIndex = index;
        if (cached.Base != 0 && cached.Base != baseAddress) ++borrowOwnerEvictions;
        cached = new() { Base = borrowedBase, Extent = borrowedExtent, Index = index };
        return markedOwner;
    }

    private void IndexSlabs()
    {
        EnsurePointerIndex(slabCount);
        Span<nuint> slabs = new(pointerIndex, slabCount);
        int index = 0;
        for (Slab* slab = head; slab != null; slab = slab->Next) slabs[index++] = (nuint)slab;
        slabs.Sort();
        slabsIndexed = true;
    }

    private bool TryPrefixOwner(Slab* slab, nuint pointer, out bool retained)
    {
        retained = false;
        byte* cursor = Data(slab);
        ++prefixAttempts;
        while (prefixHeaders < PrefixBudget)
        {
            ++prefixHeaders;
            Block* block = (Block*)cursor;
            cursor += block->Size;
            if ((nuint)cursor < pointer) continue;
            if ((block->Extent & Free) != 0 || pointer < (nuint)(block + 1)) return true;
            ++borrowMatches;
            ++prefixMatches;
            retained = Mark((nint)(block + 1));
            return true;
        }
        return false;
    }

    private bool BelongsToSlab(nuint pointer) => ContainingSlab(pointer) != null;

    private Slab* ContainingSlab(nuint pointer)
    {
        int index = Nearest(pointer, 0, slabCount);
        if (index < 0) return null;
        Slab* slab = (Slab*)pointerIndex[index];
        nuint offset = pointer - (nuint)slab;
        return offset >= SlabHeaderBytes + HeaderBytes && offset <= SlabHeaderBytes + slab->Used ? slab : null;
    }

    private void IndexObjects()
    {
        // Slabs are ordered, and extent headers are walked in address order within each slab.
        int index = slabCount;
        for (int i = 0; i < slabCount; i++)
        {
            Slab* slab = (Slab*)pointerIndex[i];
            byte* data = Data(slab);
            byte* end = data + slab->Used;
            for (byte* cursor = data; cursor < end;)
            {
                Block* block = (Block*)cursor;
                cursor += block->Size;
                if ((block->Extent & Free) != 0) continue;
                EnsurePointerIndex(checked(index + 1));
                pointerIndex[index++] = (nuint)(block + 1);
            }
        }
        indexedObjects = index - slabCount;
        objectsIndexed = true;
    }

    private int Nearest(nuint address, int start, int count)
    {
        int lo = start, hi = start + count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (pointerIndex[mid] <= address) lo = mid + 1;
            else hi = mid;
        }
        return lo - 1;
    }

    private void EnsurePointerIndex(int needed)
    {
        if (needed <= pointerIndexCapacity) return;
        int capacity = Math.Max(needed, Math.Max(64, checked(pointerIndexCapacity * 2)));
        pointerIndex = (nuint*)NativeMemory.Realloc(pointerIndex, (nuint)capacity * (nuint)sizeof(nuint));
        pointerIndexCapacity = capacity;
    }

    private void ResetPointerIndex()
    {
        if (objectsIndexed) borrowOwners = default;
        slabsIndexed = objectsIndexed = false;
        indexedObjects = 0;
        prefixHeaders = prefixMatches = prefixAttempts = 0;
        borrowIndexReason = BorrowIndexReason.None;
        borrowCandidates = borrowMatches = 0;
        borrowedBase = borrowedExtent = 0;
        borrowedIndex = 0;
        borrowCacheHits = borrowAdjacentHits = borrowAdjacentSlowMarks = 0;
        borrowOwnerProbes = borrowOwnerHits = borrowOwnerEvictions = borrowOwnerSearches = 0;
    }
}
