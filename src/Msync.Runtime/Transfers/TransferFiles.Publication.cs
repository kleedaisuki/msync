using System.Collections.Concurrent;

namespace Msync.Runtime;

internal static partial class TransferFiles
{
    internal sealed class PublicationQueue(CancellationToken token, RuntimeTimeline? timeline) : IDisposable
    {
        internal const int MaximumPendingFiles = 8;
        internal const int MaximumFileBytes = 64 * 1024;
        private readonly Queue<StagedFile> pending = new(MaximumPendingFiles);
        private FileSyncQueue? syncs;

        internal bool HasPendingFiles => pending.Count != 0;

        internal void Reserve()
        {
            if (pending.Count == MaximumPendingFiles) PublishNext();
            token.ThrowIfCancellationRequested();
        }

        internal StagedFile Open(string kind, string? source, string target, bool async) =>
            new(kind, source, target, async, timeline);

        internal void Submit(StagedFile file)
        {
            file.StartSync(syncs ??= new(timeline));
            pending.Enqueue(file);
        }

        internal void Finish()
        {
            while (pending.Count != 0) PublishNext();
        }

        private void PublishNext()
        {
            StagedFile file = pending.Dequeue();
            try { file.Publish(token, pending.Count + 1); }
            catch (Exception error)
            {
                file.Abandon(error);
                throw;
            }
        }

        public void Dispose()
        {
            try
            {
                while (pending.TryDequeue(out StagedFile? file)) file.Abandon();
            }
            finally { syncs?.Dispose(); }
        }
    }

    internal sealed class FileSyncQueue(RuntimeTimeline? timeline) : IDisposable
    {
        private const int MaximumWorkers = 4;
        private readonly BlockingCollection<Task> pending = new(PublicationQueue.MaximumPendingFiles);
        private readonly List<Thread> workers = new(MaximumWorkers);

        internal Task Submit(Action action)
        {
            if (workers.Count < MaximumWorkers) StartWorker();
            Task sync = new(action, CancellationToken.None, TaskCreationOptions.DenyChildAttach);
            pending.Add(sync);
            return sync;
        }

        private void StartWorker()
        {
            using var trace = timeline?.Begin("file.sync.worker.start");
            trace?.SetMetric("worker.index", workers.Count);
            trace?.SetMetric("workers.capacity", MaximumWorkers);
            try
            {
                Thread worker = new(Run) { IsBackground = true, Name = "msync-file-sync" };
                worker.UnsafeStart();
                workers.Add(worker);
            }
            catch (Exception error)
            {
                trace?.Fail(error);
                throw new IOException($"Cannot start file synchronization worker: {error.Message}", error);
            }
        }

        private void Run()
        {
            foreach (Task sync in pending.GetConsumingEnumerable())
                sync.RunSynchronously(TaskScheduler.Default);
        }

        public void Dispose()
        {
            using var trace = timeline?.Begin("file.sync.workers.stop");
            trace?.SetMetric("workers.count", workers.Count);
            try
            {
                pending.CompleteAdding();
                foreach (Thread worker in workers) worker.Join();
                pending.Dispose();
            }
            catch (Exception error) { trace?.Fail(error); throw; }
        }
    }

    internal sealed class StagedFile
    {
        private readonly string stage;
        private readonly string target;
        private readonly RuntimeTimeline? timeline;
        private readonly RuntimeTimelineScope? activity;
        private Task? sync;

        internal StagedFile(string kind, string? source, string target, bool async, RuntimeTimeline? timeline)
        {
            this.target = target;
            this.timeline = timeline;
            stage = Path.Combine(Path.GetDirectoryName(target) ?? ".", $".msync-{Guid.NewGuid():N}");
            // Keep the owner alive through rename without leaving it as the
            // producer's current scope while the producer stages later files.
            using IDisposable? restore = timeline?.Attach(timeline.CurrentSpanId);
            activity = BeginFile(timeline, kind, source, target);
            activity?.SetAttribute("file.publication", "queued");
            try
            {
                Output = new(stage, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete,
                    1, FileOptions.SequentialScan | (async ? FileOptions.Asynchronous : FileOptions.None));
            }
            catch (Exception error)
            {
                activity?.Fail(error);
                activity?.Dispose();
                throw;
            }
        }

        internal FileStream Output { get; }
        internal string PathOnDisk => stage;
        internal void SetSourceSize(long size)
        {
            activity?.SetAttribute("file.backend", "buffered");
            activity?.SetMetric("source.size_bytes", size);
        }

        internal void StartSync(FileSyncQueue queue)
        {
            using IDisposable? owner = activity is null ? null : timeline!.Attach(activity.Id);
            activity?.SetAttribute("file.sync.scheduler", "owned_workers");
            activity?.SetMetric("bytes.written", Output.Position);
            sync = queue.Submit(Sync);
        }

        private void Sync()
        {
            using IDisposable? owner = activity is null ? null : timeline!.Attach(activity.Id);
            using (Output) Flush(Output, stage, timeline);
        }

        internal void Publish(CancellationToken token, int depth)
        {
            using IDisposable? owner = activity is null ? null : timeline!.Attach(activity.Id);
            WaitForSync(depth);
            token.ThrowIfCancellationRequested();
            TransferFiles.Publish(stage, target, timeline);
            activity?.Dispose();
        }

        private void WaitForSync(int depth)
        {
            using var wait = timeline?.Begin("file.publication.wait");
            wait?.SetMetric("queue.depth", depth);
            wait?.SetMetric("queue.capacity", PublicationQueue.MaximumPendingFiles);
            wait?.SetAttribute("wait.pending_on_entry", sync!.IsCompleted ? "false" : "true");
            try { sync!.GetAwaiter().GetResult(); }
            catch (Exception error) { wait?.Fail(error); throw; }
        }

        internal void Abandon(Exception? cause = null)
        {
            using IDisposable? owner = activity is null ? null : timeline!.Attach(activity.Id);
            activity?.SetAttribute("file.publication", "abandoned");
            using (var cleanup = timeline?.Begin("file.stage.cleanup"))
            {
                try
                {
                    if (sync is null) Output.Dispose();
                    else sync.GetAwaiter().GetResult();
                }
                catch (Exception error) { cause ??= error; }
                try { File.Delete(stage); }
                catch (Exception error) { cleanup?.Fail(error); cause ??= error; }
            }
            if (cause is not null) activity?.Fail(cause);
            else activity?.Complete(false);
            activity?.Dispose();
        }
    }
}
