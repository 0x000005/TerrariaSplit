using Microsoft.Extensions.Logging;
using TerrariaSplit.Race.Client;
using TerrariaSplit.Race.Contracts;
using TerrariaSplit.Terraria;

namespace TerrariaSplit.UI;

internal sealed class RaceProgressSession(
    RaceClientSession session,
    RaceWorldLockSession world,
    ILogger logger,
    Func<string, RaceRoomState, CancellationToken, Task<TerrariaRaceWorldLockResult>> rearm,
    Func<Task> unlock,
    Action<RaceRoomState, string> unavailable) : IAsyncDisposable
{
    private readonly RaceProgressTransport transport = new(session,
        message => logger.LogDebug("{Detail}", message),
        (exception, message) => logger.LogError(exception, "{Detail}", message));
    private Task preparation = Task.CompletedTask;
    private Task release = Task.CompletedTask;
    private volatile bool rearmPending;
    private volatile bool releaseScheduled;
    private volatile bool stopped;

    public bool Released => releaseScheduled;
    private Task ReleaseCompletion => Volatile.Read(ref release);

    public void WorldLocked() => rearmPending = false;

    public void Reset(string? worldPath, bool restarting)
    {
        if (stopped || !session.IsInRoom || session.State is not { Status: not RaceRoomStatus.Closed, PackageRevision: > 0 } room)
        {
            transport.Clear();
            return;
        }

        var previousRelease = ReleaseCompletion;
        bool rearmRequired = rearmPending || releaseScheduled;
        rearmPending = rearmRequired;
        releaseScheduled = false;
        preparation = transport.Reset(room, session.Nickname ?? string.Empty, async token =>
        {
            await previousRelease.WaitAsync(token).ConfigureAwait(false);
            if (restarting || (!rearmRequired && !world.IsLocked)) return true;
            try
            {
                TerrariaRaceWorldLockResult result;
                if (rearmRequired)
                {
                    result = string.IsNullOrWhiteSpace(worldPath)
                        ? TerrariaRaceWorldLockResult.Failure("The Race world path is unavailable.")
                        : await rearm(worldPath, room, token).ConfigureAwait(false);
                }
                else result = await world.ResetAsync(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (result.Succeeded) return true;
                logger.LogError("Race determinism reset failed: {Detail}", result.Message);
                unavailable(room, result.Message);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException or TimeoutException)
            {
                logger.LogError(ex, "Race determinism reset failed.");
                unavailable(room, ex.Message);
            }
            return false;
        });
    }

    public void Report(string? path, bool restarting, IReadOnlyList<SplitStatusSnapshot> statuses, bool started, bool completed)
    {
        if (stopped || !session.IsInRoom || session.Nickname is not string nickname ||
            session.State is not { Status: not RaceRoomStatus.Closed, PackageRevision: > 0 } room)
            return;

        if (transport.RequiresReset(room))
        {
            if (releaseScheduled && completed) return;
            Reset(path, restarting);
        }
        transport.QueueReports(room.RoomCode, nickname, statuses, started);
        if (completed && !releaseScheduled)
        {
            releaseScheduled = true;
            Volatile.Write(ref release, FinishAsync(preparation));
        }
    }

    private async Task FinishAsync(Task pending)
    {
        await pending.ConfigureAwait(false);
        await unlock().ConfigureAwait(false);
    }

    public void Death(string message) => transport.QueueDeath(
        session.RoomCode ?? string.Empty, session.Nickname ?? string.Empty, RaceDeathMessageRules.Normalize(message));

    public async Task ClearAsync()
    {
        await transport.StopAsync().ConfigureAwait(false);
        await ReleaseCompletion.ConfigureAwait(false);
        rearmPending = false;
        releaseScheduled = false;
    }

    public async ValueTask DisposeAsync()
    {
        stopped = true;
        await transport.DisposeAsync().ConfigureAwait(false);
        await ReleaseCompletion.ConfigureAwait(false);
    }
}
