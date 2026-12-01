using Msync.Core.Hpir;

namespace Msync.Runtime.Hpir;

internal sealed partial class HpirMachineImage
{
    private sealed partial class X64
    {
        internal int ProcessProjectionSites { get; private set; }

        private bool ReadyProcessProjection(int pc, HpirImport import, IReadOnlyList<int> arguments, int result, int counter)
        {
            ReadyAllocationPointer(pc, import.Binding, counter);
            Emit(0x48, 0x89, 0xc2);
            Load(arguments[0], 8);
            Memory(0x89, A, 2, HpirFuture.DependencyOffset, wide: true);
            Memory(0xc6, 0, 2, HpirFuture.OperationOffset);
            Emit((byte)(import.Service == HpirService.ProcessExit
                ? HpirFutureOperation.ProcessExit : HpirFutureOperation.ProcessSuccess));
            Emit(0x48, 0x89, 0xd0);
            Store(result, 8);
            ++ProcessProjectionSites;
            return true;
        }

        private bool ReadyFutureDemand(int pc, HpirImport import, IReadOnlyList<int> arguments, int result)
        {
            int width = (int)import.Result;
            Load(arguments[0], 8);
            int scalar = -1;
            if (import.Binding == (int)HpirFutureInput.Either)
            {
                Emit(0x48, 0x85, 0xc0);
                int cell = Conditional(0x85);
                Load(arguments[1], width);
                scalar = Jump();
                Patch(cell, Length);
            }
            Memory(0x80, 7, A, HpirFuture.OperationOffset);
            Emit((byte)HpirFutureOperation.Ready);
            boundaries.Add((Conditional(0x85), pc));
            Memory(width == 1 ? 0x8a : 0x8b, A, A, HpirFuture.PayloadOffset, wide: width == 8);
            if (scalar >= 0) Patch(scalar, Length);
            Store(result, width);
            return true;
        }
    }
}
