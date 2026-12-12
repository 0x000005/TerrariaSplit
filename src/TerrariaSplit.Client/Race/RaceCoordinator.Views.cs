using TerrariaSplit.Race.Contracts;

namespace TerrariaSplit.UI;

internal abstract partial class RaceCoordinator
{
    protected abstract bool IsOwnerUnavailable { get; }
    protected abstract bool DispatchOwnerThreadIfRequired(Action action);
    protected abstract bool PostOwnerThread(Action action);
    protected abstract Task InvokeOwnerThreadAsync(Action action);
    protected abstract void UpdateRacePanel(RaceRoomState? state);
    protected abstract void EnsureLeaderboardForm();
    protected abstract void CloseLeaderboardForm();
    protected abstract void ApplyLeaderboardTopMost();
    protected abstract void ApplyLeaderboardSettings();
    protected abstract void ApplyLeaderboardClickThrough(bool enabled);
    protected abstract void UpdateLeaderboard(RaceRoomState? state);
    protected abstract void ShowInGameMenuFailure(string detail);
    protected abstract void CloseRaceWindows();
    public abstract void OpenPanel();

    public virtual void RefreshDisplay(DisplayRefreshLevel level)
    {
        speechCoordinator.ApplySettings(getSettings().Race?.Voice ?? new RaceVoiceSettings());
        UpdateRacePanel(State);
        SyncLeaderboardVisibility();
        ApplyLeaderboardTopMost();
        ApplyLeaderboardClickThrough(MouseClickThrough);
        if (level is DisplayRefreshLevel.DisplaySettings or
            DisplayRefreshLevel.RoutePackage or
            DisplayRefreshLevel.RunReset or
            DisplayRefreshLevel.FullRebuild)
        {
            ApplyLeaderboardSettings();
        }

        UpdateLeaderboard(State);
        raceTimerColorChanged();
    }

    public virtual void ApplyMouseClickThrough(bool enabled)
    {
        MouseClickThrough = enabled;
        ApplyLeaderboardClickThrough(enabled);
    }

    protected void SyncLeaderboardVisibility()
    {
        if (IsInRoom && State?.Status != RaceRoomStatus.Closed)
        {
            EnsureLeaderboardForm();
            return;
        }

        CloseLeaderboardForm();
    }

    public void CloseWindows()
    {
        StopInGameMenu();
        if (!closingWindows)
        {
            CloseWindowsOnOwnerThread();
        }
    }

    protected virtual void CloseWindowsOnOwnerThread()
    {
        closingWindows = true;
        try
        {
            CloseRaceWindows();
        }
        finally
        {
            closingWindows = false;
        }
    }

    private void ReportInGameMenuFailureOnOwnerThread(string detail)
    {
        if (disposed || IsOwnerUnavailable)
        {
            return;
        }

        if (IsRaceEnabled && !IsInRoom)
        {
            SaveRaceEnabled(false);
        }

        ShowInGameMenuFailure(detail);
    }
}
