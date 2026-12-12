namespace TerrariaSplit.UI;

/// <summary>Generation and upload own the same local world file. Never overlap or dispose it under an operation.</summary>
internal sealed class RaceHostOperation
{
    private readonly object sync = new();
    private CancellationTokenSource? active;
    private Task completion = Task.CompletedTask;

    public async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> run, T busy, CancellationToken token = default)
    {
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var source = CancellationTokenSource.CreateLinkedTokenSource(token);
        lock (sync)
        {
            if (active is not null) return busy;
            active = source;
            completion = finished.Task;
        }

        try { return await run(source.Token).ConfigureAwait(false); }
        finally
        {
            lock (sync)
            {
                active = null;
                finished.SetResult();
            }
        }
    }

    public Task StopAsync()
    {
        lock (sync)
        {
            active?.Cancel();
            return completion;
        }
    }
}
