namespace TerrariaSplit.Terraria.Automation;

internal sealed class AutomationRunner<TRequest> : IDisposable
{
    private readonly object syncRoot = new();
    private readonly string name;
    private readonly Func<TRequest, CancellationToken, Task<AutomationResult>> runAsync;
    private readonly Action? dispose;
    private readonly ILogger logger;
    private readonly Func<TRequest, object?>? describe;
    private CancellationTokenSource? runCancellation;
    private TaskCompletionSource? completion;
    private bool stopped;
    private bool disposed;

    public AutomationRunner(
        string name,
        Func<TRequest, CancellationToken, Task<AutomationResult>> runAsync,
        Action? dispose = null,
        ILogger? logger = null,
        Func<TRequest, object?>? describe = null)
    {
        this.name = name;
        this.runAsync = runAsync;
        this.dispose = dispose;
        this.logger = logger ?? NullLogger.Instance;
        this.describe = describe;
    }

    public bool IsRunning
    {
        get
        {
            lock (syncRoot)
            {
                return completion is not null;
            }
        }
    }

    public Task<AutomationResult> StartAsync(TRequest request, CancellationToken cancellationToken = default)
    {
        CancellationTokenSource linkedCancellation;
        lock (syncRoot)
        {
            if (stopped) return Task.FromResult(AutomationResult.CancelledByUser("Automation is stopping."));
            if (completion is not null)
            {
                return Task.FromResult(AutomationResult.Success($"{name} automation is already running."));
            }

            linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            runCancellation = linkedCancellation;
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        return RunWithTrackedCancellationAsync(request, linkedCancellation);
    }

    public bool Cancel()
    {
        lock (syncRoot)
        {
            if (runCancellation is null || runCancellation.IsCancellationRequested)
            {
                return false;
            }

            logger.LogInformation($"{name} automation cancellation requested.");
            runCancellation.Cancel();
            return true;
        }
    }

    private async Task<AutomationResult> RunWithTrackedCancellationAsync(TRequest request, CancellationTokenSource linkedCancellation)
    {
        IDisposable? operation = null;
        try
        {
            operation = AppLog.BeginOperation(name, describe?.Invoke(request));
            AutomationResult result = await runAsync(request, linkedCancellation.Token);
            if (result.Failed) return result.RecordFailure();
            AppLog.Event(LogLevel.Information, "Automation", result.Cancelled ? "automation.cancelled" : "automation.completed",
                new { name, result.DiagnosticMessage });
            return result;
        }
        catch (OperationCanceledException)
        {
            AppLog.Event(LogLevel.Information, "Automation", "automation.cancelled", new { name });
            return AutomationResult.CancelledByUser($"{name} automation was cancelled.");
        }
        catch (Exception ex)
        {
            return AutomationResult.Failure(
                $"{name} automation failed.",
                $"{name} automation threw an unhandled exception.",
                ex).RecordFailure();
        }
        finally
        {
            operation?.Dispose();
            lock (syncRoot)
            {
                runCancellation = null;
                linkedCancellation.Dispose();
                completion!.TrySetResult();
                completion = null;
            }
        }
    }

    public Task StopAsync()
    {
        lock (syncRoot)
        {
            stopped = true;
            Task pending = completion?.Task ?? Task.CompletedTask;
            Cancel();
            return pending;
        }
    }

    public void Dispose()
    {
        lock (syncRoot)
        {
            if (disposed) return;
            disposed = true;
        }
        Task pending = StopAsync();
        if (dispose is null) return;
        if (pending.IsCompleted) dispose();
        else _ = pending.ContinueWith(_ => dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
