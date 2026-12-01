using Msync.Core.Hpir;

namespace Msync.Runtime.Hpir;

internal sealed partial class HpirMachineImage
{
    private sealed partial class X64
    {
        internal int InlineAllocationSites { get; private set; }

        private bool ReadyAllocation(int pc, HpirImport import, int result, int counter)
        {
            ReadyAllocationPointer(pc, import.Binding, counter);
            Store(result, 8);
            return true;
        }

        private void ReadyAllocationPointer(int pc, int layout, int counter)
        {
            Memory(0x83, 7, Context, State.CancelOffset);
            Emit(0);
            boundaries.Add((Conditional(0x85), pc));
            int completed = InlineAllocation(layout, counter);
            int owner = windows ? 1 : 7;
            int active = windows ? 2 : 6;
            Memory(0x8b, owner, Context, State.AllocationOwnerOffset, wide: true);
            if (windows) Emit(0x48, 0x85, 0xc9);
            else Emit(0x48, 0x85, 0xff);
            boundaries.Add((Conditional(0x84), pc));
            Memory(0x8b, active, Context, StackCurrent, wide: true);
            if (windows)
            {
                Emit(0x41, 0xb8); Dword(pc);
                Emit(0x41, 0xb9); Dword(layout);
            }
            else
            {
                Emit(0xba); Dword(pc);
                Emit(0xb9); Dword(layout);
            }
            Memory(0x8b, A, Context, State.AllocationCallbackOffset, wide: true);
            Emit(0xff, 0xd0);
            // A rejected allocation leaves the original Call and its hit uncommitted.
            Emit(0x48, 0x85, 0xc0);
            boundaries.Add((Conditional(0x84), pc));
            if (completed >= 0) Patch(completed, Length);
        }

        private int InlineAllocation(int layout, int counter)
        {
            int payload = program.Layouts[layout].Size;
            if (payload > 128) return -1;
            int extent = ((Math.Max(payload, 1) + 15) & ~15) + HpirHeap.MachineBlockHeaderBytes;
            int reuse = extent <= 32 ? 15 : extent <= 48 ? 14 : extent <= 64 ? 12 : 8;
            int window = State.AllocationWindowOffset;
            var fallback = new List<int>();
            Memory(0xf7, 0, Context, window + HpirHeap.AllocationWindow.ReuseOffset);
            Dword(reuse);
            fallback.Add(Conditional(0x85));
            Memory(0x83, 7, Context, window + HpirHeap.AllocationWindow.RemainingOffset, wide: true);
            Emit(0);
            fallback.Add(Conditional(0x8e));
            Memory(0x8b, A, Context, window + HpirHeap.AllocationWindow.ActiveOffset, wide: true);
            Emit(0x48, 0x85, 0xc0);
            fallback.Add(Conditional(0x84));
            Memory(0x8b, Header, A, HpirHeap.SlabUsedOffset, wide: true);
            Memory(0x8d, Scratch, Header, extent, wide: true);
            Memory(0x3b, Scratch, A, HpirHeap.SlabCapacityOffset, wide: true);
            fallback.Add(Conditional(0x87));
            Memory(0x89, Scratch, A, HpirHeap.SlabUsedOffset, wide: true);
            Emit(0x4e, 0x8d, 0x44, 0x00, HpirHeap.MachineSlabHeaderBytes);
            Memory(0xc7, 0, Header, 0, wide: true); Dword(extent);
            Memory(0xc7, 0, Header, 8); Dword(layout);
            Memory(0xc7, 0, Header, 12); Dword(1);
            Emit(0x31, 0xc0);
            for (int offset = 0; offset < payload;)
            {
                int width = payload - offset >= 8 ? 8 : payload - offset >= 4 ? 4 : payload - offset >= 2 ? 2 : 1;
                StoreAt(Header, HpirHeap.MachineBlockHeaderBytes + offset, width);
                offset += width;
            }
            Memory(0x81, 5, Context, window + HpirHeap.AllocationWindow.RemainingOffset, wide: true); Dword(extent);
            Memory(0x8d, A, Header, HpirHeap.MachineBlockHeaderBytes, wide: true);
            ++InlineAllocationSites;
            int completed = Jump();
            foreach (int miss in fallback) Patch(miss, Length);
            return completed;
        }
    }
}
