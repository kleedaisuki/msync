using Msync.Core;
using Msync.Core.Llvm;

namespace Msync.Hir;

public static partial class LlvmHirLowerer
{
    private sealed partial class Lowering
    {
        private const int ReadyLoopInstructionBudget = 512;
        internal List<LlvmFunction>? loopBodies;

        private void SelectReadyLoopVersions(ReadinessFlow flow)
        {
            if (loopBodies is null || futureParameters.Count == 0) return;
            for (int index = 0, count = loopBodies.Count; index < count; ++index)
            {
                var function = loopBodies[index];
                if (trace?.Detail is { } detail)
                    detail.Run("compiler.llvm.lower.readiness.version", (Owner: this, Function: function, Flow: flow),
                        static s => s.Owner.VersionNumericLoop(s.Function, s.Flow), attributes: ReadinessAttributes(function));
                else VersionNumericLoop(function, flow);
            }
        }

        private void VersionNumericLoop(LlvmFunction function, ReadinessFlow flow)
        {
            if (!sourceFunctions.TryGetValue(function, out var source) || source.SourceFunction is not { } id
                || source.CaptureCount != 0 || !function.Arguments.All(a => a.Type.IsDoubleTy()))
            {
                trace?.Detail?.Metric("version.open_or_nonnumeric_signature", 1);
                return;
            }
            if (!function.Arguments.Any(futureParameters.Contains))
            {
                trace?.Detail?.Metric("version.inputs_already_raw", 1);
                return;
            }

            int nodes = 0, lifted = 0;
            foreach (var block in function.BasicBlocks)
            foreach (var instruction in block.Instructions)
            {
                ++nodes;
                if (ScalarOperation(instruction) is not null && flow.IsDeferred(instruction)) ++lifted;
                if (!LocalNumberInstruction(instruction))
                {
                    if (trace?.Detail is { } rejected)
                    {
                        rejected.Metric("version.nonlocal_body", 1);
                        rejected.Metric("version.rejected." + instruction.Opcode.ToString(), 1);
                    }
                    return;
                }
            }
            if (lifted == 0 || nodes > ReadyLoopInstructionBudget)
            {
                trace?.Detail?.Metric(lifted == 0 ? "version.no_lifted_work" : "version.code_budget", 1);
                return;
            }

            EmitReadyVersion(function, id);
            trace?.Detail?.Metric("version.raw_functions", 1);
            trace?.Detail?.Metric("version.lifted_sites", lifted);
            trace?.Detail?.Metric("version.cloned_instructions", nodes);
            trace?.Detail?.Metric("version.probed_parameters", function.Arguments.Count(futureParameters.Contains));
        }

        private void EmitReadyVersion(LlvmFunction function, HirFunctionId id)
        {
            // Only scalar parameters can supply pending data to this closed body.
            // One raw version serves all input combinations; failure to peek keeps
            // the original execution, including the point where a failure is demanded.
            var fast = LlvmFunction.Create(function.FunctionType, LlvmLinkage.InternalLinkage, function.Name + ".ready", module);
            sourceFunctions.Add(fast, sourceFunctions[function] with { SourceFunction = null });
            new Body(this, hir.Functions[id.Value], fast).Run();
            var cold = function.BasicBlocks[0];
            var entry = new LlvmBasicBlock(context, "number.probe", function, cold);
            var position = cold.FirstInstruction?.Source;
            foreach (var address in cold.Instructions.OfType<LlvmAllocaInstruction>().ToArray())
            {
                address.RemoveFromParent();
                entry.Append(address);
            }
            var arguments = new List<LlvmValue>(function.Arguments.Count);
            var current = entry;
            foreach (var argument in function.Arguments)
            {
                if (!futureParameters.Contains(argument)) { arguments.Add(argument); continue; }
                var flag = LlvmIntegerType.Get(context, 1);
                var pair = LlvmStructType.Get(context, [flag, argument.Type]);
                var signature = LlvmFunctionType.Get(pair, [argument.Type]);
                var binding = OperationBinding(new(LlvmRuntimeValueOperation.TryReadyNumber), signature);
                var probe = new LlvmCallInstruction(signature, binding, [argument]) { Source = position };
                current.Append(probe);
                var success = new LlvmExtractValueInstruction(probe, [0]) { Source = position };
                current.Append(success);
                var next = new LlvmBasicBlock(context, "number.ready", function, cold);
                current.Append(new LlvmCondBrInstruction(success, next, cold) { Source = position });
                current = next;
                var raw = new LlvmExtractValueInstruction(probe, [1]) { Source = position, LogicalType = argument.LogicalType };
                current.Append(raw);
                arguments.Add(raw);
            }
            var call = new LlvmCallInstruction(fast.FunctionType, fast, arguments) { Source = position, LogicalType = sourceFunctions[fast].ResultType };
            current.Append(call);
            current.Append(new LlvmReturnInstruction(context, call) { Source = position });
        }

        private bool LocalNumberInstruction(LlvmInstruction instruction) =>
            instruction switch
            {
                LlvmLoadInstruction read => read.PointerOperand is LlvmAllocaInstruction,
                LlvmStoreInstruction write => write.PointerOperand is LlvmAllocaInstruction or LlvmGetElementPtrInstruction,
                LlvmGetElementPtrInstruction field => field.PointerOperand is LlvmHeapAllocInst or LlvmAllocaInstruction or LlvmGetElementPtrInstruction,
                LlvmCallInstruction { CalledFunction: { } target } =>
                    valueOperations.TryGetValue(target, out var operation) && operation.Operation == LlvmRuntimeValueOperation.DemandBool,
                LlvmAllocaInstruction or LlvmHeapAllocInst or LlvmBinaryOperator
                    or LlvmUnaryOperator or LlvmCmpInstruction or LlvmCondBrInstruction or LlvmUncondBrInstruction
                    or LlvmReturnInstruction or LlvmPhiInstruction or LlvmUnreachableInstruction => true,
                _ => false
            };
    }
}
