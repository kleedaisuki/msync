using System.Runtime.CompilerServices;
using Msync.Core;
using Msync.Core.Hpir;
using Msync.Core.Native;
using NativePathValue = Msync.Core.Native.NativePath;

namespace Msync.Runtime.Hpir;

internal static unsafe partial class HpirExecutor
{
    private static int CallLiveTransfer(HpirProgram program, ref HpirHeap? heap, ref HpirWork? work,
        HpirStack.Frame* active, HpirDiagnostics diagnostics, RuntimeProfile.HpirFunctionCensus? counts, int pc,
        HpirImport import, HpirCall call, byte* frame, int destination, ExecutionOptions? options, CancellationToken token,
        BindingContext? binding, HpirTransferTextInput number = default)
    {
        var (text, layout) = HpirLiveTransferImports.Decode(import.Binding);
        NativePathValue target = PathOperand(frame, call.Arguments[^1], false, default).ToHost(contextual: true);
        bool snapshot = import.Service == HpirService.LivePathSnapshotTransfer;
        NativePathValue? source = text || snapshot ? null : PathOperand(frame, call.Arguments[0], false, default).ToHost(contextual: true);
        string? selection = import.Service == HpirService.LiveTransferSelection
            ? program.TextLiterals[Unsafe.ReadUnaligned<int>((byte*)Read<nint>(frame, call.Arguments[0]) + HpirPathSelectionImports.PatternOffset)]
            : null;
        var site = new HpirWorkSite(options?.Timeline, diagnostics.Source(active->Function, pc), active->Function, pc);
        work ??= new(token);
        HpirTransferTextInput content = !text ? default : import.Service switch
        {
            HpirService.LiveTransferFutureText => BorrowTransferText(work, Read<nint>(frame, call.Arguments[0])),
            HpirService.LiveTransferBoolText => HpirFuture.BorrowBoolText(Read<nint>(frame, call.Arguments[0]), work),
            HpirService.LiveTransferNumberText => number,
            _ => new(CopyText(Read<nint>(frame, call.Arguments[0])))
        };
        nint cell = layout < 0 ? 0 : Allocate(program, ref heap, active, pc, layout, 1, diagnostics, counts, clear: false);
        var launched = snapshot
            ? work.SubmitPathSnapshot(CopyPathSnapshot(Read<nint>(frame, call.Arguments[0]), site, options?.DryRun == true, token),
                target, options, binding, site)
            : work.SubmitLiveTransfer(source, content, target, options, binding, site, selection);
        if (layout >= 0)
        {
            HpirFuture.PublishBool(cell, launched);
            Write(frame, destination, cell);
        }
        work.TrackTransfer(launched.JobId, (nint)active, cell, heap);
        return launched.JobId;
    }

    private static NativePathValue[] CopyPathSnapshot(nint snapshot, HpirWorkSite site, bool dryRun, CancellationToken token)
    {
        using RuntimeTimelineScope? trace = site.Begin("hpir.effect.path_snapshot");
        ulong length = *(ulong*)snapshot;
        try
        {
            trace?.SetMetric("paths.selected", (long)length);
            if (dryRun || length == 0) return [];
            var paths = new NativePathValue[checked((int)length)];
            var items = (HpirPathValue*)*(nint*)(snapshot + HpirTransformImports.VectorData);
            nint directoryAddress = 0, homeAddress = 0;
            string? directory = null, home = null;
            int anchorReads = 0;
            for (int index = 0; index < paths.Length; ++index)
            {
                token.ThrowIfCancellationRequested();
                ref readonly HpirPathValue path = ref items[index];
                if (path.Directory != directoryAddress)
                {
                    directoryAddress = path.Directory;
                    directory = HpirPathValue.ReadAnchor(directoryAddress);
                    if (directoryAddress != 0) ++anchorReads;
                }
                if (path.Home != homeAddress)
                {
                    homeAddress = path.Home;
                    home = HpirPathValue.ReadAnchor(homeAddress);
                    if (homeAddress != 0) ++anchorReads;
                }
                paths[index] = path.ToHost(directory, home);
            }
            trace?.SetMetric("paths.copied", paths.Length);
            trace?.SetMetric("anchors.materialized", anchorReads);
            return paths;
        }
        catch (Exception error) when (error is OverflowException or OutOfMemoryException)
        {
            string message = error is OverflowException
                ? "Range<Path> transfer exceeds the addressable cohort extent"
                : $"Range<Path> transfer could not allocate host metadata for {length} paths";
            var cause = new MsyncException(message, site.Source, error) { DiagnosticCode = "E0300" };
            trace?.Fail(cause);
            throw cause;
        }
        catch (Exception error) { trace?.Fail(error); throw; }
    }

    private static void CallPathSelection(HpirProgram program, ref HpirHeap? heap, HpirStack.Frame* active,
        HpirDiagnostics diagnostics, RuntimeProfile.HpirFunctionCensus? counts, int pc, HpirImport import,
        HpirCall call, byte* frame, int destination)
    {
        HpirPathValue path = PathOperand(frame, call.Arguments[0], false, default);
        int pattern = Read<int>(frame, call.Arguments[1]);
        nint plan = Allocate(program, ref heap, active, pc, import.Binding, 1, diagnostics, counts, clear: false);
        Unsafe.WriteUnaligned((void*)plan, path);
        Unsafe.WriteUnaligned((byte*)plan + HpirPathSelectionImports.PatternOffset, pattern);
        int recipe = call.Arguments.Count == 3 ? Read<int>(frame, call.Arguments[2]) : -1;
        Unsafe.WriteUnaligned((byte*)plan + HpirPathSelectionImports.RecipeOffset, recipe);
        Write(frame, destination, plan);
    }

    private static HpirTransferTextInput BorrowTransferText(HpirWork work, nint address)
    {
        if (address == 0) return new(null);
        var completion = *(HpirTextCompletion*)address;
        return completion.Kind switch
        {
            HpirTextCompletionKind.Ready => new(completion.Text == 0 ? null : CopyText(completion.Text)),
            HpirTextCompletionKind.Input or HpirTextCompletionKind.FileRead => new(null, work.UseInEffect<string?>(completion.Job)),
            HpirTextCompletionKind.Concat => BorrowConcatTransferText(work, address),
            _ => new(null, Process: work.UseProcessInEffect(((HpirProcessHandle*)completion.Dependency)->Job),
                Stderr: completion.Kind == HpirTextCompletionKind.ProcessStderr)
        };
    }
}
