using Microsoft.Extensions.Logging;
using TerrariaSplit.Race.Client;
using TerrariaSplit.Race.Contracts;

namespace TerrariaSplit.UI;

internal enum RoomExitReason { Leave, Close, RemoteExit, ResumeFailed }

/// <summary>One transition owns cancellation, network departure, game unlock and the UI handoff.</summary>
internal sealed class RaceRoomSession(
    RaceClientSession connection,
    ILogger logger,
    Func<Task> stopWork,
    Func<Task> unlock,
    Func<Task> clearOnOwner)
{
    private static readonly TimeSpan DisconnectTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(2);
    private readonly object gate = new();
    private CancellationTokenSource? joining;
    private Task joined = Task.CompletedTask;
    private Task leaving = Task.CompletedTask;
    private bool stopped;

    public bool Exiting { get { lock (gate) return stopped || !leaving.IsCompleted; } }

    public async Task<RaceOperationResult<RaceRoomState>> JoinAsync(string url, RaceRoomJoinRequest request)
    {
        using var cancellation = new CancellationTokenSource();
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            if (stopped || !leaving.IsCompleted || joining is not null)
                return RaceOperationResult<RaceRoomState>.Failure("busy", "A room transition is already in progress.");
            joining = cancellation;
            joined = finished.Task;
        }
        try { return await connection.JoinRoomAsync(url, request, cancellation.Token).ConfigureAwait(false); }
        finally
        {
            lock (gate)
            {
                joining = null;
                finished.TrySetResult();
            }
        }
    }

    public Task ExitAsync(RoomExitReason reason)
    {
        lock (gate)
        {
            if (!stopped && leaving.IsCompleted)
            {
                joining?.Cancel();
                var pendingJoin = joined;
                leaving = Task.Run(() => ExitCoreAsync(reason, pendingJoin));
            }
            return leaving;
        }
    }

    public Task StopAsync()
    {
        lock (gate)
        {
            stopped = true;
            joining?.Cancel();
            return Task.WhenAll(joined, leaving);
        }
    }

    private async Task ExitCoreAsync(RoomExitReason reason, Task pendingJoin)
    {
        await pendingJoin.ConfigureAwait(false);
        await CleanupAsync(stopWork, "cancel active work").ConfigureAwait(false);
        if (reason is RoomExitReason.Close or RoomExitReason.Leave)
        {
            using var timeout = new CancellationTokenSource(RequestTimeout);
            await CleanupAsync(async () =>
            {
                if (reason == RoomExitReason.Leave)
                {
                    await connection.LeaveAsync(timeout.Token).ConfigureAwait(false);
                    return;
                }
                var result = await connection.CloseRoomAsync(timeout.Token).ConfigureAwait(false);
                if (!result.Succeeded)
                    logger.LogWarning("Race close was not acknowledged. Code={Code}; Detail={Detail}", result.ErrorCode, result.Message);
            }, "leave the server").ConfigureAwait(false);
        }

        if (reason != RoomExitReason.ResumeFailed && (reason != RoomExitReason.Leave || connection.State is not null))
            await CleanupAsync(() => connection.LeaveLocalAsync(DisconnectTimeout), "disconnect").ConfigureAwait(false);
        await CleanupAsync(unlock, "release the world").ConfigureAwait(false);
        await CleanupAsync(clearOnOwner, "restore the local route").ConfigureAwait(false);
    }

    private async Task CleanupAsync(Func<Task> operation, string stage)
    {
        try { await operation().ConfigureAwait(false); }
        catch (OperationCanceledException) { logger.LogInformation("Race cleanup cancelled during {Stage}.", stage); }
        catch (Exception error) { logger.LogWarning(error, "Race cleanup could not {Stage}.", stage); }
    }
}
