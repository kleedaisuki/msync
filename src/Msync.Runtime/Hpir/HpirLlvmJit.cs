using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Msync.Core;

namespace Msync.Runtime.Hpir;

internal sealed unsafe partial class HpirLlvmJit : IDisposable
{
    private static readonly Lazy<Native> Library = new(Load);
    private readonly object gate = new();
    private readonly Native api;
    private readonly List<nint> trackers = [];
    private readonly ConcurrentQueue<string> errors = new();
    private GCHandle errorHandle;
    private nint jit, targetMachine;
    private long emittedObjectBytes, emittedTextBytes, emittedObjects;
    private string? objectObservationFailure;
    private readonly bool observeObjects;
    private bool objectTransformInstalled;
    private List<byte[]>? capturedObjects;
    private RuntimeTimeline? objectTimeline;
    private string? objectParentSpan;
    private string? objectCaptureFailure;
    private int capturedBytes;

    internal static bool IsSupported => SupportedPlatform && Library.Value.Available;
    private static bool SupportedPlatform => (OperatingSystem.IsLinux() || OperatingSystem.IsWindows())
        && RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64;
    internal string Triple { get; }
    internal string DataLayout { get; }
    internal string Version => api.Version;
    internal string LibraryPath => api.Path;
    internal string ObjectRecipe => api.OrcRecipe;
    internal HpirLlvmHash? Hash => api.Hash;
    internal string Cpu { get; private set; } = "";
    internal string Features { get; private set; } = "";
    internal long ObjectBytes { get; private set; }
    internal long TextBytes { get; private set; }
    internal const string Pipeline = "function(sroa,early-cse,simplifycfg,instcombine,gvn,sccp,adce,simplifycfg)";
    private static readonly byte[] PipelineBytes = Encoding.UTF8.GetBytes(Pipeline + "\0");
    internal const int CodegenOptimization = 1;
    internal const int MaximumCaptureBytes = 8 * 1024 * 1024;

    internal HpirLlvmJit(bool observeObjects = false) : this(observeObjects, null) { }

    internal HpirLlvmJit(bool observeObjects, IReadOnlyList<Msync.Core.Hpir.HpirFunction>? functions)
    {
        if (!SupportedPlatform) throw new PlatformNotSupportedException("LLVM ORC requires Linux or Windows x64/ARM64.");
        api = Library.Value;
        this.observeObjects = observeObjects;
        this.functions = functions;
        if (!api.Available) throw new PlatformNotSupportedException(api.Failure);
        try
        {
            jit = CreateExecutionSession();
            errorHandle = GCHandle.Alloc(this);
            api.SetErrorReporter(api.GetSession(jit), &ReportError, GCHandle.ToIntPtr(errorHandle));
            if (observeObjects) InstallObjectTransform();
            Triple = Text(api.GetTriple(jit));
            DataLayout = Text(api.GetDataLayout(jit));
            nint generator = 0;
            Check(api.CreateProcessGenerator(&generator, api.GetGlobalPrefix(jit), 0, 0), "link process symbols");
            api.AddGenerator(api.GetDylib(jit), generator);
        }
        catch (Exception failure)
        {
            nint cleanup = Cleanup();
            if (cleanup != 0) throw new AggregateException(failure, Error(cleanup, "dispose failed execution session"));
            throw;
        }
    }

    internal nint[] Compile(string module, IReadOnlyList<string> symbols, RuntimeTimeline? timeline, CancellationToken token)
        => Compile(module, symbols, timeline, token, false, out _);

    internal nint[] Compile(string module, IReadOnlyList<string> symbols, RuntimeTimeline? timeline,
        CancellationToken token, out byte[][] objects)
        => Compile(module, symbols, timeline, token, true, out objects);

    private nint[] Compile(string module, IReadOnlyList<string> symbols, RuntimeTimeline? timeline,
        CancellationToken token, bool capture, out byte[][] objects)
    {
        objects = [];
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(jit == 0, this);
            using RuntimeTimelineScope? trace = timeline?.Begin("hpir.llvm.compile");
            trace?.SetAttribute("backend", "llvm.orc");
            trace?.SetAttribute("llvm.version", api.Version);
            trace?.SetAttribute("llvm.library", api.Path);
            trace?.SetAttribute("target.triple", Triple);
            trace?.SetAttribute("codegen.optimization", CodegenOptimization.ToString(CultureInfo.InvariantCulture));
            trace?.SetAttribute("object.inspected", observeObjects ? "true" : "false");
            trace?.SetAttribute("object.recipe", ObjectRecipe);
            trace?.SetAttribute("orc.partition_bridge", api.AddPartitionModule == null ? "unavailable" : "v1");
            trace?.SetMetric("symbols", symbols.Count);
            nint context = 0, safeContext = 0, ir = 0, safeModule = 0, tracker = 0;
            long objectStart = emittedObjectBytes, textStart = emittedTextBytes, countStart = emittedObjects;
            objectObservationFailure = null;
            objectCaptureFailure = null;
            capturedBytes = 0;
            bool committed = false;
            Exception? compileFailure = null;
            bool nativeReplayed = false;
            materializeSpan = null;
            try
            {
                token.ThrowIfCancellationRequested();
                if (capture)
                {
                    InstallObjectTransform();
                    try { capturedObjects = []; }
                    catch (Exception failure) { objectCaptureFailure = failure.Message; }
                }
                objectTimeline = timeline;
                objectParentSpan = trace?.Id;
                context = api.CreateContext();
                safeContext = api.WrapContext(context);
                ir = Parse(module, context, timeline);
                api.SetTarget(ir, api.GetTriple(jit));
                api.SetDataLayout(ir, api.GetDataLayout(jit));
                Optimize(ir, timeline, token);
                safeModule = api.WrapModule(ir, safeContext);
                ir = 0;
                tracker = api.CreateTracker(api.GetDylib(jit));
                AddModule(tracker, ref safeModule, timeline, token);
                nint[] entries = Lookup(symbols, timeline, token);
                if (capturedObjects is { } retained && objectCaptureFailure is null)
                {
                    try { objects = retained.ToArray(); }
                    catch (Exception failure) { objectCaptureFailure = failure.Message; }
                }
                trackers.Add(tracker);
                tracker = 0;
                ObjectBytes += emittedObjectBytes - objectStart;
                TextBytes += emittedTextBytes - textStart;
                committed = true;
                return entries;
            }
            catch (Exception failure)
            {
                if (tracker != 0)
                {
                    nint cleanup = api.RemoveTracker(tracker);
                    if (cleanup != 0) failure = new AggregateException(failure, Error(cleanup, "remove failed module"));
                }
                SourceSpan? origin = ReplayNativePhases(timeline, trace?.Id, failure);
                nativeReplayed = true;
                if (origin is { } source && failure is MsyncException { Span: null } diagnostic)
                    failure = new MsyncException(diagnostic.Message, source, diagnostic) { DiagnosticCode = diagnostic.DiagnosticCode };
                compileFailure = failure;
                trace?.Fail(failure);
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
                throw;
            }
            finally
            {
                if (!nativeReplayed) ReplayNativePhases(timeline, trace?.Id, compileFailure);
                trace?.SetAttribute("module.published", committed ? "true" : "false");
                trace?.SetMetric("object.bytes", emittedObjectBytes - objectStart);
                trace?.SetMetric("object.text_bytes", emittedTextBytes - textStart);
                trace?.SetMetric("object.files", emittedObjects - countStart);
                if (objectObservationFailure is { } inspection)
                    trace?.SetAttribute("object.inspection_error", inspection);
                trace?.SetMetric("objects.captured", objects.Length);
                if (capture)
                {
                    trace?.SetAttribute("objects.capture_outcome", objectCaptureFailure is null ? "retained" : "declined");
                    if (objectCaptureFailure is { } reason) trace?.SetAttribute("objects.capture_reason", reason);
                }
                capturedObjects = null;
                objectTimeline = null;
                objectParentSpan = null;
                if (tracker != 0) api.ReleaseTracker(tracker);
                if (safeModule != 0) api.DisposeSafeModule(safeModule);
                if (ir != 0) api.DisposeModule(ir);
                // The wrapper shares context ownership with modules transferred to ORC.
                if (safeContext != 0) api.DisposeSafeContext(safeContext);
                else if (context != 0) api.DisposeContext(context);
            }
        }
    }

    internal nint[] LoadObjects(IReadOnlyList<byte[]> objects, IReadOnlyList<string> symbols,
        RuntimeTimeline? timeline, CancellationToken token)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(jit == 0, this);
            using RuntimeTimelineScope? trace = timeline?.Begin("hpir.llvm.load_objects");
            trace?.SetAttribute("llvm.version", api.Version);
            trace?.SetAttribute("target.triple", Triple);
            trace?.SetAttribute("object.inspected", observeObjects ? "true" : "false");
            trace?.SetAttribute("object.recipe", ObjectRecipe);
            trace?.SetMetric("symbols", symbols.Count);
            trace?.SetMetric("objects", objects.Count);
            nint tracker = 0;
            int added = 0;
            long objectStart = emittedObjectBytes, textStart = emittedTextBytes, bytes = 0;
            bool committed = false;
            objectObservationFailure = null;
            objectTimeline = timeline;
            objectParentSpan = trace?.Id;
            try
            {
                token.ThrowIfCancellationRequested();
                tracker = api.CreateTracker(api.GetDylib(jit));
                foreach (byte[] image in objects)
                {
                    bytes += image.LongLength;
                    AddObject(tracker, image, timeline, token);
                    added++;
                }
                nint[] entries = Lookup(symbols, timeline, token, objectCode: true);
                trackers.Add(tracker);
                tracker = 0;
                ObjectBytes += emittedObjectBytes - objectStart;
                TextBytes += emittedTextBytes - textStart;
                committed = true;
                return entries;
            }
            catch (Exception failure)
            {
                if (tracker != 0)
                {
                    nint cleanup = api.RemoveTracker(tracker);
                    if (cleanup != 0) failure = new AggregateException(failure, Error(cleanup, "remove failed objects"));
                }
                trace?.Fail(failure);
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
                throw;
            }
            finally
            {
                trace?.SetAttribute("objects.published", committed ? "true" : "false");
                trace?.SetMetric("input.bytes", bytes);
                trace?.SetMetric("objects.added", added);
                trace?.SetMetric("object.bytes", emittedObjectBytes - objectStart);
                trace?.SetMetric("object.text_bytes", emittedTextBytes - textStart);
                if (objectObservationFailure is { } inspection)
                    trace?.SetAttribute("object.inspection_error", inspection);
                objectTimeline = null;
                objectParentSpan = null;
                if (tracker != 0) api.ReleaseTracker(tracker);
            }
        }
    }

    private void AddObject(nint tracker, byte[] image, RuntimeTimeline? timeline, CancellationToken token)
    {
        using RuntimeTimelineScope? trace = timeline?.Begin("hpir.llvm.add_object");
        trace?.SetMetric("input.bytes", image.LongLength);
        nint buffer = 0;
        try
        {
            token.ThrowIfCancellationRequested();
            fixed (byte* bytes = image)
            fixed (byte* name = "msync-hpir-object\0"u8)
                buffer = api.CreateBuffer(bytes, (nuint)image.Length, name);
            nint transferred = buffer;
            buffer = 0;
            Check(api.AddObject(jit, tracker, transferred), "add reusable object");
        }
        catch (Exception failure) { trace?.Fail(failure); throw; }
        finally { if (buffer != 0) api.DisposeBuffer(buffer); }
    }

    private nint Parse(string source, nint context, RuntimeTimeline? timeline)
    {
        using RuntimeTimelineScope? trace = timeline?.Begin("hpir.llvm.parse");
        byte[] bytes = Encoding.UTF8.GetBytes(source);
        trace?.SetMetric("ir.utf8_bytes", bytes.Length);
        nint buffer = 0, module = 0, message = 0;
        try
        {
            fixed (byte* text = bytes)
            fixed (byte* name = "msync-hpir\0"u8)
                buffer = api.CreateBuffer(text, (nuint)bytes.Length, name);
            if (api.Parse(context, buffer, &module, &message) != 0)
                throw Failure("parse generated IR", Text(message));
            return module;
        }
        catch (Exception failure) { trace?.Fail(failure); throw; }
        finally
        {
            if (message != 0) api.DisposeMessage(message);
            if (buffer != 0) api.DisposeBuffer(buffer);
        }
    }

    private void Optimize(nint module, RuntimeTimeline? timeline, CancellationToken token)
    {
        using RuntimeTimelineScope? trace = timeline?.Begin("hpir.llvm.optimize");
        trace?.SetAttribute("pipeline", Pipeline);
        trace?.SetAttribute("pipeline.scope", "function");
        trace?.SetMetric("pipeline.configured_function_passes", Pipeline.AsSpan().Count(',') + 1);
        trace?.SetAttribute("verify_each", "false");
        nint options = api.CreatePassOptions();
        try
        {
            token.ThrowIfCancellationRequested();
            if (targetMachine == 0) CreateOptimizationTarget(timeline);
            api.SetVerifyEach(options, 0);
            fixed (byte* pipeline = PipelineBytes)
                Check(api.RunPasses(module, pipeline, targetMachine, options), "optimize generated IR");
            token.ThrowIfCancellationRequested();
        }
        catch (Exception failure) { trace?.Fail(failure); throw; }
        finally { api.DisposePassOptions(options); }
    }

    private void CreateOptimizationTarget(RuntimeTimeline? timeline)
    {
        using RuntimeTimelineScope? trace = timeline?.Begin("hpir.llvm.optimization_target");
        try { targetMachine = CreateTargetMachine((byte*)api.GetTriple(jit), 2); }
        catch (Exception failure) { trace?.Fail(failure); throw; }
    }

    private void AddModule(nint tracker, ref nint module, RuntimeTimeline? timeline, CancellationToken token)
    {
        using RuntimeTimelineScope? trace = timeline?.Begin("hpir.llvm.add_module");
        try
        {
            token.ThrowIfCancellationRequested();
            nint transferred = module;
            module = 0;
            // AddLLVMIRModuleWithRT consumes the module on both success and failure.
            nint error = api.AddPartitionModule == null
                ? api.AddModule(jit, tracker, transferred)
                : api.AddPartitionModule(jit, tracker, transferred, timeline is null ? 0 : 1);
            Check(error, "add optimized module");
        }
        catch (Exception failure) { trace?.Fail(failure); throw; }
    }

    private nint[] Lookup(IReadOnlyList<string> symbols, RuntimeTimeline? timeline, CancellationToken token,
        bool objectCode = false)
    {
        using RuntimeTimelineScope? trace = timeline?.Begin(objectCode ? "hpir.llvm.link_objects" : "hpir.llvm.materialize");
        if (!objectCode) materializeSpan = trace?.Id;
        objectParentSpan = trace?.Id;
        if (!objectCode)
            trace?.SetAttribute("codegen.optimization", CodegenOptimization.ToString(CultureInfo.InvariantCulture));
        long objectStart = emittedObjectBytes, textStart = emittedTextBytes;
        var entries = new nint[symbols.Count];
        try
        {
            Span<byte> shortName = stackalloc byte[128];
            for (int i = 0; i < entries.Length; ++i)
            {
                token.ThrowIfCancellationRequested();
                string symbol = symbols[i];
                int capacity = Encoding.UTF8.GetMaxByteCount(symbol.Length);
                Span<byte> name = capacity < shortName.Length ? shortName : new byte[capacity + 1];
                name[Encoding.UTF8.GetBytes(symbol, name)] = 0;
                ulong address = 0;
                nint error;
                fixed (byte* utf8 = name) error = api.Lookup(jit, &address, utf8);
                if (error != 0) throw Error(error, $"materialize '{symbol}'");
                if (address == 0) throw Failure($"materialize '{symbol}'", "ORC returned a null entry address");
                entries[i] = (nint)address;
                trace?.SetMetric("symbols.materialized", i + 1);
            }
            token.ThrowIfCancellationRequested();
            if (errors.TryPeek(out _)) throw Failure("materialize module", DrainErrors());
            return entries;
        }
        catch (Exception failure) { trace?.Fail(failure); throw; }
        finally
        {
            trace?.SetMetric("object.bytes", emittedObjectBytes - objectStart);
            trace?.SetMetric("object.text_bytes", emittedTextBytes - textStart);
        }
    }

    private nint CreateExecutionSession()
    {
        nint builder = api.CreateJitBuilder();
        try
        {
            nint triple = api.GetDefaultTriple();
            try
            {
                // Both calls consume their input. Keep IR O2 independent of the
                // cheaper native pipeline: materialization dominates short runs.
                nint machine = CreateTargetMachine((byte*)triple, CodegenOptimization);
                nint targetBuilder = api.CreateTargetBuilder(machine);
                api.SetTargetBuilder(builder, targetBuilder);
            }
            finally { api.DisposeMessage(triple); }
            nint created = 0, consumed = builder;
            builder = 0;
            Check(api.CreateJit(&created, consumed), "create execution session");
            return created;
        }
        finally { if (builder != 0) api.DisposeJitBuilder(builder); }
    }

    private nint CreateTargetMachine(byte* triple, int optimization)
    {
        nint target = 0, error = 0;
        if (api.GetTarget(triple, &target, &error) != 0)
        {
            string reason = Text(error);
            api.DisposeMessage(error);
            throw Failure("select target", reason);
        }
        nint cpu = api.GetHostCpu(), features = api.GetHostFeatures();
        try
        {
            Cpu = Text(cpu);
            Features = Text(features);
            nint machine = api.CreateTargetMachine(target, triple, (byte*)cpu, (byte*)features, optimization, 2, 1);
            return machine != 0 ? machine : throw Failure("create target machine", Text((nint)triple));
        }
        finally { api.DisposeMessage(cpu); api.DisposeMessage(features); }
    }

    private void Check(nint error, string operation)
    {
        if (error != 0) throw Error(error, operation);
    }

    private MsyncException Error(nint error, string operation)
    {
        nint message = api.GetErrorMessage(error);
        string detail;
        try { detail = Text(message); }
        finally { api.DisposeErrorMessage(message); }
        string reported = DrainErrors();
        return Failure(operation, reported.Length == 0 ? detail : $"{detail}; {reported}");
    }

    private string DrainErrors()
    {
        List<string> messages = [];
        while (errors.TryDequeue(out string? error)) messages.Add(error);
        return string.Join("; ", messages);
    }

    private static MsyncException Failure(string operation, string detail) =>
        new($"LLVM ORC could not {operation}: {detail}") { DiagnosticCode = "E0402" };

    private static string Text(nint address) => Marshal.PtrToStringUTF8(address) ?? "";

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ReportError(nint state, nint error)
    {
        Native native = Library.Value;
        nint message = native.GetErrorMessage(error);
        try
        {
            var owner = (HpirLlvmJit)GCHandle.FromIntPtr(state).Target!;
            owner.errors.Enqueue(Text(message));
        }
        finally { native.DisposeErrorMessage(message); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint ObserveObject(nint state, nint* buffer)
    {
        var owner = (HpirLlvmJit)GCHandle.FromIntPtr(state).Target!;
        if (owner.capturedObjects is { } capture && owner.objectCaptureFailure is null)
        {
            try { owner.CaptureObject(*buffer, capture); }
            catch (Exception error)
            {
                lock (capture)
                {
                    owner.objectCaptureFailure ??= error.Message;
                    capture.Clear();
                }
            }
        }
        if (owner.observeObjects)
        {
            try { owner.MeasureObject(*buffer); }
            catch (Exception error) { owner.objectObservationFailure ??= error.Message; }
        }
        return 0;
    }

    private void CaptureObject(nint buffer, List<byte[]> capture)
    {
        using IDisposable? parent = AttachObjectTimeline();
        using RuntimeTimelineScope? trace = objectTimeline?.Begin("hpir.llvm.capture_object");
        try
        {
            lock (capture)
            {
                if (objectCaptureFailure is not null) return;
                nuint length = api.GetBufferSize(buffer);
                if (length > (nuint)(MaximumCaptureBytes - capturedBytes))
                {
                    objectCaptureFailure = $"Native objects exceed the {MaximumCaptureBytes} byte capture budget";
                    capture.Clear();
                    trace?.SetAttribute("capture.outcome", "over-budget");
                    trace?.SetMetric("object.bytes", checked((long)length));
                    return;
                }
                int size = (int)length;
                byte[] copy = new ReadOnlySpan<byte>(api.GetBufferStart(buffer), size).ToArray();
                capture.Add(copy);
                capturedBytes += size;
                trace?.SetMetric("object.bytes", size);
            }
        }
        catch (Exception failure) { trace?.Fail(failure); throw; }
    }

    private void InstallObjectTransform()
    {
        if (objectTransformInstalled) return;
        api.SetObjectTransform(api.GetObjectTransform(jit), &ObserveObject, GCHandle.ToIntPtr(errorHandle));
        objectTransformInstalled = true;
    }

    private void MeasureObject(nint buffer)
    {
        using IDisposable? parent = AttachObjectTimeline();
        using RuntimeTimelineScope? trace = objectTimeline?.Begin("hpir.llvm.inspect_object");
        long bytes = checked((long)api.GetBufferSize(buffer));
        trace?.SetMetric("object.bytes", bytes);
        Interlocked.Add(ref emittedObjectBytes, bytes);
        Interlocked.Increment(ref emittedObjects);
        nint message = 0;
        nint binary = api.CreateBinary(buffer, 0, &message);
        if (binary == 0)
        {
            try { objectObservationFailure ??= Text(message); }
            finally { api.DisposeMessage(message); }
            trace?.SetAttribute("inspection.outcome", "unavailable");
            trace?.Fail(Failure("inspect native object", objectObservationFailure));
            return;
        }
        nint section = api.GetSections(binary);
        long text = 0;
        try
        {
            while (section != 0 && api.SectionAtEnd(binary, section) == 0)
            {
                string name = Text(api.GetSectionName(section));
                if (name == ".text" || name.StartsWith(".text.", StringComparison.Ordinal)
                    || name.StartsWith(".text$", StringComparison.Ordinal)
                    || name == ".ltext" || name.StartsWith(".ltext.", StringComparison.Ordinal))
                    text = checked(text + (long)api.GetSectionSize(section));
                api.NextSection(section);
            }
            Interlocked.Add(ref emittedTextBytes, text);
            trace?.SetMetric("object.text_bytes", text);
            trace?.SetAttribute("inspection.outcome", "inspected");
        }
        finally
        {
            if (section != 0) api.DisposeSection(section);
            api.DisposeBinary(binary);
        }
    }

    private IDisposable? AttachObjectTimeline() => objectTimeline is { } timeline && objectParentSpan is { } parent
        ? timeline.Attach(parent) : null;

    public void Dispose()
    {
        lock (gate)
        {
            nint error = Cleanup();
            if (error != 0) throw Error(error, "dispose execution session");
        }
    }

    private nint Cleanup()
    {
        foreach (nint tracker in trackers) api.ReleaseTracker(tracker);
        trackers.Clear();
        nint error = jit == 0 ? 0 : api.DisposeJit(jit);
        jit = 0;
        if (errorHandle.IsAllocated) errorHandle.Free();
        if (targetMachine != 0) api.DisposeTargetMachine(targetMachine);
        targetMachine = 0;
        return error;
    }

    private static Native Load()
    {
        if (!SupportedPlatform) return new("LLVM ORC requires Linux or Windows x64/ARM64.");
        string? configured = Environment.GetEnvironmentVariable("MSYNC_LLVM_LIBRARY");
        string[] names = OperatingSystem.IsWindows() ? ["LLVM-C.dll"]
            : ["libLLVM.so.22.1", "libLLVM-22.so", "libLLVM.so"];
        IEnumerable<string> paths = configured is { Length: > 0 } ? [configured]
            : names.Select(name => Path.Combine(AppContext.BaseDirectory, name)).Concat(names);
        List<string> failures = [];
        foreach (string path in paths)
        {
            nint library = 0;
            try
            {
                library = NativeLibrary.Load(path);
                var native = new Native(library, path);
                return native;
            }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException
                or PlatformNotSupportedException)
            {
                if (library != 0) NativeLibrary.Free(library);
                failures.Add($"{path}: {error.Message}");
            }
        }
        return new("LLVM 22 ORC could not be loaded. " + string.Join("; ", failures));
    }

    private sealed class Native
    {
        internal readonly string Path = "", Version = "", Failure = "";
        internal readonly HpirLlvmHash? Hash;
        internal readonly bool Available;
        internal readonly delegate* unmanaged[Cdecl]<nint*, nint, nint> CreateJit;
        internal readonly delegate* unmanaged[Cdecl]<nint> CreateJitBuilder, GetDefaultTriple;
        internal readonly delegate* unmanaged[Cdecl]<nint, void> DisposeJitBuilder;
        internal readonly delegate* unmanaged[Cdecl]<nint, nint> CreateTargetBuilder;
        internal readonly delegate* unmanaged[Cdecl]<nint, nint, void> SetTargetBuilder;
        internal readonly delegate* unmanaged[Cdecl]<nint, nint> DisposeJit, GetSession, GetDylib, CreateTracker, RemoveTracker;
        internal readonly delegate* unmanaged[Cdecl]<nint, nint, nint, nint> AddModule;
        internal readonly delegate* unmanaged[Cdecl]<nint, nint, nint, nint> AddObject;
        internal readonly delegate* unmanaged[Cdecl]<nint, ulong*, byte*, nint> Lookup;
        internal readonly delegate* unmanaged[Cdecl]<nint, nint> GetTriple, GetDataLayout, WrapContext;
        internal readonly delegate* unmanaged[Cdecl]<nint, nint> GetObjectTransform, GetSections, GetSectionName;
        internal readonly delegate* unmanaged[Cdecl]<nint> CreateContext, CreatePassOptions, GetHostCpu, GetHostFeatures;
        internal readonly delegate* unmanaged[Cdecl]<nint, nint, nint> WrapModule;
        internal readonly delegate* unmanaged[Cdecl]<nint, void> DisposeSafeContext, DisposeContext, DisposeSafeModule, DisposeModule,
            DisposeBuffer, DisposeMessage, DisposePassOptions, ReleaseTracker, DisposeErrorMessage, DisposeTargetMachine;
        internal readonly delegate* unmanaged[Cdecl]<nint, void> DisposeBinary, DisposeSection, NextSection;
        internal readonly delegate* unmanaged[Cdecl]<nint, nuint> GetBufferSize;
        internal readonly delegate* unmanaged[Cdecl]<nint, byte*> GetBufferStart;
        internal readonly delegate* unmanaged[Cdecl]<nint, ulong> GetSectionSize;
        internal readonly delegate* unmanaged[Cdecl]<nint, nint, nint*, nint> CreateBinary;
        internal readonly delegate* unmanaged[Cdecl]<nint, nint, int> SectionAtEnd;
        internal readonly delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, nint*, nint>, nint, void> SetObjectTransform;
        internal readonly delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nint> CreateBuffer;
        internal readonly delegate* unmanaged[Cdecl]<nint, nint, nint*, nint*, int> Parse;
        internal readonly delegate* unmanaged[Cdecl]<nint, byte*, nint, nint, nint> RunPasses;
        internal readonly delegate* unmanaged[Cdecl]<nint, int, void> SetVerifyEach;
        internal readonly delegate* unmanaged[Cdecl]<nint, nint, void> SetTarget, SetDataLayout, AddGenerator;
        internal readonly delegate* unmanaged[Cdecl]<nint, byte> GetGlobalPrefix;
        internal readonly delegate* unmanaged[Cdecl]<nint*, byte, nint, nint, nint> CreateProcessGenerator;
        internal readonly delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, nint, void>, nint, void> SetErrorReporter;
        internal readonly delegate* unmanaged[Cdecl]<nint, nint> GetErrorMessage;
        internal readonly delegate* unmanaged[Cdecl]<byte*, nint*, nint*, int> GetTarget;
        internal readonly delegate* unmanaged[Cdecl]<nint, byte*, byte*, byte*, int, int, int, nint> CreateTargetMachine;
        internal readonly delegate* unmanaged[Cdecl]<nint, nint, nint, int, nint> AddPartitionModule;
        internal readonly delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, NativePhase*, void>, nint, void> ReadOrcTelemetry;
        internal readonly string OrcRecipe = "whole-module-v1";

        internal Native(string failure) => Failure = failure;

        internal Native(nint library, string path)
        {
            Path = path;
            var version = (delegate* unmanaged[Cdecl]<uint*, uint*, uint*, void>)Export("LLVMGetVersion");
            uint major = 0, minor = 0, patch = 0;
            version(&major, &minor, &patch);
            Version = string.Create(CultureInfo.InvariantCulture, $"{major}.{minor}.{patch}");
            if (major != 22) throw new PlatformNotSupportedException($"Expected LLVM 22, found {Version}.");
            CreateJit = (delegate* unmanaged[Cdecl]<nint*, nint, nint>)Export("LLVMOrcCreateLLJIT");
            CreateJitBuilder = (delegate* unmanaged[Cdecl]<nint>)Export("LLVMOrcCreateLLJITBuilder");
            DisposeJitBuilder = (delegate* unmanaged[Cdecl]<nint, void>)Export("LLVMOrcDisposeLLJITBuilder");
            GetDefaultTriple = (delegate* unmanaged[Cdecl]<nint>)Export("LLVMGetDefaultTargetTriple");
            CreateTargetBuilder = (delegate* unmanaged[Cdecl]<nint, nint>)Export("LLVMOrcJITTargetMachineBuilderCreateFromTargetMachine");
            SetTargetBuilder = (delegate* unmanaged[Cdecl]<nint, nint, void>)Export("LLVMOrcLLJITBuilderSetJITTargetMachineBuilder");
            DisposeJit = (delegate* unmanaged[Cdecl]<nint, nint>)Export("LLVMOrcDisposeLLJIT");
            GetSession = (delegate* unmanaged[Cdecl]<nint, nint>)Export("LLVMOrcLLJITGetExecutionSession");
            GetDylib = (delegate* unmanaged[Cdecl]<nint, nint>)Export("LLVMOrcLLJITGetMainJITDylib");
            GetTriple = (delegate* unmanaged[Cdecl]<nint, nint>)Export("LLVMOrcLLJITGetTripleString");
            GetDataLayout = (delegate* unmanaged[Cdecl]<nint, nint>)Export("LLVMOrcLLJITGetDataLayoutStr");
            GetObjectTransform = (delegate* unmanaged[Cdecl]<nint, nint>)Export("LLVMOrcLLJITGetObjTransformLayer");
            SetObjectTransform = (delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, nint*, nint>, nint, void>)Export("LLVMOrcObjectTransformLayerSetTransform");
            GetBufferSize = (delegate* unmanaged[Cdecl]<nint, nuint>)Export("LLVMGetBufferSize");
            GetBufferStart = (delegate* unmanaged[Cdecl]<nint, byte*>)Export("LLVMGetBufferStart");
            AddObject = (delegate* unmanaged[Cdecl]<nint, nint, nint, nint>)Export("LLVMOrcLLJITAddObjectFileWithRT");
            CreateBinary = (delegate* unmanaged[Cdecl]<nint, nint, nint*, nint>)Export("LLVMCreateBinary");
            DisposeBinary = (delegate* unmanaged[Cdecl]<nint, void>)Export("LLVMDisposeBinary");
            GetSections = (delegate* unmanaged[Cdecl]<nint, nint>)Export("LLVMObjectFileCopySectionIterator");
            SectionAtEnd = (delegate* unmanaged[Cdecl]<nint, nint, int>)Export("LLVMObjectFileIsSectionIteratorAtEnd");
            GetSectionName = (delegate* unmanaged[Cdecl]<nint, nint>)Export("LLVMGetSectionName");
            GetSectionSize = (delegate* unmanaged[Cdecl]<nint, ulong>)Export("LLVMGetSectionSize");
            DisposeSection = (delegate* unmanaged[Cdecl]<nint, void>)Export("LLVMDisposeSectionIterator");
            NextSection = (delegate* unmanaged[Cdecl]<nint, void>)Export("LLVMMoveToNextSection");
            CreateTracker = (delegate* unmanaged[Cdecl]<nint, nint>)Export("LLVMOrcJITDylibCreateResourceTracker");
            RemoveTracker = (delegate* unmanaged[Cdecl]<nint, nint>)Export("LLVMOrcResourceTrackerRemove");
            ReleaseTracker = (delegate* unmanaged[Cdecl]<nint, void>)Export("LLVMOrcReleaseResourceTracker");
            AddModule = (delegate* unmanaged[Cdecl]<nint, nint, nint, nint>)Export("LLVMOrcLLJITAddLLVMIRModuleWithRT");
            Lookup = (delegate* unmanaged[Cdecl]<nint, ulong*, byte*, nint>)Export("LLVMOrcLLJITLookup");
            if (NativeLibrary.TryGetExport(library, "LLVMMsyncOrcV1Create", out nint partitionCreate))
            {
                var abi = (delegate* unmanaged[Cdecl]<uint>)Export("LLVMMsyncOrcV1ABI");
                if (abi() != 1) throw new PlatformNotSupportedException("LLVM coarse partition bridge requires ABI 1.");
                var recipe = (delegate* unmanaged[Cdecl]<nint>)Export("LLVMMsyncOrcV1Recipe");
                OrcRecipe = Text(recipe());
                if (OrcRecipe.Length == 0) throw new PlatformNotSupportedException("LLVM coarse partition bridge returned an empty object recipe.");
                CreateJit = (delegate* unmanaged[Cdecl]<nint*, nint, nint>)partitionCreate;
                AddPartitionModule = (delegate* unmanaged[Cdecl]<nint, nint, nint, int, nint>)Export("LLVMMsyncOrcV1AddIRModule");
                Lookup = (delegate* unmanaged[Cdecl]<nint, ulong*, byte*, nint>)Export("LLVMMsyncOrcV1Lookup");
                ReadOrcTelemetry = (delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, NativePhase*, void>, nint, void>)Export("LLVMMsyncOrcV1Telemetry");
            }
            CreateContext = (delegate* unmanaged[Cdecl]<nint>)Export("LLVMContextCreate");
            DisposeContext = (delegate* unmanaged[Cdecl]<nint, void>)Export("LLVMContextDispose");
            WrapContext = (delegate* unmanaged[Cdecl]<nint, nint>)Export("LLVMOrcCreateNewThreadSafeContextFromLLVMContext");
            DisposeSafeContext = (delegate* unmanaged[Cdecl]<nint, void>)Export("LLVMOrcDisposeThreadSafeContext");
            WrapModule = (delegate* unmanaged[Cdecl]<nint, nint, nint>)Export("LLVMOrcCreateNewThreadSafeModule");
            DisposeSafeModule = (delegate* unmanaged[Cdecl]<nint, void>)Export("LLVMOrcDisposeThreadSafeModule");
            DisposeModule = (delegate* unmanaged[Cdecl]<nint, void>)Export("LLVMDisposeModule");
            CreateBuffer = (delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nint>)Export("LLVMCreateMemoryBufferWithMemoryRangeCopy");
            DisposeBuffer = (delegate* unmanaged[Cdecl]<nint, void>)Export("LLVMDisposeMemoryBuffer");
            Parse = (delegate* unmanaged[Cdecl]<nint, nint, nint*, nint*, int>)Export("LLVMParseIRInContext2");
            SetTarget = (delegate* unmanaged[Cdecl]<nint, nint, void>)Export("LLVMSetTarget");
            SetDataLayout = (delegate* unmanaged[Cdecl]<nint, nint, void>)Export("LLVMSetDataLayout");
            DisposeMessage = (delegate* unmanaged[Cdecl]<nint, void>)Export("LLVMDisposeMessage");
            GetErrorMessage = (delegate* unmanaged[Cdecl]<nint, nint>)Export("LLVMGetErrorMessage");
            DisposeErrorMessage = (delegate* unmanaged[Cdecl]<nint, void>)Export("LLVMDisposeErrorMessage");
            CreatePassOptions = (delegate* unmanaged[Cdecl]<nint>)Export("LLVMCreatePassBuilderOptions");
            DisposePassOptions = (delegate* unmanaged[Cdecl]<nint, void>)Export("LLVMDisposePassBuilderOptions");
            SetVerifyEach = (delegate* unmanaged[Cdecl]<nint, int, void>)Export("LLVMPassBuilderOptionsSetVerifyEach");
            RunPasses = (delegate* unmanaged[Cdecl]<nint, byte*, nint, nint, nint>)Export("LLVMRunPasses");
            GetGlobalPrefix = (delegate* unmanaged[Cdecl]<nint, byte>)Export("LLVMOrcLLJITGetGlobalPrefix");
            CreateProcessGenerator = (delegate* unmanaged[Cdecl]<nint*, byte, nint, nint, nint>)Export("LLVMOrcCreateDynamicLibrarySearchGeneratorForProcess");
            AddGenerator = (delegate* unmanaged[Cdecl]<nint, nint, void>)Export("LLVMOrcJITDylibAddGenerator");
            SetErrorReporter = (delegate* unmanaged[Cdecl]<nint, delegate* unmanaged[Cdecl]<nint, nint, void>, nint, void>)Export("LLVMOrcExecutionSessionSetErrorReporter");
            GetTarget = (delegate* unmanaged[Cdecl]<byte*, nint*, nint*, int>)Export("LLVMGetTargetFromTriple");
            GetHostCpu = (delegate* unmanaged[Cdecl]<nint>)Export("LLVMGetHostCPUName");
            GetHostFeatures = (delegate* unmanaged[Cdecl]<nint>)Export("LLVMGetHostCPUFeatures");
            CreateTargetMachine = (delegate* unmanaged[Cdecl]<nint, byte*, byte*, byte*, int, int, int, nint>)Export("LLVMCreateTargetMachine");
            DisposeTargetMachine = (delegate* unmanaged[Cdecl]<nint, void>)Export("LLVMDisposeTargetMachine");
            string target = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? "X86" : "AArch64";
            foreach (string component in new[] { "TargetInfo", "Target", "TargetMC", "AsmPrinter", "AsmParser" })
                ((delegate* unmanaged[Cdecl]<void>)Export($"LLVMInitialize{target}{component}"))();
            Hash = HpirLlvmHash.Load(library);
            Available = true;

            nint Export(string name) => NativeLibrary.GetExport(library, name);
        }
    }
}
