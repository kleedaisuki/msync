using Msync.Core.Hpir;

namespace Msync.Runtime.Hpir;

internal sealed partial class HpirMachineImage
{
    private sealed partial class LlvmEmitter
    {
        internal int ProcessProjectionSites { get; private set; }

        private bool ReadyProcessProjection(int pc, HpirImport import, IReadOnlyList<int> arguments, int result)
        {
            string process = Read(arguments[0], "i64");
            string cell = AllocationPointer(pc, import.Binding);
            Store(Address(cell, HpirFuture.DependencyOffset), "i64", process);
            var operation = import.Service == HpirService.ProcessExit
                ? HpirFutureOperation.ProcessExit : HpirFutureOperation.ProcessSuccess;
            Store(Address(cell, HpirFuture.OperationOffset), "i8", Number((byte)operation));
            Write(result, "ptr", cell);
            ProcessProjectionSites++;
            return true;
        }

        private bool ReadyFutureDemand(int pc, HpirImport import, IReadOnlyList<int> arguments, int result)
        {
            string type = WidthType(import.Result);
            string pointer = Read(arguments[0], "ptr");
            string cell = Label(), join = Label();
            string? scalar = null, ready = null;
            if (import.Binding == (int)HpirFutureInput.Either)
            {
                scalar = Label();
                Line($"br i1 {Value($"icmp eq ptr {pointer}, null")}, label %{scalar}, label %{cell}");
                Block(scalar);
                ready = Read(arguments[1], type);
                Line($"br label %{join}");
            }
            else Line($"br label %{cell}");
            Block(cell);
            string operation = Load(Address(pointer, HpirFuture.OperationOffset), "i8");
            Bail(Value($"icmp ne i8 {operation}, {(byte)HpirFutureOperation.Ready}"), pc);
            string completed = Label();
            Line($"br label %{completed}");
            Block(completed);
            string payload = Load(Address(pointer, HpirFuture.PayloadOffset), type);
            Line($"br label %{join}");
            Block(join);
            if (scalar is not null)
                payload = Value($"phi {type} [ {ready}, %{scalar} ], [ {payload}, %{completed} ]");
            Write(result, type, payload);
            return true;
        }
    }
}
