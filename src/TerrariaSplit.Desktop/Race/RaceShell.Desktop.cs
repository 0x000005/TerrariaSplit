using Avalonia.Controls;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using TerrariaSplit.Compatibility;
using TerrariaSplit.Desktop;
using TerrariaSplit.Desktop.Race;
using TerrariaSplit.Race.Client;
using TerrariaSplit.Race.Contracts;
using TerrariaSplit.Terraria;
using TerrariaSplit.Terraria.Automation;

namespace TerrariaSplit.UI;

internal sealed partial class RaceShell : RaceCoordinator
{
    private readonly Window owner = null!;
    private readonly Action<Window, bool> applyLeaderboardMode = null!;
    private RaceWindow? raceWindow;
    private RaceLeaderboardWindow? leaderboardForm;
    private bool ownerClosed;
    private Task privateClientReset = Task.CompletedTask;

    protected override bool IsOwnerUnavailable => Volatile.Read(ref ownerClosed);

    public RaceShell(
        ISettingsSnapshotFactory settingsSnapshots,
        ILogger logger,
        Func<AppSettings> getSettings,
        Func<AppSettings> getBaseSettings,
        Func<ApplicationViewState> getViewState,
        Func<string?> getTerrariaVersion,
        Action<SettingsRouteOverridePackage> applyRouteOverride,
        Action clearRouteOverride,
        Func<RaceSettings, bool> updateRaceSettings,
        Action<SystemEvent> publishSystemEvent,
        Func<TimeSpan, Task<bool>, CancellationToken, Task<bool>> applyRacePenalty,
        Window owner,
        Action raceTimerColorChanged,
        Action resetRaceTimer,
        ITerrariaRaceWorldLockService worldLock,
        Action<Window, bool> applyLeaderboardMode,
        string iconCacheDirectory)
        : base(
            settingsSnapshots,
            logger,
            getSettings,
            getBaseSettings,
            getViewState,
            getTerrariaVersion,
            applyRouteOverride,
            clearRouteOverride,
            updateRaceSettings,
            publishSystemEvent,
            applyRacePenalty,
            new RaceClientSession(TerrariaRacePlatform.LinuxX64, AppLog.Factory),
            new DesktopRaceSpeechEngine(),
            raceTimerColorChanged,
            resetRaceTimer,
            worldLock,
            new LinuxRaceWorldGenerationService(),
            new LinuxRaceWorldFileWorkspace(logger),
            iconCacheDirectory)
    {
        this.owner = owner;
        this.applyLeaderboardMode = applyLeaderboardMode;
        owner.Closed += HandleOwnerClosed;
        LinuxRaceRuntime.ClientExited += HandlePrivateClientExited;
    }

    private void HandleOwnerClosed(object? sender, EventArgs args)
    {
        Volatile.Write(ref ownerClosed, true);
        owner.Closed -= HandleOwnerClosed;
        LinuxRaceRuntime.ClientExited -= HandlePrivateClientExited;
    }

    private void HandlePrivateClientExited() => PostOwnerThread(() =>
    {
        if (!CanRecoverGame || LinuxRaceRuntime.IsRunning) return;
        privateClientReset = HandleGameExitedAsync();
        UpdateRacePanel(State);
    });

    internal async Task RecoverPrivateClientAsync(CancellationToken token)
    {
        await privateClientReset.WaitAsync(token);
        await WaitForMenuShutdownAsync(token);
        if (!CanRecoverGame || LinuxRaceRuntime.IsRunning) return;
        await LinuxRaceRuntime.EnsureStartedAsync(token);
        if (!CanRecoverGame)
        {
            LinuxRaceRuntime.EndSession();
            return;
        }

        RestoreGameSession();
    }

    public override void RefreshDisplay(DisplayRefreshLevel level)
    {
        if (!DispatchOwnerThreadIfRequired(() => RefreshDisplay(level)))
        {
            base.RefreshDisplay(level);
        }
    }

    public override void ApplyMouseClickThrough(bool enabled)
    {
        if (!DispatchOwnerThreadIfRequired(() => ApplyMouseClickThrough(enabled)))
        {
            base.ApplyMouseClickThrough(enabled);
        }
    }

    protected override void UpdateRacePanel(RaceRoomState? state) => raceWindow?.UpdateRaceState(state);

    protected override void ApplyLeaderboardSettings() => leaderboardForm?.ApplySettings();

    protected override void ApplyLeaderboardClickThrough(bool enabled) => leaderboardForm?.ApplyMouseClickThrough(enabled);

    protected override void UpdateLeaderboard(RaceRoomState? state) => leaderboardForm?.UpdateState(state);

    public override void OpenPanel()
    {
        if (IsOwnerUnavailable || DispatchOwnerThreadIfRequired(OpenPanel))
        {
            return;
        }

        if (raceWindow is not null)
        {
            if (raceWindow.WindowState == WindowState.Minimized)
            {
                raceWindow.WindowState = WindowState.Normal;
            }

            raceWindow.Show();
            raceWindow.Activate();
            return;
        }

        raceWindow = new RaceWindow(this);
        raceWindow.Closed += (_, _) => raceWindow = null;
        raceWindow.Show(owner);
        SyncLeaderboardVisibility();
    }

    protected override void CloseWindowsOnOwnerThread()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Task close = InvokeOwnerThreadAsync(CloseWindows);
            try
            {
                _ = close.Wait(CloseWindowTimeout);
            }
            catch (AggregateException ex)
            {
                logger.LogWarning(ex.Flatten(), "Race windows could not be closed on the owner thread.");
            }

            return;
        }

        base.CloseWindowsOnOwnerThread();
    }

    protected override void CloseRaceWindows()
    {
        raceWindow?.Close();
        raceWindow = null;
        CloseLeaderboardForm();
    }

    protected override void CloseLeaderboardForm()
    {
        leaderboardForm?.Close();
        leaderboardForm = null;
    }

    protected override void EnsureLeaderboardForm()
    {
        if (leaderboardForm is null)
        {
            leaderboardForm = new RaceLeaderboardWindow(
                getSettings,
                Localize,
                GetLeaderboardLocalNickname,
                SaveLeaderboardPosition);
            leaderboardForm.MouseClickThroughRequested += applyLeaderboardMode;
            leaderboardForm.Closed += (_, _) => leaderboardForm = null;
        }

        leaderboardForm.Show();
        ApplyLeaderboardTopMost();
        leaderboardForm.ApplyMouseClickThrough(MouseClickThrough);
    }

    protected override void ApplyLeaderboardTopMost()
    {
        if (leaderboardForm is not null)
        {
            leaderboardForm.Topmost = getSettings().General.AlwaysOnTop;
        }
    }

    protected override void ShowInGameMenuFailure(string detail)
    {
        _ = DesktopDialogs.Message(Localize("Race"), detail, Localize("OK"))
            .ShowDialog(owner);
    }
}
