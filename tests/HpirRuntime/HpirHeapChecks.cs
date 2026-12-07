using System.Runtime.CompilerServices;
using Msync.Core.Hpir;
using Msync.Runtime.Hpir;

internal static unsafe class HpirHeapChecks
{
    internal static void Run()
    {
        using var heap = new HpirHeap(
        [
            new(16, 8, [0]),
            new HpirLayout(9, 8, []) { BorrowOffsets = [1] },
            new(16, 16, []),
            new(128 * 1024, 16, [])
        ]);
        CheckGraph(heap);
        CheckPressure(heap);
        CheckBorrowCache();
        CheckBorrowOwnerCache();
        CheckLeafMarks();
        CheckOffsetBackends();
        CheckAdjacentRetention();
        CheckPrefixAndRandomOwners();
        Console.WriteLine("HPIR guest heap: exact/transitive and borrowed roots, coalesced reuse, slab pressure and release passed.");
    }

    private static void CheckPrefixAndRandomOwners()
    {
        const int length = 9000;
        using var heap = new HpirHeap([new(17, 8, [])]);
        var pointers = new nint[length];
        for (int i = 0; i < length; ++i)
        {
            pointers[i] = heap.Allocate(0).Address;
            *(int*)pointers[i] = i;
        }
        Require(heap.MarkBorrow(pointers[0] + 32) && !heap.MarkBorrow(pointers[0] + 33)
            && heap.MarkBorrow(pointers[1] + 31) && !heap.MarkBorrow(pointers[1])
            && heap.Mark(pointers[2]) && !heap.MarkBorrow(pointers[2] + 7),
            "prefix resolves interior/padding/one-past, rejects the header, and observes exact marking");
        foreach (nint value in pointers) heap.Mark(value);
        var sparse = heap.Collect();
        Require(sparse.IndexedObjects == 0 && sparse.PrefixMatches == 4 && sparse.PrefixHeaders <= HpirHeap.PrefixBudget
            && sparse.IndexReason == HpirHeap.BorrowIndexReason.None, "sparse owner queries used only bounded prefix work");

        var retained = new bool[length];
        var random = new Random(7331);
        for (int i = 0; i < length * 3; ++i)
        {
            int id = random.Next(length), displacement = random.Next(40);
            bool live = displacement <= 32;
            bool expected = live && !retained[id];
            if (live) retained[id] = true;
            Require(heap.MarkBorrow(pointers[id] + displacement) == expected, "random owner interval or mark identity");
        }
        var result = heap.Collect();
        Require(result.LiveObjects == retained.Count(live => live) && result.IndexedObjects == length
            && result.PrefixHeaders <= HpirHeap.PrefixBudget && result.IndexReason != HpirHeap.BorrowIndexReason.None,
            "high-cardinality random owners retain exactly their reachable allocations using the full index");
        for (int i = 0; i < length; ++i)
            if (retained[i]) Require(*(int*)pointers[i] == i, "randomly retained payload");
            else Require(!heap.MarkBorrow(pointers[i]), "free or released extents cannot acquire an owner");
    }

    private static void CheckAdjacentRetention()
    {
        using var heap = new HpirHeap([new(16, 8, []), new(16, 8, [0])]);
        nint* values = stackalloc nint[10];
        for (int i = 0; i < 10; ++i) values[i] = heap.Allocate(0).Address;
        for (int i = 0; i < 10; ++i) Require(heap.MarkBorrow(values[i] + 8), "unknown adjacent leaves retain identity");
        Require(heap.Collect().BorrowAdjacentLeafHits == 0, "first retention learns leaf kind on the ordinary path");
        Require(heap.Mark(values[3]), "one adjacent owner is already exactly marked");
        for (int i = 0; i < 10; ++i) Require(heap.MarkBorrow(values[i] + 8) == (i != 3), "known leaves preserve new-mark truth values");
        Require(!heap.MarkBorrow(values[9] + 16), "one-past keeps the already marked owner");
        HpirHeap.Sweep live = heap.Collect();
        Require(live.LiveObjects == 10 && live.BorrowCandidates == 11 && live.BorrowMatches == 11
            && live.BorrowAdjacentHits == 9 && live.BorrowAdjacentLeafHits == 9, "actual known-leaf retains preserve complete borrow accounting");
        heap.Collect();
        nint leaf = heap.Allocate(0).Address, node = heap.Allocate(1).Address;
        *(nint*)node = leaf;
        for (int pass = 0; pass < 2; ++pass)
        {
            Require(heap.MarkBorrow(leaf + 8) && heap.MarkBorrow(node + 8), "mixed adjacent leaf and pointer owners retain identity");
            HpirHeap.Sweep pointer = heap.Collect();
            Require(pointer.LiveObjects == 2 && pointer.QueuedMarks == 1 && pointer.LeafMarks == 1
                && pointer.BorrowAdjacentHits == 1 && pointer.BorrowAdjacentLeafHits == 0, "pointer kind still enters the ordinary mark queue after address reuse");
        }
    }

    private static void CheckOffsetBackends()
    {
        foreach (bool arrays in new[] { true, false })
        {
            IReadOnlyList<int> empty = arrays ? Array.Empty<int>() : new List<int>();
            IReadOnlyList<int> exact = arrays ? new[] { 0 } : new List<int> { 0 };
            IReadOnlyList<int> borrowed = arrays ? new[] { 1 } : new List<int> { 1 };
            using var heap = new HpirHeap([new HpirLayout(16, 8, empty) { BorrowOffsets = empty },
                new HpirLayout(16, 8, exact) { BorrowOffsets = empty },
                new HpirLayout(9, 8, empty) { BorrowOffsets = borrowed }]);
            nint leaf = heap.Allocate(0).Address, root = heap.Allocate(1).Address, carrier = heap.Allocate(2).Address;
            *(nint*)root = carrier;
            Unsafe.WriteUnaligned((void*)(carrier + 1), leaf + 8);
            for (int pass = 0; pass < 2; ++pass)
            {
                heap.Mark(root);
                HpirHeap.Sweep live = heap.Collect();
                Require(live.LiveObjects == 3 && live.LeafMarks == 1 && live.TracedEdges == 2
                    && live.TraceKindClassifications == (pass == 0 ? 3 : 0), "array/list offsets preserve exact and unaligned borrowed edges");
                Require(live.ArrayTraceObjects == (arrays ? 2 : 0) && live.ListTraceObjects == (arrays ? 0 : 2),
                    "trace counters identify the actual offset representation without copying its lists");
            }
        }
    }

    private static void CheckLeafMarks()
    {
        using var heap = new HpirHeap([new(16, 8, []), new(16, 8, [0]),
            new HpirLayout(9, 8, []) { BorrowOffsets = [1] }]);
        nint first = heap.Allocate(0).Address, second = heap.Allocate(0).Address;
        nint root = heap.Allocate(1).Address, carrier = heap.Allocate(2).Address;
        *(nint*)root = carrier;
        Unsafe.WriteUnaligned((void*)(carrier + 1), first + 8);
        for (int pass = 0; pass < 2; ++pass)
        {
            Require(heap.Mark(root) && heap.MarkBorrow(second + 1) && !heap.MarkBorrow(second + 2),
                "exact graph and borrowed scalar roots keep marked identity across sweeps");
            HpirHeap.Sweep live = heap.Collect();
            Require(live.LiveObjects == 4 && live.TracedEdges == 2 && live.LeafMarks == 2 && live.QueuedMarks == 2
                && live.TraceKindClassifications == (pass == 0 ? 4 : 0),
                "only edge-bearing objects enter the work queue, including after live sweep");
        }
        Require(heap.Collect().ReclaimedObjects == 4, "leaf classification is not a root");
        root = heap.Allocate(1).Address;
        nint child = heap.Allocate(0).Address;
        Require(root == first, "pointer object reuses former scalar storage");
        *(nint*)root = child;
        heap.Mark(root);
        HpirHeap.Sweep pointer = heap.Collect();
        Require(pointer.LiveObjects == 2 && pointer.QueuedMarks == 1 && pointer.LeafMarks == 1 && pointer.TraceKindClassifications == 2,
            "pointer reuse overwrites the former no-trace classification");
        heap.Collect();
        nint scalar = heap.Allocate(0).Address;
        Require(scalar == first && heap.Mark(scalar), "scalar reuses former pointer storage");
        HpirHeap.Sweep leaf = heap.Collect();
        Require(leaf.LiveObjects == 1 && leaf.LeafMarks == 1 && leaf.QueuedMarks == 0,
            "scalar reuse restores queue-free marking");
        heap.AdoptSessionLayouts([new(16, 8, []), new(16, 8, [0]),
            new HpirLayout(9, 8, []) { BorrowOffsets = [1] }, new(24, 8, [0])], null!);
        root = heap.Allocate(3).Address;
        *(nint*)root = scalar;
        heap.Mark(root);
        HpirHeap.Sweep appended = heap.Collect();
        Require(appended.LiveObjects == 2 && appended.LeafMarks == 1 && appended.QueuedMarks == 1,
            "session-appended layouts use current authoritative edge classification");
        nint empty = heap.Allocate(1, 0).Address;
        heap.Mark(empty);
        HpirHeap.Sweep zero = heap.Collect();
        Require(zero.LiveObjects == 1 && zero.LeafMarks == 1 && zero.QueuedMarks == 0 && zero.TracedEdges == 0,
            "zero-element pointer buffers contain no edges to queue");
    }

    private static void CheckBorrowCache()
    {
        using var heap = new HpirHeap([new(17, 8, [])]);
        nint first = heap.Allocate(0).Address, second = heap.Allocate(0).Address;
        *(long*)(first + 8) = 42;
        Require(heap.MarkBorrow(first + 1), "borrow cache resolves first owner");
        Require(!heap.MarkBorrow(first + 31) && !heap.MarkBorrow(first + 32),
            "cached padding and one-past retain the same marked owner");
        Require(!heap.MarkBorrow(first + 33), "cached extent excludes the next block header");
        Require(heap.MarkBorrow(second + 8), "another object retains its distinct identity");
        HpirHeap.Sweep live = heap.Collect();
        Require(live.LiveObjects == 2 && live.BorrowCandidates == 5 && live.BorrowMatches == 4
            && live.BorrowCacheHits == 3 && live.BorrowAdjacentHits == 1 && live.BorrowMarkSkips == 2
            && *(long*)(first + 8) == 42,
            "successful cache hits preserve borrow accounting and payloads");
        Require(heap.Collect().ReclaimedObjects == 2 && !heap.MarkBorrow(first + 1),
            "cache does not retain an object or survive reclamation");
        nint reused = heap.Allocate(0).Address;
        Require(reused == first && heap.MarkBorrow(reused + 8) && !heap.MarkBorrow(reused + 16),
            "address reuse resolves the new object after cache reset");
        Require(heap.Collect().BorrowCacheHits == 1, "cache accounting resets each collection");
    }

    private static void CheckBorrowOwnerCache()
    {
        using var heap = new HpirHeap([new(17, 8, [])]);
        Span<nint> values = stackalloc nint[40];
        for (int i = 0; i < values.Length; ++i) values[i] = heap.Allocate(0).Address;
        nint first = values[0], distant = values[6];
        *(long*)first = 73;
        Require(heap.MarkBorrow(first + 1) && heap.MarkBorrow(distant + 1), "resolve nonadjacent owners");
        for (int i = 0; i < 16; ++i)
        {
            Require(!heap.MarkBorrow(first + 1) && !heap.MarkBorrow(distant + 1),
                "table hits identify the already marked nonadjacent objects");
        }
        Require(!heap.MarkBorrow(first + 33), "cached intervals exclude a neighboring block header");
        HpirHeap.Sweep live = heap.Collect();
        Require(live.LiveObjects == 2 && live.ReclaimedObjects == 38 && *(long*)first == 73,
            "owner cache keeps only the resolved objects alive");
        Require(live.BorrowOwnerHits == 32 && live.BorrowOwnerSearches == 3
            && live.BorrowOwnerProbes == 35 && live.BorrowOwnerCapacity == 32 && live.BorrowMarkSkips == 32,
            "actual cache probes, hits, and binary searches are recorded");
        Require(heap.Collect().ReclaimedObjects == 2 && !heap.MarkBorrow(first + 1),
            "range cache is not a root and resets before slab/address reuse");
        nint reused = heap.Allocate(0).Address;
        Require(reused == first && heap.MarkBorrow(reused + 1), "reused storage has its current owner");
        HpirHeap.Sweep again = heap.Collect();
        Require(again.LiveObjects == 1 && again.BorrowOwnerHits == 0 && again.BorrowOwnerSearches == 1,
            "owner lookup does not inherit cache entries or counters across collections");
    }

    private static void CheckGraph(HpirHeap heap)
    {
        HpirHeap.Allocation first = heap.Allocate(0);
        Require(first.ReservedBytes > 0 && !first.Reused, "first slab reservation");
        nint root = first.Address;
        nint holeA = heap.Allocate(0).Address;
        nint holeB = heap.Allocate(0).Address;
        nint child = heap.Allocate(0).Address;
        nint captures = heap.Allocate(1, 2).Address;
        HpirHeap.Allocation oversized = heap.Allocate(3);

        *(nint*)root = captures;
        *(nint*)holeA = root;
        *(nint*)holeB = root;
        *(nint*)child = root;
        *(ulong*)(child + 8) = 0xfedcba9876543210;
        long borrowedStackPlace = 7;
        Unsafe.WriteUnaligned((void*)(captures + 1), child + 8);
        Unsafe.WriteUnaligned((void*)(captures + 17), (nint)(&borrowedStackPlace));

        Require(!heap.MarkBorrow((nint)(&borrowedStackPlace)) && !heap.Mark(0), "ignore stack and null");
        Require(heap.Mark(root) && !heap.MarkBorrow(root + 16), "same object for base and one-past borrow");
        HpirHeap.Sweep sweep = heap.Collect();
        Require(sweep.LiveObjects == 3 && sweep.ReclaimedObjects == 3 && sweep.TracedEdges == 4,
            "only exact and resolved reachable objects survive, including the cycle");
        Require(sweep.BorrowCandidates == 4 && sweep.BorrowMatches == 2 && sweep.IndexedObjects == 6
            && sweep.TraceWorkspaceBytes > 0, "physical root resolution census");
        Require(sweep.ReleasedBytes == oversized.ReservedBytes && sweep.FreeBytes == 64, "dedicated slab release, adjacent holes coalesced");
        Require(*(nint*)root == captures && Unsafe.ReadUnaligned<nint>((void*)(captures + 1)) == child + 8
            && *(ulong*)(child + 8) == 0xfedcba9876543210 && borrowedStackPlace == 7, "live addresses and data did not move");

        HpirHeap.Allocation reusedA = heap.Allocate(0), reusedB = heap.Allocate(0);
        Require(reusedA.Reused && reusedA.Address == holeA && reusedA.ReservedBytes == 0 && *(nint*)holeA == 0
            && reusedB.Reused && reusedB.Address == holeB && *(nint*)holeB == 0,
            "split coalesced extent, clear stale references");
        HpirHeap.Sweep cleared = heap.Collect();
        Require(cleared.LiveObjects == 0 && cleared.ReclaimedObjects == 5 && cleared.IndexedObjects == 0,
            "previous mark/index state did not leak into the next collection");
    }

    private static void CheckPressure(HpirHeap heap)
    {
        Span<nint> roots = stackalloc nint[128];
        for (int i = 0; i < 9_000; i++)
        {
            nint value = heap.Allocate(2).Address;
            Require(((nuint)value & 15) == 0, "concrete allocation alignment");
            if (i % 71 != 0) continue;
            int root = i / 71;
            roots[root] = value;
            *(int*)value = root + 1000;
        }
        Require(heap.WantsCollection, "native allocation threshold");
        for (int i = 0; i < 127; i++) Require(heap.Mark(roots[i]), "root worklist growth");
        long onlyStack = 10;
        Require(!heap.MarkBorrow((nint)(&onlyStack)), "stack-only borrow misses, even under heap pressure");

        HpirHeap.Sweep sweep = heap.Collect();
        Require(sweep.LiveObjects == 127 && sweep.ReclaimedObjects == 9_000 - 127 && sweep.IndexedObjects == 0
            && sweep.BorrowOwnerProbes == 0 && sweep.BorrowOwnerSearches == 0,
            "stack-only collection does not build object bounds");
        Require(!heap.WantsCollection, "collection budget reset");
        for (int i = 0; i < 127; i++) Require(*(int*)roots[i] == i + 1000, "root identity across slabs");

        Require(heap.MarkBorrow(roots[90] + 3), "interior borrow retains owner in an inactive slab");
        HpirHeap.Sweep final = heap.Collect();
        Require(final.LiveObjects == 1 && final.ReclaimedObjects == 126 && final.IndexedObjects == 127
            && final.ReleasedBytes > 0 && *(int*)roots[90] == 1090,
            "borrow index rebuild excludes free blocks; wholly dead inactive slabs released");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
