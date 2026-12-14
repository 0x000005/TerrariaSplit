using TerrariaSplit.Race.Client;
using TerrariaSplit.Race.Contracts;
using TerrariaSplit.Terraria;
using TerrariaSplit.Terraria.Automation;
using TerrariaSplit.UI.Wpf.Interop;
using TerrariaSplit.UI.Wpf.Windows;

namespace TerrariaSplit.UI;

internal sealed partial class RaceShell : RaceCoordinator
{
    private readonly Form owner = null!;
    private RaceWindow? raceWindow;
    private RaceLeaderboardForm? leaderboardForm;

    protected override bool IsOwnerUnavailable => owner.IsDisposed;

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
        Form owner,
        Action raceTimerColorChanged,
        Action resetRaceTimer,
        ITerrariaRaceWorldLockService? worldLock = null)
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
            new RaceClientSession(AppLog.Factory),
            new WindowsRaceSpeechEngine(),
            raceTimerColorChanged,
            resetRaceTimer,
            worldLock ?? new TerrariaRaceWorldLockService(),
            new TerrariaRaceWorldGenerationService(),
            new WindowsRaceWorldFileWorkspace(logger),
            Path.Combine(AppContextRuntimeDataPaths.Default.DataDirectory, "RaceIcons"))
    {
        this.owner = owner;
    }

    protected override void UpdateRacePanel(RaceRoomState? state) => raceWindow?.UpdateRaceState(state);

    protected override void ApplyLeaderboardSettings() => leaderboardForm?.ApplySettings();

    protected override void ApplyLeaderboardClickThrough(bool enabled) => leaderboardForm?.ApplyMouseClickThrough(enabled);

    protected override void UpdateLeaderboard(RaceRoomState? state) => leaderboardForm?.UpdateState(state);

    protected override void CloseRaceWindows()
    {
        CloseWindowIfOpen(raceWindow);
        raceWindow = null;
        CloseLeaderboardForm();
    }

    public override void OpenPanel()
    {
        if (raceWindow is not null)
        {
            if (raceWindow.WindowState == System.Windows.WindowState.Minimized)
            {
                raceWindow.WindowState = System.Windows.WindowState.Normal;
            }

            raceWindow.Show();
            IntPtr existingHandle = WpfWindowInterop.GetHandle(raceWindow);
            if (existingHandle != IntPtr.Zero)
            {
                WindowTopMostSync.Apply(false, existingHandle);
            }

            raceWindow.Activate();
            return;
        }

        raceWindow = new RaceWindow(this);
        raceWindow.Closed += (_, _) => raceWindow = null;
        WpfWindowInterop.ShowModeless(raceWindow);
        IntPtr handle = WpfWindowInterop.GetHandle(raceWindow);
        if (handle != IntPtr.Zero)
        {
            WindowTopMostSync.Apply(false, handle);
        }

        SyncLeaderboardVisibility();
    }

    protected override void EnsureLeaderboardForm()
    {
        if (leaderboardForm is { IsDisposed: false })
        {
            if (leaderboardForm.InvokeRequired)
            {
                try
                {
                    leaderboardForm.BeginInvoke(new Action(EnsureLeaderboardForm));
                }
                catch (ObjectDisposedException)
                {
                }
                catch (InvalidOperationException)
                {
                }

                return;
            }

            leaderboardForm.Show();
            ApplyLeaderboardTopMost();
            leaderboardForm.ApplyMouseClickThrough(MouseClickThrough);
            return;
        }

        leaderboardForm = new RaceLeaderboardForm(
            getSettings,
            Localize,
            GetLeaderboardLocalNickname,
            SaveLeaderboardPosition);
        leaderboardForm.FormClosed += (_, _) =>
        {
            leaderboardForm = null;
        };
        leaderboardForm.Show();
        ApplyLeaderboardTopMost();
        leaderboardForm.ApplyMouseClickThrough(MouseClickThrough);
    }

    protected override void CloseLeaderboardForm()
    {
        CloseFormIfOpen(leaderboardForm);
        leaderboardForm = null;
    }

    private static void CloseWindowIfOpen(System.Windows.Window? target)
    {
        if (target is null)
        {
            return;
        }

        try
        {
            if (target.Dispatcher.CheckAccess())
            {
                target.Close();
            }
            else
            {
                target.Dispatcher.Invoke(target.Close);
            }
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static void CloseFormIfOpen(Form? target)
    {
        if (target is null || target.IsDisposed)
        {
            return;
        }

        try
        {
            if (target.InvokeRequired && target.IsHandleCreated)
            {
                using var closed = new ManualResetEventSlim(false);
                target.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        if (!target.IsDisposed)
                        {
                            target.Close();
                        }
                    }
                    finally
                    {
                        closed.Set();
                    }
                }));
                closed.Wait(CloseWindowTimeout);
                return;
            }

            target.Close();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    protected override void ApplyLeaderboardTopMost()
    {
        RaceLeaderboardForm? target = leaderboardForm;
        if (target is not { IsDisposed: false } || !target.IsHandleCreated)
        {
            return;
        }

        if (target.InvokeRequired)
        {
            try
            {
                target.BeginInvoke(new Action(() =>
                {
                    if (ReferenceEquals(leaderboardForm, target))
                    {
                        ApplyLeaderboardTopMost();
                    }
                }));
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException)
            {
            }

            return;
        }

        WindowTopMostSync.Apply(getSettings().General.AlwaysOnTop, target.Handle);
    }

    protected override void ShowInGameMenuFailure(string detail)
    {
        SettingsMessageDialog.ShowThemed(
            owner,
            Localize("Race"),
            detail,
            MessageBoxButtons.OK,
            MessageBoxIcon.Error,
            Localize);
    }

}
