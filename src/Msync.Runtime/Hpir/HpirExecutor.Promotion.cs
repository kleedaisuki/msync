using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Msync.Core;
using Msync.Core.Hpir;

namespace Msync.Runtime.Hpir;

internal static unsafe partial class HpirExecutor
{
    private enum MachineMode : byte { Physical, Adaptive, Eager, Llvm }

    private static MachineMode ConfiguredMode() => Environment.GetEnvironmentVariable("MSYNC_JIT")?.ToLowerInvariant() switch
    {
        "off" or "0" or "false" or "linked" => MachineMode.Physical,
        "llvm" => MachineMode.Llvm,
        "force" => MachineMode.Eager,
        _ => MachineMode.Adaptive
    };

    private ref struct MachineExecution(HpirMachineImage.State* state)
    {
        private const long MinimumWork = 16 * 1024;
        private const int WorkPerInstruction = 64, NativeCallsToLink = 4;

        private enum Decision : byte { Disabled, Watching, Unsupported, Promoted, Unavailable, Cancelled, Failed }

        private struct Heat
        {
            internal long Work;
            internal int NativeCalls;
        }

        private HpirMachineImage? owned;
        private HpirMachineImage.Cursor cursor;
        private HpirDiagnostics diagnostics;
        private MachineAllocationOwner? allocator;
        private CancellationTokenRegistration cancellation;
        private nint* literals, globals;
        private Heat[]? heat;
        private Decision decision;
        private bool requiresLlvm;

        internal readonly bool Watching => heat is not null && decision != Decision.Unavailable;
        internal readonly bool Eager => decision == Decision.Watching && heat is null;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly bool Ready(int id) => cursor.Active && cursor.Contains(id);

        internal void Start(HpirProgram program, HpirMachineImage? image, MachineMode mode, nint* literalAddresses,
            nint* globalAddresses, HpirDiagnostics diagnostics, CancellationToken token)
        {
            literals = literalAddresses;
            globals = globalAddresses;
            this.diagnostics = diagnostics;
            if (image is not null)
            {
                Activate(image, token);
                return;
            }
            if (mode == MachineMode.Physical) return;
            requiresLlvm = mode == MachineMode.Llvm;
            if (!requiresLlvm && !HpirMachineImage.IsSupported)
            {
                decision = Decision.Unsupported;
                return;
            }

            if (mode == MachineMode.Adaptive) heat = new Heat[program.Functions.Count];
            decision = Decision.Watching;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void Charge(int id, int instructions) => heat![id].Work += instructions;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly bool Hot(HpirProgram program, int id) =>
            heat![id].Work >= Budget(program.Functions[id]);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool HeatCall(int id) => ++heat![id].NativeCalls >= NativeCallsToLink;

        private static long Budget(HpirFunction function)
            => Math.Max(MinimumWork, (long)function.Instructions.Length * WorkPerInstruction);

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal void Promote(HpirProgram program, int from, int instruction, int target, int resumeAt, string trigger,
            HpirDiagnostics diagnostics, ExecutionOptions? options, CancellationToken token)
        {
            using RuntimeTimelineScope? trace = options?.Timeline?.Begin("hpir.machine.promote");
            SourceSpan? origin = null;
            if (trace is not null)
            {
                trace.SetAttribute("trigger", trigger);
                trace.SetAttribute("jit.backend", requiresLlvm || RuntimeInformation.ProcessArchitecture != Architecture.X64
                    ? "llvm" : "x64");
                trace.SetAttribute("function.id", from.ToString(CultureInfo.InvariantCulture));
                trace.SetAttribute("function.name", program.Functions[from].Name);
                trace.SetMetric("instruction", instruction);
                trace.SetAttribute("resume.function.id", target.ToString(CultureInfo.InvariantCulture));
                trace.SetAttribute("resume.function.name", program.Functions[target].Name);
                trace.SetMetric("resume.instruction", resumeAt);
                origin = diagnostics.MachineOrigin(from, instruction, atEntry: heat is null);
                trace.SetSource(origin);
                if (heat is not null)
                {
                    trace.SetMetric("guest.instruction_budget", Budget(program.Functions[target]));
                    trace.SetMetric("guest.instructions_observed", heat[target].Work);
                    trace.SetMetric("guest.native_waiting_calls", heat[target].NativeCalls);
                    trace.SetMetric("guest.native_waiting_call_budget", NativeCallsToLink);
                    trace.SetAttribute("cache", "miss");
                }
            }
            try
            {
                token.ThrowIfCancellationRequested();
                if (heat is null)
                    owned = HpirMachineImage.Compile(program, options?.Profile is not null, options?.Timeline, token,
                        useLlvm: requiresLlvm);
                else
                {
                    owned ??= new(program, options?.Profile is not null);
                    owned.PublishFunction(target, options?.Timeline, token);
                }
                if (!cursor.Active) Activate(owned, token);
                decision = Decision.Promoted;
            }
            catch (PlatformNotSupportedException unavailable) when (!requiresLlvm)
            {
                decision = Decision.Unavailable;
                trace?.SetAttribute("reason", unavailable.Message);
            }
            catch (Exception error)
            {
                decision = error is OperationCanceledException ? Decision.Cancelled : Decision.Failed;
                trace?.SetAttribute("decision", DecisionName());
                Exception failure = error;
                if (error is PlatformNotSupportedException or MsyncException { DiagnosticCode: "E0402" })
                    failure = new MsyncException(error.Message, origin
                        ?? diagnostics.MachineOrigin(from, instruction, atEntry: heat is null), error)
                    { DiagnosticCode = "E0402" };
                trace?.Fail(failure);
                if (!ReferenceEquals(failure, error)) throw failure;
                throw;
            }
            trace?.SetAttribute("decision", DecisionName());
        }

        private void Activate(HpirMachineImage image, CancellationToken token)
        {
            if (image.CounterCount != 0)
                state->Counters = (ulong*)NativeMemory.AllocZeroed((nuint)image.CounterCount, sizeof(ulong));
            cursor = image.Open(state);
            cursor.LinkBanks(literals, globals);
            if (image.Program.Imports.Any(static import => import.Service is HpirService.AllocateObject
                or HpirService.ProcessExit or HpirService.ProcessSuccess or HpirService.FutureLift))
            {
                allocator = diagnostics.OwnMachineAllocation(image.UsesLlvm ? null : &state->AllocationWindow);
                state->AllocationOwner = allocator.Handle;
                state->AllocationCallback = MachineAllocationOwner.Entry;
            }
            if (token.CanBeCanceled)
                cancellation = token.UnsafeRegister(static address =>
                    Volatile.Write(ref ((HpirMachineImage.State*)(nint)address!)->Canceled, 1), (nint)state);
        }

        internal readonly int Enter(ref HpirStack stack, int pc, byte* frame, nint innermostWorkFrame, HpirHeap? heap)
        {
            allocator?.Attach(heap);
            return cursor.Enter(ref stack, pc, frame, innermostWorkFrame);
        }

        internal readonly void ThrowAllocationFailure() => allocator?.ThrowIfFailed();

        internal readonly void Publish(RuntimeProfile.HpirCensus census) => cursor.Publish(census);

        internal readonly void Record(RuntimeTimelineScope? trace, MachineMode mode)
        {
            if (trace is null || decision == Decision.Disabled) return;
            trace.SetAttribute("machine.promotion", DecisionName());
            if (owned is null) return;
            if (cursor.Active)
            {
                trace.SetAttribute("jit.backend", owned.Backend);
                trace.SetAttribute("dispatch.engine", mode == MachineMode.Adaptive
                    ? $"physical.interpreter+machine.{owned.Backend}" : $"machine.{owned.Backend}");
            }
            trace.SetMetric("machine.compiled_functions", owned.CompiledCount);
            trace.SetMetric("machine.code_bytes", owned.CodeBytes);
            if (owned.UsesLlvm) trace.SetMetric("machine.object_bytes", owned.ObjectBytes);
        }

        private readonly string DecisionName() => decision switch
        {
            Decision.Watching => "below-budget",
            Decision.Unsupported => "unsupported",
            Decision.Promoted => "promoted",
            Decision.Unavailable => "unavailable",
            Decision.Cancelled => "cancelled",
            Decision.Failed => "failed",
            _ => "disabled"
        };

        public void Dispose()
        {
            try
            {
                cancellation.Dispose();
                allocator?.Dispose();
                owned?.Dispose();
            }
            finally { NativeMemory.Free(state->Counters); }
        }
    }
}
