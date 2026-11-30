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
    private readonly Action<AppSettings> applySettings;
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
        Action<AppSettings> applySettings,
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

    public bool CanSwitchSettingsFile => !isOpen && !isRaceRoomActive();
    public bool CanSwitchRoute => !isOpen && !isRaceRoomActive();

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
        dialogHost = new SettingsDialogHost(
            getSettings(),
            settingsSnapshots,
            dispatch,
            () => !isRaceRoomActive(),
            ApplySettingsUnlessRaceRoomActive,
            Complete,
            (applied, update) =>
            {
                if (isRaceRoomActive())
                {
                    return;
                }

                if (!this.confirmSettingsChange(applied)) return;
                applySettings(applied);
                restartForUpdate(update);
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

        if (string.Equals(
                Path.GetFullPath(path),
                Path.GetFullPath(settingsRepository.SettingsPath),
                StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string previousPath = settingsRepository.SettingsPath;
        AppSettings nextSettings = settingsRepository.Load(path);
        if (confirmSettingsChange(nextSettings)) applySettings(nextSettings);
        else settingsRepository.Load(previousPath);
    }

    public void SwitchRoute(string routeId)
    {
        if (!CanSwitchRoute) return;
        AppSettings current = getSettings();
        RoutePreset? selected = current.Route.Presets.FirstOrDefault(route =>
            string.Equals(route.Id, routeId, StringComparison.OrdinalIgnoreCase));
        if (selected is null || string.IsNullOrEmpty(selected.Id) ||
            string.Equals(selected.Id, current.Route.ActiveRouteId, StringComparison.OrdinalIgnoreCase)) return;

        AppSettings next = settingsSnapshots.CreateSnapshot(current);
        RouteComparisonService.Capture(next);
        if (!RoutePresetService.Select(next.Route, selected.Name)) return;
        RouteComparisonService.Select(next);
        if (confirmSettingsChange(next) && CanSwitchRoute) applySettings(next);
    }

    public void Dispose()
    {
        dialogHost?.Dispose();
        dialogHost = null;
        isOpen = false;
    }

    private void Complete(SettingsDialogResult result)
    {
        if (result.DialogResult == DialogResult.OK && !isRaceRoomActive() && confirmSettingsChange(result.Result))
        {
            applySettings(result.Result);
        }

        Dispose();
        if (isMainHandleCreated())
        {
            registerHotkeys();
        }
    }

    private void ApplySettingsUnlessRaceRoomActive(AppSettings settings)
    {
        if (!isRaceRoomActive() && confirmSettingsChange(settings))
        {
            applySettings(settings);
        }
    }
}
