using Msync.Core.Hpir;
using Msync.Runtime.Hpir;

internal static unsafe class HpirSessionReferenceChecks
{
    internal static void Run()
    {
        using var heap = new HpirHeap([new(16, 8, []), new HpirLayout(16, 8, [0]) { BorrowOffsets = [8] }]);
        nint first = heap.Allocate(0).Address, second = heap.Allocate(0).Address;
        nint record = heap.Allocate(1).Address;
        *(nint*)record = first;
        *(nint*)(record + 8) = second + 3;
        HpirHeap.SetSessionSite(record, 9);
        nint array = heap.Allocate(1, count: 3).Address;
        for (int item = 0; item < 3; ++item)
        {
            *(nint*)(array + item * 16) = first;
            *(nint*)(array + item * 16 + 8) = second + 4;
        }
        using (heap.BeginSessionReferences())
        {
            Require(heap.ResolveSessionOwner(first) == first && heap.ResolveSessionOwner(first + 16) == first
                && heap.ResolveSessionOwner(first + 17) == 0 && heap.ResolveSessionOwner(second) == second,
                "Read-only session lookup accepts allocation padding/one-past, not the next header gap.");
            nint foreign = 0;
            Require(heap.ResolveSessionOwner((nint)(&foreign)) == 0 && heap.ResolveSessionOwner(0) == 0,
                "Foreign stack and null references are not treated as guest owners.");
            Stack<nint> references = [];
            Require(heap.PushSessionReferences(record, references) == 2 && references.Count == 2
                && references.Contains(first) && references.Contains(second + 3),
                "Negative lexical-site count denotes one record and preserves declared borrowed references.");
            references.Clear();
            Require(heap.PushSessionReferences(array, references) == 6 && references.Count == 6,
                "Repeated physical elements enumerate both pointer lanes at the declared stride.");
        }
        nint later = heap.Allocate(0).Address;
        Require(heap.MarkBorrow(later + 7), "Post-walk allocation must enter a fresh collector owner index.");
        HpirHeap.Sweep sweep = heap.Collect();
        Require(sweep.LiveObjects == 1 && sweep.BorrowCandidates == 1 && sweep.BorrowMatches == 1,
            "Session lookup neither marks objects nor mutates borrow counters/caches, and releases its index validity before publication.");
        Console.WriteLine("Session heap references: read-only exact/interior/one-past ownership, lexical/array cardinalities and post-walk allocation index freshness passed.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
