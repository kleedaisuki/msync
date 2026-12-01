using System.Runtime.InteropServices;
using Msync.Core.Hpir;

namespace Msync.Runtime.Hpir;

internal sealed partial class HpirMachineImage
{
    private const int FmodSlot = 0;
    private static int ImportHelperSlot(int id) => id + 1;

    private unsafe void BindLlvmHelpers(RuntimeTimeline? timeline)
    {
        if (helpers != null) return;
        using RuntimeTimelineScope? trace = timeline?.Begin("hpir.llvm.bind_helpers");
        try
        {
            int count = Program.Imports.Count;
            helpers = (nint*)NativeMemory.Alloc((nuint)count + 1, (nuint)sizeof(nint));
            helpers[FmodSlot] = NativeSystemMath.Remainder;
            int ready = 0;
            for (int id = 0; id < count; id++)
            {
                HpirImport import = Program.Imports[id];
                nint target = import.Service == HpirService.String
                    ? HpirReadyText.Entry((HpirStringOp)import.Binding) : HpirReadyScalar.Entry(import);
                helpers[ImportHelperSlot(id)] = target;
                if (target != 0) ready++;
            }
            trace?.SetMetric("abi.slots", count + 1);
            trace?.SetMetric("abi.ready_imports", ready);
            trace?.SetAttribute("abi.system_remainder", helpers[FmodSlot] != 0 ? "linked" : "unavailable");
        }
        catch (Exception failure)
        {
            trace?.Fail(failure);
            throw;
        }
    }

    private sealed partial class LlvmEmitter
    {
        private void AppendImportDeclarations()
        {
            foreach (string math in new[] { "fabs", "sqrt", "floor", "ceil", "trunc", "roundeven" })
                module.Append("declare double @llvm.").Append(math).AppendLine(".f64(double)");
            if (HardwareExactInteger)
                module.Append("declare i64 @").Append(TruncateBinary64).AppendLine("(<2 x double>)");
        }

        private bool InlineImport(int pc, int id, IReadOnlyList<int> arguments, int result, int counter)
        {
            HpirImport import = program.Imports[id];
            switch (import.Service)
            {
                case HpirService.AllocateObject:
                    return ReadyAllocation(pc, import.Binding, result);
                case HpirService.HasLayout:
                    HasLayout(import.Binding, arguments[0], result);
                    return true;
                case HpirService.Path:
                    return ReadyQualification(pc, import, arguments)
                        || NativePathText(import.Binding, arguments[0], result);
                case HpirService.MathF64:
                    return ReadyMath((HpirMathOp)import.Binding, arguments[0], result)
                        || ReadyScalar(pc, id, import, arguments, result);
                case HpirService.ParseF64:
                case HpirService.ParseBool:
                case HpirService.Word32:
                    return ReadyScalar(pc, id, import, arguments, result);
                case HpirService.String:
                    return ReadyText(pc, id, import, arguments, result);
                case HpirService.ProcessExit:
                case HpirService.ProcessSuccess:
                    return ReadyProcessProjection(pc, import, arguments, result);
                case HpirService.FutureDemand:
                    return ReadyFutureDemand(pc, import, arguments, result);
                case HpirService.FutureLift:
                    return PublishFutureLift(pc, import, arguments, result, counter);
                case HpirService.TypeName:
                    return ReadyTypeName(import, arguments, result);
                case HpirService.TypeAccepts:
                    return ReadyTypeAccepts(arguments, result);
                default:
                    return false;
            }
        }

        private bool ReadyAllocation(int pc, int layout, int result)
        {
            Write(result, "ptr", AllocationPointer(pc, layout));
            return true;
        }

        private string AllocationPointer(int pc, int layout)
        {
            Poll(pc);
            string owner = Load(Address(StatePointer, State.AllocationOwnerOffset), "ptr");
            Bail(Value($"icmp eq ptr {owner}, null"), pc);
            string callback = Load(Address(StatePointer, State.AllocationCallbackOffset), "ptr");
            string frame = StackLoad(StackCurrent);
            string payload = Value($"call ptr {callback}(ptr {owner}, ptr {frame}, i32 {pc}, i32 {layout})");
            Bail(Value($"icmp eq ptr {payload}, null"), pc);
            return payload;
        }

        private bool ReadyText(int pc, int id, HpirImport import, IReadOnlyList<int> arguments, int result)
        {
            HpirStringOp op = (HpirStringOp)import.Binding;
            if (op == HpirStringOp.Empty)
            {
                string size = Load(Read(arguments[0], "ptr"), "i32");
                Write(result, "i8", Value($"zext i1 {Value($"icmp eq i32 {size}, 0")} to i8"));
                return true;
            }
            if (!HasHelper(id)) return false;
            ReadyLeaf(pc, id, import, arguments, result, HpirReadyText.MayReject(op));
            return true;
        }

        private bool ReadyScalar(int pc, int id, HpirImport import, IReadOnlyList<int> arguments, int result)
        {
            if (!HasHelper(id)) return false;
            ReadyLeaf(pc, id, import, arguments, result, HpirReadyScalar.MayReject(import));
            return true;
        }

        private void ReadyLeaf(int pc, int id, HpirImport import, IReadOnlyList<int> arguments, int result, bool mayReject)
        {
            string left = Read(arguments[0], "i64");
            string right = arguments.Count == 2 ? Read(arguments[1], "i64") : "0";
            string target = Helper(ImportHelperSlot(id));
            string data = Value($"call i64 {target}(i64 {left}, i64 {right})");
            if (mayReject)
                Bail(Value($"icmp eq i64 {data}, {Number(unchecked((long)HpirReadyText.Unavailable))}"), pc);
            if (import.Result == HpirWidth.U8) Write(result, "i8", Value($"trunc i64 {data} to i8"));
            else Write(result, "i64", data);
        }

        private void HasLayout(int layout, int argument, int result)
        {
            string payload = Read(argument, "ptr");
            string empty = Label(), known = Label(), join = Label();
            string isNull = Value($"icmp eq ptr {payload}, null");
            Line($"br i1 {isNull}, label %{empty}, label %{known}");
            Block(empty);
            Line($"br label %{join}");
            Block(known);
            string actual = Load(Address(payload, HpirHeap.LayoutFromPayload), "i32");
            string equal = Value($"icmp eq i32 {actual}, {layout}");
            Line($"br label %{join}");
            Block(join);
            string accepted = Value($"phi i1 [ false, %{empty} ], [ {equal}, %{known} ]");
            Write(result, "i8", Value($"zext i1 {accepted} to i8"));
        }

        private bool NativePathText(int binding, int argument, int result)
        {
            var (operation, text, _) = HpirPathImports.Decode(binding);
            if (operation != HpirPathOp.NativeString) return false;
            string source = Read(argument, "ptr");
            if (text)
            {
                Write(result, "ptr", source);
                return true;
            }
            string endpoint = Load(Address(source, HpirPathImports.Endpoint), "i8");
            string qualified = Load(Address(source, HpirPathImports.IsQualified), "i8");
            string remote = Value($"and i1 {Value($"icmp ne i8 {endpoint}, 0")}, {Value($"icmp ne i8 {qualified}, 0")}");
            string spelling = Load(Address(source, HpirPathImports.Spelling), "ptr");
            string raw = Load(Address(source, HpirPathImports.Raw), "ptr");
            string rawOnly = Value($"or i1 {remote}, {Value($"icmp eq ptr {spelling}, null")}");
            Write(result, "ptr", Value($"select i1 {rawOnly}, ptr {raw}, ptr {spelling}"));
            return true;
        }

        private bool ReadyMath(HpirMathOp op, int argument, int result)
        {
            string? intrinsic = op switch
            {
                HpirMathOp.Abs => "fabs",
                HpirMathOp.Sqrt => "sqrt",
                HpirMathOp.Floor => "floor",
                HpirMathOp.Ceil => "ceil",
                HpirMathOp.Trunc => "trunc",
                HpirMathOp.RoundEven => "roundeven",
                _ => null
            };
            if (intrinsic is null) return false;
            Write(result, "double", Value($"call double @llvm.{intrinsic}.f64(double {Read(argument, "double")})"));
            return true;
        }
    }
}
