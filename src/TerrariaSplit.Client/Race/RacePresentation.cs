using Microsoft.Extensions.Logging;
using TerrariaSplit.Race.Client;
using TerrariaSplit.Race.Contracts;
using TerrariaSplit.Terraria;

namespace TerrariaSplit.UI;

/// <summary>Room-scoped speech and in-game notices share the same identity and cancellation boundary.</summary>
internal sealed class RacePresentation(RaceClientSession session, RaceSpeechCoordinator speech,
    ITerrariaRaceWorldLockService game, ILogger logger, Func<bool> enabled, Func<bool> chinese) : IAsyncDisposable
{
    private readonly object gate = new();
    private CancellationTokenSource? lifetime = new();
    private Task pending = Task.CompletedTask;

    public void GroupCompleted(object? sender, RaceGroupCompleted update)
    {
        lock (gate)
        {
            if (lifetime is null || !enabled() || session.State is not { Route: { } route } state ||
                !state.MatchesPackage(update.RoomCode, update.InstanceId, update.PackageRevision) ||
                string.Equals(session.Nickname, update.Nickname, StringComparison.OrdinalIgnoreCase) ||
                update.SplitIndex < 0 || update.SplitIndex >= route.Splits.Count) return;
            RaceSplitDefinition split = route.Splits[update.SplitIndex];
            if (!string.Equals(split.Id, update.SplitId, StringComparison.OrdinalIgnoreCase)) return;

            string name = string.IsNullOrWhiteSpace(split.DisplayName) ? split.Id : split.DisplayName;
            bool isChinese = chinese();
            speech.Enqueue(new RaceSpeechQueueItem(update, name, isChinese));
            Show(RaceSpeechTextFormatter.FormatGameMessage(update.Nickname, name, update.ElapsedMilliseconds, isChinese),
                TerrariaRaceMessageKind.SplitCompleted, lifetime.Token);
        }
    }

    public void PlayerDied(object? sender, RacePlayerDied update)
    {
        lock (gate)
        {
            if (lifetime is null || !enabled() || session.State is not { } state ||
                !state.MatchesPackage(update.RoomCode, update.InstanceId, update.PackageRevision) ||
                string.Equals(session.Nickname, update.Nickname, StringComparison.OrdinalIgnoreCase)) return;
            string text = RaceDeathMessageRules.Normalize(update.DeathMessage);
            if (string.IsNullOrWhiteSpace(text)) text = chinese() ? $"{update.Nickname} 死亡了" : $"{update.Nickname} died";
            Show(text, TerrariaRaceMessageKind.PlayerDied, lifetime.Token);
        }
    }

    public void PlayerReset(object? sender, RacePlayerProgressReset update)
    {
        lock (gate)
        {
            if (lifetime is not null && session.State?.MatchesPackage(update.RoomCode, update.InstanceId, update.PackageRevision) == true)
                speech.RemovePendingForPlayer(update);
        }
    }

    private void Show(string text, TerrariaRaceMessageKind kind, CancellationToken token)
    {
        Task previous = pending;
        pending = Task.Run(async () =>
        {
            await previous.ConfigureAwait(false);
            if (token.IsCancellationRequested) return;
            try
            {
                var result = await game.ShowInGameMessageAsync(text, kind, token).ConfigureAwait(false);
                if (!result.Succeeded)
                    logger.LogInformation("Race in-game message was not shown: {Detail}", result.Message);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) { logger.LogWarning(error, "Race in-game message failed."); }
        });
    }

    public Task ClearAsync() => CancelAsync(disposing: false);

    private Task CancelAsync(bool disposing)
    {
        lock (gate)
        {
            if (lifetime is null) return pending;
            speech.Clear();
            var previous = lifetime;
            lifetime = disposing ? null : new CancellationTokenSource();
            previous.Cancel();
            return DisposeAfterPendingAsync(previous, pending);
        }
    }

    private static async Task DisposeAfterPendingAsync(CancellationTokenSource source, Task work)
    {
        try { await work.ConfigureAwait(false); }
        finally { source.Dispose(); }
    }

    public async ValueTask DisposeAsync()
    {
        await CancelAsync(disposing: true).ConfigureAwait(false);
        await speech.DisposeAsync().ConfigureAwait(false);
    }
}
