using Msync.Core.Hpir;

namespace Msync.Runtime.Hpir;

internal sealed partial class HpirMachineImage
{
    private sealed partial class X64
    {
        private readonly Dictionary<int, LeafDecision> leafAdmissions = [];
        private enum LeafDecision : byte { Inline, Numeric, Size, Effect, FrameAddress }
        internal int LeafTargetsAnalyzed { get; private set; }
        internal int LeafAdmissionCacheHits { get; private set; }
        internal int LeafInstructionsExamined { get; private set; }
        internal int LeafSizeRejections { get; private set; }
        internal int LeafEffectRejections { get; private set; }
        internal int LeafFrameRejections { get; private set; }
        // Preserve the established metric now that bounded math helpers are admitted.
        internal int LeafHelperRejections => 0;
        internal int InlineLeafSites { get; private set; }
        internal int NumericInlineLeafSites { get; private set; }

        private bool InlineLeaf(int pc, HpirInstruction callOp, HpirCall call, int counter)
        {
            HpirFunction target = program.Functions[call.Target];
            if (!leafAdmissions.TryGetValue(call.Target, out LeafDecision decision))
            {
                ++LeafTargetsAnalyzed;
                decision = AdmitLeaf(target);
                leafAdmissions.Add(call.Target, decision);
            }
            else ++LeafAdmissionCacheHits;
            if (decision is not (LeafDecision.Inline or LeafDecision.Numeric)) return false;
            bool numeric = decision == LeafDecision.Numeric;
            int extent = HpirAbi.FrameHeaderBytes + target.FrameBytes;
            Memory(0x8b, Header, Context, StackTop, wide: true);
            Memory(0x8d, Scratch, Header, extent, wide: true);
            Memory(0x3b, Scratch, Context, StackLimit, wide: true);
            boundaries.Add((Conditional(0x87), pc));
            Count(counter);
            Count(counter + 1);
            if (target.Result != HpirWidth.Void)
            {
                (int register, int offset) = Operand(callOp.D);
                Memory(0x8d, Scratch, register, offset, wide: true);
            }
            for (int i = 0; i < target.Parameters.Count; ++i)
            {
                HpirParameter parameter = target.Parameters[i];
                Load(call.Arguments[i], (int)parameter.Width);
                StoreAt(Header, HpirAbi.FrameHeaderBytes + parameter.Offset, (int)parameter.Width);
            }
            Dictionary<int, long>? callerConstants = null;
            if (numeric)
            {
                // The native helper owns caller-saved registers, not the guest stack.
                Emit(0x41, 0x54, 0x41, 0x51); // push r12; push r9
                if (windows) Emit(0x48, 0x83, 0xec, 0x20);
                callerConstants = new(numberConstants);
                PrepareNumericConstants(target.Instructions);
            }
            else Emit(0x4d, 0x89, 0xe2); // mov r10,r12
            Memory(0x8d, Frame, Header, HpirAbi.FrameHeaderBytes, wide: true);
            if (!numeric && target.Result != HpirWidth.Void) Emit(0x4d, 0x89, 0xc8); // mov r8,r9
            int[] labels = new int[target.Instructions.Length];
            int start = image.counterStarts?[call.Target] ?? 0;
            for (int index = 0; index < target.Instructions.Length - 1; ++index)
            {
                HpirInstruction instruction = target.Instructions[index];
                int current = observe ? checked(start + index * CountersPerInstruction) : 0;
                Binary binary = SelectBinary(instruction.Op);
                if (binary.Kind != BinaryKind.None)
                    index = ScalarRun(target.Instructions, labels, index, binary, start);
                else
                {
                    Count(current);
                    Scalar(target, index, instruction, current);
                }
            }
            Count(observe ? checked(start + (target.Instructions.Length - 1) * CountersPerInstruction) : 0);
            if (target.Result != HpirWidth.Void) Load(target.Instructions[^1].A, (int)target.Result);
            if (numeric)
            {
                if (windows) Emit(0x48, 0x83, 0xc4, 0x20);
                Emit(0x41, 0x59, 0x41, 0x5c); // pop r9; pop r12
                numberConstants.Clear();
                foreach (var item in callerConstants!) numberConstants.Add(item.Key, item.Value);
            }
            else Emit(0x4d, 0x89, 0xd4); // mov r12,r10
            if (target.Result != HpirWidth.Void) StoreAt(numeric ? Scratch : Header, 0, (int)target.Result);
            if (observe) (image.inlineCounterFunctions ??= new bool[program.Functions.Count])[call.Target] = true;
            ++InlineLeafSites;
            if (numeric) ++NumericInlineLeafSites;
            return true;
        }

        private LeafDecision AdmitLeaf(HpirFunction function)
        {
            if (function.Instructions.Length is < 1 or > 24)
            {
                ++LeafSizeRejections;
                return LeafDecision.Size;
            }
            if (function.Safepoints.Count != 0 || function.Instructions[^1].Op != HpirOp.Return)
            {
                ++LeafEffectRejections;
                return LeafDecision.Effect;
            }
            bool numeric = false;
            foreach (HpirInstruction op in function.Instructions.AsSpan(0, function.Instructions.Length - 1))
            {
                ++LeafInstructionsExamined;
                switch (op.Op)
                {
                    case HpirOp.Call or HpirOp.Jump or HpirOp.Branch or HpirOp.Return:
                        ++LeafEffectRejections;
                        return LeafDecision.Effect;
                    case HpirOp.AddressOf:
                        ++LeafFrameRejections;
                        return LeafDecision.FrameAddress;
                    case HpirOp.RemF64:
                        numeric = true;
                        break;
                }
            }
            return numeric ? LeafDecision.Numeric : LeafDecision.Inline;
        }
    }
}
