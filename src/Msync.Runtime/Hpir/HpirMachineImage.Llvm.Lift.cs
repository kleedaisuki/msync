using Msync.Core.Hpir;

namespace Msync.Runtime.Hpir;

internal sealed partial class HpirMachineImage
{
    private sealed partial class LlvmEmitter
    {
        private readonly record struct LiftOperand(string Dependency, string? Payload);
        internal int FutureLiftSites { get; private set; }
        internal int FutureLiftRawBailoutSites { get; private set; }

        private bool PublishFutureLift(int pc, HpirImport import, IReadOnlyList<int> arguments, int result, int counter)
        {
            var (operation, leftMode, rightMode, layout) = HpirFutureImports.DecodeLift(import.Binding);
            HpirFutureImports.TryShape(operation, out int arity, out HpirWidth width, out HpirWidth output);
            bool mixed = HpirFutureImports.IsMixedResult(leftMode, rightMode);
            int index = mixed ? 1 : 0;
            LiftOperand left = LiftInput(leftMode, arguments, ref index, width);
            LiftOperand right = arity == 2 ? LiftInput(rightMode, arguments, ref index, width) : new("null", null);
            if (mixed)
            {
                // Raw results retain canonical arithmetic and the caller's out-parameter contract.
                string ready = Value($"and i1 {Value($"icmp eq ptr {left.Dependency}, null")}, {Value($"icmp eq ptr {right.Dependency}, null")}");
                Bail(ready, pc);
                FutureLiftRawBailoutSites++;
            }
            string cell = AllocationPointer(pc, layout);
            Store(Address(cell, HpirFuture.DependencyOffset), "ptr", left.Dependency);
            Store(Address(cell, HpirFuture.RightDependencyOffset), "ptr", right.Dependency);
            if (left.Payload is { } first)
                Store(Address(cell, HpirFuture.LiftOperandOffset(width, output, right: false)), WidthType(width), first);
            if (right.Payload is { } second)
                Store(Address(cell, HpirFuture.LiftOperandOffset(width, output, right: true)), WidthType(width), second);
            Store(Address(cell, HpirFuture.OperationOffset), "i8", Number((byte)operation));
            CountLiftDependency(counter + 1, left.Dependency);
            CountLiftDependency(counter + 2, right.Dependency);
            Write(result, "ptr", cell);
            FutureLiftSites++;
            return true;
        }

        private LiftOperand LiftInput(HpirFutureInput mode, IReadOnlyList<int> arguments, ref int index, HpirWidth width)
        {
            if (mode == HpirFutureInput.Ready) return new("null", Read(arguments[index++], WidthType(width)));
            string dependency = Read(arguments[index++], "ptr");
            if (mode == HpirFutureInput.Deferred) return new(dependency, null);
            int payload = arguments[index++];
            // An unselected raw lane may contain an invalid indirect address.
            string ready = Label(), pending = Label(), join = Label();
            Line($"br i1 {Value($"icmp eq ptr {dependency}, null")}, label %{ready}, label %{pending}");
            Block(ready);
            string data = Read(payload, WidthType(width));
            Line($"br label %{join}");
            Block(pending);
            Line($"br label %{join}");
            Block(join);
            return new(dependency, Value($"phi {WidthType(width)} [ {data}, %{ready} ], [ 0, %{pending} ]"));
        }

        private void CountLiftDependency(int counter, string dependency)
        {
            if (counters is null) return;
            string address = Value($"getelementptr i64, ptr {counters}, i64 {counter}");
            string current = Load(address, "i64");
            string increment = Value($"zext i1 {Value($"icmp ne ptr {dependency}, null")} to i64");
            Store(address, "i64", Value($"add i64 {current}, {increment}"));
        }
    }
}
