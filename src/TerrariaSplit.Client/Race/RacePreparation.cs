using Microsoft.Extensions.Logging;

namespace TerrariaSplit.UI;

/// <summary>Only the newest request may prepare a package. Replacement waits for the old job's cleanup.</summary>
internal sealed class RacePreparation(ILogger logger, string operation)
{
    private readonly object sync = new();
    private CancellationTokenSource? active;
    private string? currentKey;
    private Task completion = Task.CompletedTask;

    public void Start(string key, Func<CancellationToken, Task> action)
    {
        lock (sync)
        {
            if (active is { IsCancellationRequested: false } && currentKey == key) return;
            active?.Cancel();
            var previous = completion;
            var source = new CancellationTokenSource();
            currentKey = key;
            active = source;
            completion = Task.Run(async () =>
            {
                try
                {
                    await previous.ConfigureAwait(false);
                    source.Token.ThrowIfCancellationRequested();
                    await action(source.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (source.IsCancellationRequested) { }
                catch (Exception ex) { logger.LogError(ex, "Race {Operation} failed.", operation); }
                finally
                {
                    lock (sync)
                    {
                        if (ReferenceEquals(active, source))
                        {
                            currentKey = null;
                            active = null;
                        }
                        source.Dispose();
                    }
                }
            });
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
