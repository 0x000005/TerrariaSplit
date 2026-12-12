using System.Drawing;
using System.Windows.Forms;

namespace TerrariaSplit.UI;

internal sealed class SettingsShell : IDisposable
{
    private readonly Func<AppSettings> getSettings;
    private readonly Func<bool> isRaceRoomActive;
    private readonly ISettingsRepository settingsRepository;
    private readonly ISettingsSnapshotFactory settingsSnapshots;
    private readonly Action<Action> dispatch;
    private readonly Func<AppSettings, bool> applySettings;
    private readonly Action clearPendingMenuActions;
    private readonly Action disposeHotkeys;
    private readonly Action registerHotkeys;
    private readonly Func<bool> isMainHandleCreated;
    private readonly Func<Rectangle> getOwnerBounds;
    private readonly Action<PreparedApplicationUpdate> restartForUpdate;
    private readonly Func<AppSettings, bool> confirmSettingsChange;
    private SettingsDialogHost? dialogHost;
    private bool isOpen;

    public SettingsShell(
        Func<AppSettings> getSettings,
        Func<bool> isRaceRoomActive,
        ISettingsRepository settingsRepository,
        ISettingsSnapshotFactory settingsSnapshots,
        Action<Action> dispatch,
        Func<AppSettings, bool> applySettings,
        Action clearPendingMenuActions,
        Action disposeHotkeys,
        Action registerHotkeys,
        Func<bool> isMainHandleCreated,
        Func<Rectangle> getOwnerBounds,
        Action<PreparedApplicationUpdate> restartForUpdate,
        Func<AppSettings, bool>? confirmSettingsChange = null)
    {
        this.getSettings = getSettings;
        this.isRaceRoomActive = isRaceRoomActive;
        this.settingsRepository = settingsRepository;
        this.settingsSnapshots = settingsSnapshots;
        this.dispatch = dispatch;
        this.applySettings = applySettings;
        this.clearPendingMenuActions = clearPendingMenuActions;
        this.disposeHotkeys = disposeHotkeys;
        this.registerHotkeys = registerHotkeys;
        this.isMainHandleCreated = isMainHandleCreated;
        this.getOwnerBounds = getOwnerBounds;
        this.restartForUpdate = restartForUpdate;
        this.confirmSettingsChange = confirmSettingsChange ?? (_ => true);
    }

    public bool IsOpen => isOpen;
    public IntPtr DialogWindowHandle => dialogHost?.WindowHandle ?? IntPtr.Zero;

    public bool CanSwitchSettingsFile => Client.SettingsEditSession.CanSwitch(isOpen, isRaceRoomActive());
    public bool CanSwitchRoute => CanSwitchSettingsFile;

    public void Open()
    {
        if (isRaceRoomActive())
        {
            return;
        }

        if (isOpen)
        {
            dialogHost?.Activate();
            return;
        }

        isOpen = true;
        disposeHotkeys();
        clearPendingMenuActions();
        AppSettings initial = getSettings();
        var edit = new TerrariaSplit.Client.SettingsEditSession(initial);
        bool CommitDraft(AppSettings draft)
        {
            if (isRaceRoomActive() || !isOpen) return false;
            var next = edit.Prepare(draft, getSettings());
            if (!confirmSettingsChange(next) || isRaceRoomActive() || !isOpen || !applySettings(next)) return false;
            edit.Accept(draft);
            return true;
        }
        dialogHost = new SettingsDialogHost(
            initial,
            settingsSnapshots,
            dispatch,
            () => !isRaceRoomActive(),
            CommitDraft,
            Complete,
            (applied, update) =>
            {
                if (CommitDraft(applied)) restartForUpdate(update);
                else update.Discard();
            },
            getOwnerBounds());
        dialogHost.Show();
    }

    public void SwitchSettingsFile(string path)
    {
        if (!CanSwitchSettingsFile)
        {
            return;
        }

        OperationResult result = TerrariaSplit.Client.SettingsEditSession.SwitchProfile(
            settingsRepository, path, next => confirmSettingsChange(next) && CanSwitchSettingsFile, applySettings);
        ReportSwitchFailure(result);
    }

    private void ReportSwitchFailure(OperationResult result)
    {
        // A failed settings write is presented by the effect executor itself.
        if (result.Failed && result.Exception is { } error)
        {
            var fault = AppLog.Failure("Settings", "settings.switch.failed", result.Message, error.Message, error);
            SettingsMessageDialog.ShowThemed(null, Localizer.Get("Settings", getSettings()), fault.ToReport(),
                MessageBoxButtons.OK, MessageBoxIcon.Error, text => Localizer.Get(text, getSettings()),
                selectableMessage: true, fault: fault);
        }
    }

    public void SwitchRoute(string routeId)
    {
        if (!CanSwitchRoute) return;
        var result = Client.SettingsEditSession.SwitchRoute(getSettings(), routeId,
            next => confirmSettingsChange(next) && CanSwitchRoute,
            next => applySettings(next) ? OperationResult.Success() : OperationResult.Failure("The settings change was not applied."));
        ReportSwitchFailure(result);
    }

    public void Dispose()
    {
        dialogHost?.Dispose();
        dialogHost = null;
        isOpen = false;
    }

    private void Complete()
    {
        Dispose();
        if (isMainHandleCreated())
        {
            registerHotkeys();
        }
    }

}
