using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Msync.Core.Hpir;

namespace Msync.Runtime.Hpir;

internal static unsafe partial class HpirExecutor
{
    internal sealed class MachineAllocationOwner : IDisposable
    {
        private readonly HpirProgram program;
        private readonly HpirDiagnostics diagnostics;
        private readonly RuntimeProfile.HpirCensus? census;
        private readonly HpirHeap.AllocationWindow* window;
        private GCHandle lifetime;
        private HpirHeap? heap;
        private Exception? failure, observationFailure;

        internal MachineAllocationOwner(HpirProgram program, HpirDiagnostics diagnostics,
            RuntimeProfile.HpirCensus? census, HpirHeap.AllocationWindow* window = null)
        {
            this.program = program;
            this.diagnostics = diagnostics;
            this.census = census;
            this.window = window;
            lifetime = GCHandle.Alloc(this);
        }

        internal static nint Entry => (nint)(delegate* unmanaged[Cdecl]<nint, nint, int, int, nint>)&TryAllocate;
        internal nint Handle => GCHandle.ToIntPtr(lifetime);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void Attach(HpirHeap? current)
        {
            if (ReferenceEquals(heap, current)) return;
            heap?.UntrackAllocationWindow(window);
            heap = current;
            if (window != null) *window = default;
        }

        private void Refresh()
        {
            if (window == null) return;
            if (heap is null) { *window = default; }
            else
            {
                heap.TrackAllocationWindow(window);
                heap.OpenAllocationWindow(window);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void ThrowIfFailed()
        {
            if (failure is not null) ThrowFailure();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void ThrowFailure()
        {
            Exception error = failure!;
            failure = null;
            if (observationFailure is { } observation)
            {
                observationFailure = null;
                throw new AggregateException("HPIR machine allocation and failure observation failed.", error, observation);
            }
            ExceptionDispatchInfo.Capture(error).Throw();
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static nint TryAllocate(nint handle, nint active, int pc, int layout)
        {
            var owner = (MachineAllocationOwner)GCHandle.FromIntPtr(handle).Target!;
            RuntimeProfile.HpirFunctionCensus? counts = null;
            try
            {
                var frame = (HpirStack.Frame*)active;
                counts = owner.census?.For(frame->Function);
                if (owner.heap is not { } heap)
                {
                    counts?.MachineAllocation(MachineAllocationOutcome.NoHeap);
                    return 0;
                }
                // Collection needs the canonical executor's adopted stack and root map.
                if (heap.WantsCollection)
                {
                    counts?.MachineAllocation(MachineAllocationOutcome.Collection);
                    return 0;
                }
                nint result = AllocatePayload(owner.program, heap, frame, pc, layout, 1,
                    owner.diagnostics, counts, clear: true);
                if (counts is not null)
                {
                    counts.MachineAllocation(MachineAllocationOutcome.Ready);
                    HpirFunction function = owner.program.Functions[frame->Function];
                    HpirCall call = function.Calls[function.Instructions[pc].A];
                    counts.MachineAllocationCallback(pc, owner.program.Imports[~call.Target]);
                }
                return result;
            }
            catch (Exception error)
            {
                owner.failure ??= error;
                owner.RecordFailure(counts, (HpirStack.Frame*)active, pc);
                return 0;
            }
            finally { owner.Refresh(); }
        }

        private void RecordFailure(RuntimeProfile.HpirFunctionCensus? counts, HpirStack.Frame* frame, int pc)
        {
            if (counts is null) return;
            try
            {
                counts.MachineAllocation(MachineAllocationOutcome.Failed);
                HpirFunction function = program.Functions[frame->Function];
                HpirCall call = function.Calls[function.Instructions[pc].A];
                counts.Step(HpirOp.Call, pc);
                counts.Import(pc, program.Imports[~call.Target]);
            }
            catch (Exception observation) { observationFailure ??= observation; }
        }

        public void Dispose()
        {
            heap?.UntrackAllocationWindow(window);
            if (lifetime.IsAllocated) lifetime.Free();
        }
    }

    internal enum MachineAllocationOutcome : byte { Ready, NoHeap, Collection, Failed }
}
