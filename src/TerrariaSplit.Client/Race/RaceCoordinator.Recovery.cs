using TerrariaSplit.Race.Contracts;

namespace TerrariaSplit.UI;

internal abstract partial class RaceCoordinator
{
    protected bool CanRecoverGame => !disposed && IsRaceEnabled;

    protected Task HandleGameExitedAsync()
    {
        CancelScheduledRaceStart();
        StopInGameMenu();
        return ResetExitedClientAsync(State);
    }

    private async Task ResetExitedClientAsync(RaceRoomState? state)
    {
        await UnlockRaceWorldBestEffortAsync();
        if (disposed || !IsRaceEnabled || state is not { WorldFile: not null } ||
            !IsCurrentPackage(state) || !HasCurrentLocalWorld(state.RoomCode, state.WorldFile) ||
            progress.Released) return;

        SetLocalPreparationStage(RaceLocalPreparationStage.WaitForGame);
        try
        {
            var result = await session.UpdatePreparationStatusAsync(
                RacePlayerFileStatus.Waiting, RaceWorldFileStatus.Ready, GetRngControlIdleStatus(state),
                packageRevision: state.PackageRevision);
            LogRaceOperationFailure(result, "report private Terraria exit");
        }
        catch (Exception ex) when (IsRaceConnectionExitException(ex))
        {
            logger.LogInformation(ex, "The Race room was unavailable while reporting the private client exit.");
        }
    }

    protected async Task WaitForMenuShutdownAsync(CancellationToken token)
    {
        if (inGameMenuPump is { IsCompleted: false } pump && inGameMenuCancellation is null)
        {
            await pump.WaitAsync(token);
        }
    }

    protected void RestoreGameSession()
    {
        OpenInGameMenu();
        if (session.State is { Status: not RaceRoomStatus.Closed, WorldFile: { } file } state &&
            !progress.Released)
        {
            // Restore the active package without resetting progress or replaying the host's Start broadcast.
            if (HasCurrentLocalWorld(state.RoomCode, file))
                StartLocalWorldPreparation(state, localWorldPath!);
            else if (!IsCurrentUserHost(state))
                StartMemberWorldDownloadIfNeeded(state);
            else
                MarkPackageUnavailable(state, "The local Race world is no longer available.");
        }
        UpdateRacePanel(State);
    }
}
