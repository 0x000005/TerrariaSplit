using System.Threading;
using System.Threading.Tasks;

namespace TerrariaSplit.Application;

internal sealed class WatcherLoop : IDisposable
{
    private readonly WatcherCompletionDispatcher watcherCompletions;
    private readonly RuntimeCommandSequencer runtimeCommands;
    private readonly Func<long, IReadOnlyList<RunEvent>, WatcherPollCompletion> pollWatcher;
    private readonly Action<WatcherPollCompletion> queueCompletion;
    private readonly Func<WatcherPollCompletion, WatcherPublishState, TimeSpan, bool> shouldPublish;
    private readonly TimeSpan suspendedPollInterval;
    private readonly TimeSpan heartbeatInterval;
    private readonly Action<Exception, string> logError;
    private readonly object lifecycleLock = new();
    private readonly AutoResetEvent signal = new(false);
    private bool disposed;
    private CancellationTokenSource? cancellation;
    private Task? task;

    public WatcherLoop(
        WatcherCompletionDispatcher watcherCompletions,
        RuntimeCommandSequencer runtimeCommands,
        Func<long, IReadOnlyList<RunEvent>, WatcherPollCompletion> pollWatcher,
        Action<WatcherPollCompletion> queueCompletion,
        Func<WatcherPollCompletion, WatcherPublishState, TimeSpan, bool> shouldPublish,
        TimeSpan suspendedPollInterval,
        TimeSpan heartbeatInterval,
        Action<Exception, string> logError)
    {
        this.watcherCompletions = watcherCompletions;
        this.runtimeCommands = runtimeCommands;
        this.pollWatcher = pollWatcher;
        this.queueCompletion = queueCompletion;
        this.shouldPublish = shouldPublish;
        this.suspendedPollInterval = suspendedPollInterval;
        this.heartbeatInterval = heartbeatInterval;
        this.logError = logError;
    }

    public void StartIfNeeded()
    {
        lock (lifecycleLock)
        {
            if (disposed || task is { IsCompleted: false })
            {
                return;
            }

            cancellation?.Dispose();
            cancellation = new CancellationTokenSource();
            CancellationToken token = cancellation.Token;
            task = Task.Factory.StartNew(
                () => Run(token),
                token,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
        }
    }

    public void Signal()
    {
        if (disposed)
        {
            return;
        }

        try
        {
            signal.Set();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public long QueueCommand(
        RuntimeCommand command,
        TaskCompletionSource<bool>? penaltyReceipt = null,
        CancellationToken cancellationToken = default)
    {
        lock (lifecycleLock)
        {
            if (disposed)
            {
                penaltyReceipt?.TrySetResult(false);
                return 0;
            }

            long sequence = runtimeCommands.Queue(command, penaltyReceipt, cancellationToken);
            Signal();
            StartIfNeeded();
            return sequence;
        }
    }

    public void Stop(TimeSpan waitTimeout, Action? afterStop = null)
    {
        CancellationTokenSource? cancellationToStop;
        Task? taskToWait;
        lock (lifecycleLock)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            cancellationToStop = cancellation;
            taskToWait = task;
        }

        cancellationToStop?.Cancel();
        runtimeCommands.RejectPending();
        bool completed = taskToWait is null;
        try
        {
            completed = taskToWait?.Wait(waitTimeout) ?? true;
        }
        catch (AggregateException ex)
        {
            completed = true;
            if (!ex.InnerExceptions.All(error => error is OperationCanceledException))
                logError(ex, "The watcher loop stopped unexpectedly.");
        }
        catch (ObjectDisposedException)
        {
            completed = true;
        }

        void Cleanup()
        {
            signal.Dispose();
            cancellationToStop?.Dispose();
            afterStop?.Invoke();
        }
        if (completed) Cleanup();
        else _ = taskToWait!.ContinueWith(_ =>
        {
            try { Cleanup(); }
            catch (Exception ex) { logError(ex, "Delayed watcher cleanup failed."); }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    public void Dispose()
    {
        Stop(TimeSpan.FromMilliseconds(500));
    }

    private void Run(CancellationToken cancellationToken)
    {
        WaitHandle[] waitHandles = [cancellationToken.WaitHandle, signal];
        bool failed = false;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                PollUntilStopped(waitHandles, cancellationToken, ref failed);
                return;
            }
            catch (Exception ex)
            {
                if (cancellationToken.IsCancellationRequested) return;
                if (!failed) logError(ex, "The watcher loop interrupted a poll; retrying.");
                failed = true;
                if (cancellationToken.WaitHandle.WaitOne(suspendedPollInterval)) return;
            }
        }
    }

    private void PollUntilStopped(WaitHandle[] waitHandles, CancellationToken cancellationToken, ref bool failed)
    {
        var publishState = WatcherPublishState.Empty;
        while (!cancellationToken.IsCancellationRequested)
        {
            if (watcherCompletions.IsSuspended)
            {
                int suspendedWaitResult = WaitHandle.WaitAny(waitHandles, suspendedPollInterval);
                if (suspendedWaitResult == 0)
                {
                    return;
                }

                continue;
            }

            RuntimeCommandDrainResult commandResult = runtimeCommands.Drain();
            WatcherPollCompletion completion = pollWatcher(
                commandResult.LatestAppliedSequence,
                commandResult.Events);
            if (shouldPublish(completion, publishState, heartbeatInterval))
            {
                publishState = WatcherPublishState.FromCompletion(completion);
                queueCompletion(completion);
            }

            failed = false;
            int signaled = WaitHandle.WaitAny(waitHandles, completion.NextPollInterval);
            if (signaled == 0)
            {
                return;
            }
        }
    }
}
