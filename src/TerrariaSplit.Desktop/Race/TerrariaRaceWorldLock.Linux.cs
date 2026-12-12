using TerrariaSplit.Desktop.Race;

namespace TerrariaSplit.Terraria;

internal sealed class TerrariaRaceWorldLockService : TerrariaRaceWorldLockBase
{
    protected override async Task<TerrariaRaceWorldLockResult> EnsureHookAttachedUnderGateAsync(CancellationToken cancellationToken)
    {
        if (lockedProcessId != 0 && activePipeName is { } pipe)
        {
            var status = await SendPipeCommandAsync(lockedProcessId, pipe, "hook-status", cancellationToken).ConfigureAwait(false);
            if (status.Succeeded && status.Message == activePayloadVersion) return status;
            if (IsLocked) return TerrariaRaceWorldLockResult.Failure(status.Message, lockedProcessId);
            ClearActiveState();
        }
        try
        {
            var connection = await LinuxRaceRuntime.ConnectAsync(cancellationToken).ConfigureAwait(false);
            activePayloadVersion = ReadPayloadVersion(LinuxRacePaths.GameRoot);
            activePipeName = connection.Channel;
            Volatile.Write(ref lockedProcessId, connection.Pid);
            Volatile.Write(ref lockedProcessStartTimeUtcTicks, connection.Started);
            var result = await SendPipeCommandAsync(connection.Pid, connection.Channel, "hook-status", cancellationToken)
                .ConfigureAwait(false);
            if (!result.Succeeded || result.Message != activePayloadVersion)
                return await FailLockTransitionAsync(connection.Pid, result.Succeeded
                    ? "The native game returned a different Race runtime version." : result.Message).ConfigureAwait(false);
            SetState(TerrariaRaceWorldLockState.Attached);
            return result;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or UnauthorizedAccessException)
        {
            ClearActiveState();
            return TerrariaRaceWorldLockResult.Failure(ex.Message);
        }
    }

    protected override async Task<TerrariaRaceWorldLockResult> AttachAndConfigureAsync(
        TerrariaRaceWorldLockTarget target, TerrariaRaceInitialPlayerConfiguration player, string rejectionMessage,
        string lockKey, CancellationToken cancellationToken, Action<TerrariaRaceWorldLockPreparationStage>? reportStage)
    {
        reportStage?.Invoke(TerrariaRaceWorldLockPreparationStage.WaitForGame);
        if (IsLocked)
        {
            var shutdown = await ShutdownActivePayloadAsync(cancellationToken).ConfigureAwait(false);
            if (!shutdown.Succeeded) return shutdown;
        }
        var attached = await EnsureHookAttachedUnderGateAsync(cancellationToken).ConfigureAwait(false);
        if (!attached.Succeeded) return attached;
        return await ConfigureAttachedHookAsync(lockedProcessId, activePipeName!, lockKey,
            target, player, rejectionMessage, cancellationToken, reportStage).ConfigureAwait(false);
    }
}
