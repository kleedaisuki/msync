using System.Globalization;
using System.Text;
using Msync.Core.Hpir;

namespace Msync.Runtime.Hpir;

internal sealed partial class HpirMachineImage
{
    private sealed partial class LlvmEmitter
    {
        private const string Frame = "%frame", StatePointer = "%state";
        private const int StackTop = State.StackOffset + HpirStack.MachineCursor.TopOffset;
        private const int StackLimit = State.StackOffset + HpirStack.MachineCursor.LimitOffset;
        private const int StackCurrent = State.StackOffset + HpirStack.MachineCursor.CurrentOffset;
        private const int StackReturnBoundary = State.StackOffset + HpirStack.MachineCursor.ReturnBoundaryOffset;
        private readonly HpirMachineImage owner;
        private readonly HpirProgram program;
        private readonly bool observe;
        private readonly int first, end;
        private readonly StringBuilder module = new();
        private int value, label;
        private string? counters;
        private byte[] blocks = [];

        private const byte Leader = 1, Resume = 2;

        internal LlvmEmitter(HpirMachineImage image, int first, int count)
        {
            owner = image;
            program = image.Program;
            observe = image.CounterCount != 0;
            this.first = first;
            end = first + count;
            AppendImportDeclarations();
            AppendTypeDeclarations();
        }

        internal int ResumeEntries { get; private set; }
        internal int InstructionBlocks { get; private set; }
        internal int DirectCalls { get; private set; }
        internal int LinkedCalls { get; private set; }
        internal int HostCalls { get; private set; }
        internal int InlineServices { get; private set; }
        internal int Length => module.Length;
        internal static string Name(int id) => "hpir_function_" + Number(id);
        public override string ToString() => module.ToString();

        internal void Function(int id, int firstCounter, CancellationToken token)
        {
            HpirFunction body = program.Functions[id];
            HpirInstruction[] code = body.Instructions;
            PrepareRemainders(code);
            value = label = 0;
            module.Append("define i32 @").Append(Name(id))
                .AppendLine("(ptr %frame, ptr %state, i32 %resume) {")
                .AppendLine("entry:");
            counters = observe ? Load(Address(StatePointer, State.CounterOffset), "ptr") : null;
            blocks = ClassifyBlocks(code);
            Line("switch i32 %resume, label %invalid [");
            for (int pc = 0; pc < blocks.Length; pc++)
            {
                if ((blocks[pc] & Resume) == 0) continue;
                Line($"i32 {pc}, label %p{pc}");
                ResumeEntries++;
            }
            Line("]");
            Block("invalid");
            Line("unreachable");

            for (int pc = 0; pc < code.Length; pc++)
            {
                if ((pc & 255) == 0) token.ThrowIfCancellationRequested();
                if ((blocks[pc] & Leader) != 0)
                {
                    Block("p" + Number(pc));
                    InstructionBlocks++;
                }
                HpirInstruction op = code[pc];
                int counter = observe ? checked(firstCounter + pc * CountersPerInstruction) : 0;
                if (op.Op == HpirOp.Call)
                {
                    HpirCall call = body.Calls[op.A];
                    if (call.Target >= 0) GuestCall(pc, op, call, counter);
                    else if (InlineImport(pc, ~call.Target, call.Arguments, op.D, counter))
                    {
                        InlineServices++;
                        Count(counter);
                        Continue(pc);
                    }
                    else
                    {
                        HostCalls++;
                        Exit(pc);
                    }
                    continue;
                }
                if (op.Op == HpirOp.Return)
                {
                    GuestReturn(pc, op, body.Result, counter);
                    continue;
                }
                Count(counter);
                switch (op.Op)
                {
                    case HpirOp.Jump:
                        Edge(pc, op.A, counter + 1);
                        break;
                    case HpirOp.Branch:
                        string condition = Value($"icmp ne i8 {Read(op.A, "i8")}, 0");
                        string yes = Label(), no = Label();
                        Line($"br i1 {condition}, label %{yes}, label %{no}");
                        Block(yes);
                        Edge(pc, op.B, counter + 1);
                        Block(no);
                        Edge(pc, op.D, counter + 2);
                        break;
                    case HpirOp.RemF64:
                        EmitRemainder(op, pc, counter);
                        Continue(pc);
                        break;
                    default:
                        Scalar(op);
                        Continue(pc);
                        break;
                }
            }
            module.AppendLine("}");
        }

        private static byte[] ClassifyBlocks(HpirInstruction[] code)
        {
            byte[] flags = new byte[code.Length];
            flags[0] = Leader | Resume;
            for (int pc = 0; pc < code.Length; pc++)
            {
                HpirInstruction op = code[pc];
                if (op.Op == HpirOp.Jump) MarkTarget(op.A, pc);
                else if (op.Op == HpirOp.Branch)
                {
                    MarkTarget(op.B, pc);
                    MarkTarget(op.D, pc);
                }
                if (pc + 1 == code.Length) continue;
                if (op.Op == HpirOp.Call) flags[pc + 1] |= Leader | Resume;
                else if (op.Op is HpirOp.Jump or HpirOp.Branch or HpirOp.Return)
                    flags[pc + 1] |= Leader;
            }
            return flags;

            void MarkTarget(int target, int pc) =>
                flags[target] |= target <= pc ? (byte)(Leader | Resume) : Leader;
        }

        private void GuestCall(int pc, HpirInstruction op, HpirCall call, int counter)
        {
            Poll(pc);
            bool local = call.Target >= first && call.Target < end;
            string entry;
            if (local)
            {
                entry = "@" + Name(call.Target);
                DirectCalls++;
            }
            else
            {
                entry = Load(Entry(Number(call.Target)), "ptr");
                Bail(Value($"icmp eq ptr {entry}, null"), pc);
                LinkedCalls++;
            }
            HpirFunction target = program.Functions[call.Target];
            string header = StackLoad(StackTop);
            string next = Address(header, HpirAbi.FrameHeaderBytes + target.FrameBytes);
            string limit = StackLoad(StackLimit);
            Bail(Value($"icmp ugt ptr {next}, {limit}"), pc);
            Count(counter);

            Store(Address(header, HpirStack.Frame.ParentOffset), "ptr", StackLoad(StackCurrent));
            Store(Address(header, HpirStack.Frame.ResultOffset), "ptr",
                target.Result == HpirWidth.Void ? "null" : Operand(op.D));
            Store(Address(header, HpirStack.Frame.FunctionOffset), "i32", Number(call.Target));
            Store(Address(header, HpirStack.Frame.ResumeOffset), "i32", Number(pc + 1));
            for (int i = 0; i < target.Parameters.Count; i++)
            {
                HpirParameter parameter = target.Parameters[i];
                string type = WidthType(parameter.Width);
                Store(Address(header, HpirAbi.FrameHeaderBytes + parameter.Offset), type, Read(call.Arguments[i], type));
            }
            StackStore(StackTop, next);
            StackStore(StackCurrent, header);
            TailCall(entry, Address(header, HpirAbi.FrameHeaderBytes), "0");
        }

        private void GuestReturn(int pc, HpirInstruction op, HpirWidth result, int counter)
        {
            string header = Address(Frame, -HpirAbi.FrameHeaderBytes);
            Bail(Value($"icmp eq ptr {header}, {StackLoad(StackReturnBoundary)}"), pc);
            string parent = Load(Address(header, HpirStack.Frame.ParentOffset), "ptr");
            string parentId = Load(Address(parent, HpirStack.Frame.FunctionOffset), "i32");
            string entry = Load(Entry(Value($"zext i32 {parentId} to i64")), "ptr");
            if (first != 0 || end != program.Functions.Count) Bail(Value($"icmp eq ptr {entry}, null"), pc);
            Count(counter);
            if (result != HpirWidth.Void)
            {
                string type = WidthType(result);
                Store(Load(Address(header, HpirStack.Frame.ResultOffset), "ptr"), type, Read(op.A, type));
            }
            string resume = Load(Address(header, HpirStack.Frame.ResumeOffset), "i32");
            StackStore(StackTop, header);
            StackStore(StackCurrent, parent);
            TailCall(entry, Address(parent, HpirAbi.FrameHeaderBytes), resume);
        }

        private void TailCall(string entry, string frame, string pc)
        {
            string boundary = Value($"musttail call i32 {entry}(ptr {frame}, ptr {StatePointer}, i32 {pc})");
            Line($"ret i32 {boundary}");
        }

        private void Edge(int pc, int target, int counter)
        {
            if (target <= pc) Poll(~pc);
            Count(counter);
            Line($"br label %p{target}");
        }

        private void Poll(int boundary)
        {
            string canceled = Value($"load atomic i32, ptr {StatePointer} acquire, align 4");
            Bail(Value($"icmp ne i32 {canceled}, 0"), boundary);
        }

        private void Bail(string condition, int pc)
        {
            string exit = Label(), next = Label();
            Line($"br i1 {condition}, label %{exit}, label %{next}");
            Block(exit);
            Exit(pc);
            Block(next);
        }

        private void Exit(int pc) => Line($"ret i32 {pc}");

        private void Continue(int pc)
        {
            int next = pc + 1;
            if (next == blocks.Length) Line("unreachable");
            else if ((blocks[next] & Leader) != 0) Line($"br label %p{next}");
        }

        private void Count(int counter)
        {
            if (counters is null) return;
            string address = Value($"getelementptr i64, ptr {counters}, i64 {counter}");
            string current = Load(address, "i64");
            Store(address, "i64", Value($"add i64 {current}, 1"));
        }

        private string Entry(string id)
        {
            string table = Load(Address(StatePointer, State.EntryTableOffset), "ptr");
            return Value($"getelementptr ptr, ptr {table}, i64 {id}");
        }

        private string Helper(int slot)
        {
            string bank = Load(Address(StatePointer, State.HelpersOffset), "ptr");
            return Load(Address(bank, checked(slot * sizeof(long))), "ptr");
        }

        private unsafe bool HasHelper(int id) => owner.helpers[ImportHelperSlot(id)] != 0;

        private string StackLoad(int offset) => Load(Address(StatePointer, offset), "ptr");
        private void StackStore(int offset, string storage) => Store(Address(StatePointer, offset), "ptr", storage);
        private static string WidthType(HpirWidth width) => "i" + Number((int)width * 8);

        private string Operand(int operand) => operand >= 0 ? Address(Frame, operand) : Load(Address(Frame, ~operand), "ptr");
        private string Address(string pointer, int offset) =>
            offset == 0 ? pointer : Value($"getelementptr i8, ptr {pointer}, i64 {offset}");
        private string Read(int operand, string type) => Load(Operand(operand), type);
        private void Write(int operand, string type, string data) => Store(Operand(operand), type, data);
        private string Load(string address, string type) => Value($"load {type}, ptr {address}, align 1");
        private void Store(string address, string type, string data) => Line($"store {type} {data}, ptr {address}, align 1");

        private static string Number(long number) => number.ToString(CultureInfo.InvariantCulture);
        private string Label() => "aux" + Number(label++);
        private void Block(string name) => module.Append(name).AppendLine(":");
        private void Line(string instruction) => module.Append("  ").AppendLine(instruction);
        private string Value(string expression)
        {
            string name = "%v" + Number(value++);
            Line($"{name} = {expression}");
            return name;
        }
    }
}
