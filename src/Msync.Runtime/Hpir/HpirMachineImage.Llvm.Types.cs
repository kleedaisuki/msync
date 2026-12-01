using Msync.Core.Hpir;

namespace Msync.Runtime.Hpir;

internal sealed partial class HpirMachineImage
{
    private sealed partial class LlvmEmitter
    {
        private void AppendTypeDeclarations()
        {
            TypeTable("hpir_type_kinds", static type => (int)type.Kinds);
            TypeTable("hpir_type_elements", static type => type.Element);
        }

        private void TypeTable(string name, Func<HpirTypeLiteral, int> value)
        {
            module.Append('@').Append(name).Append(" = private constant [")
                .Append(program.TypeLiterals.Count).Append(" x i32] [");
            for (int i = 0; i < program.TypeLiterals.Count; ++i)
            {
                if (i != 0) module.Append(", ");
                module.Append("i32 ").Append(Number(value(program.TypeLiterals[i])));
            }
            module.AppendLine("], align 4");
        }

        private bool ReadyTypeName(HpirImport import, IReadOnlyList<int> arguments, int result)
        {
            string id = Read(arguments[0], "i32");
            string index = Value($"add i32 {id}, {import.Binding - 1}");
            string literals = Load(Address(StatePointer, State.LiteralOffset), "ptr");
            string address = Value($"getelementptr ptr, ptr {literals}, i64 {Value($"zext i32 {index} to i64")}");
            Write(result, "ptr", Load(address, "ptr"));
            return true;
        }

        private bool ReadyTypeAccepts(IReadOnlyList<int> arguments, int result)
        {
            string initialExpected = Value($"sub i32 {Read(arguments[0], "i32")}, 1");
            string initialActual = Value($"sub i32 {Read(arguments[1], "i32")}, 1");
            string initial = Label(), loop = Label(), compare = Label(), elements = Label();
            string next = Label(), yes = Label(), no = Label(), join = Label();
            Line($"br label %{initial}");
            Block(initial);
            Line($"br label %{loop}");
            Block(loop);
            string expected = "%typeExpected" + Number(value++);
            string actual = "%typeActual" + Number(value++);
            string nextExpected = "%typeNextExpected" + Number(value++);
            string nextActual = "%typeNextActual" + Number(value++);
            Line($"{expected} = phi i32 [ {initialExpected}, %{initial} ], [ {nextExpected}, %{next} ]");
            Line($"{actual} = phi i32 [ {initialActual}, %{initial} ], [ {nextActual}, %{next} ]");
            Line($"br i1 {Value($"icmp eq i32 {expected}, {actual}")}, label %{yes}, label %{compare}");
            Block(compare);
            string expectedKinds = TypeField("hpir_type_kinds", expected);
            string actualKinds = TypeField("hpir_type_kinds", actual);
            string admitted = Value($"icmp eq i32 {Value($"and i32 {expectedKinds}, {actualKinds}")}, {actualKinds}");
            Line($"br i1 {admitted}, label %{elements}, label %{no}");
            Block(elements);
            Line($"{nextExpected} = load i32, ptr {Value($"getelementptr i32, ptr @hpir_type_elements, i32 {expected}")}, align 4");
            Line($"{nextActual} = load i32, ptr {Value($"getelementptr i32, ptr @hpir_type_elements, i32 {actual}")}, align 4");
            string terminal = Value($"or i1 {Value($"icmp slt i32 {nextExpected}, 0")}, {Value($"icmp slt i32 {nextActual}, 0")}");
            Line($"br i1 {terminal}, label %{yes}, label %{next}");
            Block(next);
            Line($"br label %{loop}");
            Block(yes);
            Line($"br label %{join}");
            Block(no);
            Line($"br label %{join}");
            Block(join);
            Write(result, "i8", Value($"phi i8 [ 1, %{yes} ], [ 0, %{no} ]"));
            return true;
        }

        private string TypeField(string table, string id) =>
            Load(Value($"getelementptr i32, ptr @{table}, i32 {id}"), "i32");
    }
}
