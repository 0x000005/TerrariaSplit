using TerrariaSplit.Application;
using TerrariaSplit.Application.Diagnostics;
using TerrariaSplit.Application.Ports;
using TerrariaSplit.Configuration;
using TerrariaSplit.Domain;
using TerrariaSplit.Infrastructure;
using TerrariaSplit.Linux.Observation;
using TerrariaSplit.Storage;

namespace TerrariaSplit.Desktop.Runtime;

/// <summary>
/// Owns the desktop application's controller and side effects. Construct and use
/// this session on the UI thread; dispatch must marshal watcher callbacks there.
/// </summary>
public sealed class DesktopRunSession : IDisposable
{
    private readonly int ownerThreadId = Environment.CurrentManagedThreadId;
    private readonly ISettingsSnapshotFactory settingsSnapshots = new SettingsSnapshotFactory();
    private readonly AppSettingsRepository settingsRepository;
    private readonly SplitTimeSetRepository allTimeSets;
    private readonly TerrariaSplit.Client.ClientEffectExecutor effects;
    private bool exitFinalized;
    private readonly ApplicationController controller;
    private readonly TerrariaMonitorCoordinator monitor;
    private readonly Func<AppSettings, bool>? confirmSettingsChange;
    private bool disposed;

    public DesktopRunSession(
        Action<Action> dispatch,
        Func<string, bool>? confirmPersonalBestUpdate = null,
        IRuntimeDataPaths? paths = null,
        Func<AppSettings, bool>? confirmSettingsChange = null,
        ITerrariaWorldWatcher? watcher = null)
    {
        ArgumentNullException.ThrowIfNull(dispatch);
        DataPaths = paths ?? AppContextRuntimeDataPaths.Default;
        this.confirmSettingsChange = confirmSettingsChange;
        allTimeSets = new SplitTimeSetRepository(DataPaths);
        settingsRepository = new AppSettingsRepository(DataPaths, allTimeSets);
        AppSettings settings = settingsRepository.Load();
        AppLog.SetMinimumLevel(settings.Advanced.MinimumLogLevel);
        controller = new ApplicationController(settings, settingsSnapshots);
        var runFinalization = new RunFinalizationPersistence(
            new RunStatsRepository(allTimeSets), allTimeSets, confirmPersonalBestUpdate ?? (_ => false));
        monitor = new TerrariaMonitorCoordinator(
            watcher ?? new LinuxTerrariaWorldWatcher(),
            new UnsupportedUiScalePatchApplier(),
            dispatch,
            AppLog.ForSource());
        monitor.WatcherPollCompleted += HandleWatcherPollCompleted;
        effects = new(settingsRepository.Save, runFinalization,
            command => controller.AcceptRuntimeCommandSequence(monitor.SubmitRuntimeCommand(command), command.Kind), ApplyPresentation);
        controller.AcceptRuntimeCommandSequence(monitor.SetRuntimeDefinitions(controller.Definitions), RuntimeCommandKind.SetDefinitions);
        UpdateMonitorSettings();
    }

    public IRuntimeDataPaths DataPaths { get; }

    public AppSettings CurrentSettings => controller.Settings;

    internal AppSettings BaseSettings => controller.BaseSettings;
    internal RaceSystemState RaceState => controller.SystemState.Race;

    public RuntimeRunSnapshot RuntimeSnapshot => controller.ViewState.RuntimeSnapshot;

    public ApplicationViewState ViewState => controller.ViewState;

    public TerrariaWatchSnapshot WatchSnapshot => monitor.CurrentSnapshot;

    public TerrariaWatcherDiagnostics WatcherDiagnostics => monitor.CurrentDiagnostics;

    public SplitTimeSetRepository TimeSets => allTimeSets;

    public SplitTimeSetRepository CurrentRouteTimeSets => allTimeSets.ForRoute(CurrentSettings.Route.ActiveRouteId);

    public string SettingsPath => settingsRepository.SettingsPath;

    public IReadOnlyList<string> SettingsFiles => settingsRepository.GetSettingsFiles();

    public IReadOnlyList<RoutePreset> Routes => CurrentSettings.Route.Presets;

    public event Action? StateChanged;

    public event Action<OperationResult>? OperationFailed;

    public event Action<ApplicationEffect>? PresentationEffectRequested;
    internal event Action<DisplayRefreshLevel>? RaceDisplayInvalidated;

    public AppSettings CreateSettingsSnapshot()
    {
        EnsureAccess();
        return settingsSnapshots.CreateSnapshot(CurrentSettings);
    }

    public void Tick()
    {
        if (disposed)
        {
            return;
        }

        EnsureAccess();
        // The Linux observer is read-only. The Windows IL patch is never scheduled.
        monitor.Tick(RuntimeSnapshot.TimerPhase, patchEnabled: false);
    }

    internal OperationResult HandleHotkey(HotkeyAction action, bool creating, bool entering)
    {
        EnsureAccess();
        return HotkeyCommandMapper.TryMap(action, DateTime.UtcNow, creating, entering,
            RaceState.IsModeEnabled, RaceState.IsInRoom, out var command)
            ? ExecuteCommand(command)
            : OperationResult.Success();
    }

    internal void ClearPendingMenuActions()
    {
        EnsureAccess();
        controller.AcceptRuntimeCommandSequence(monitor.ClearPendingMenuActions(), RuntimeCommandKind.ClearPendingMenuActions);
    }

    internal OperationResult SaveWindowPosition(int x, int y)
    {
        EnsureAccess();
        var overlay = BaseSettings.Overlay;
        if (overlay.WindowPositionX == x && overlay.WindowPositionY == y) return OperationResult.Success();
        var snapshot = settingsSnapshots.CreateSnapshot(BaseSettings);
        snapshot.Overlay.WindowPositionX = x;
        snapshot.Overlay.WindowPositionY = y;
        var saved = settingsRepository.Save(snapshot);
        if (saved.Succeeded)
        {
            overlay.WindowPositionX = CurrentSettings.Overlay.WindowPositionX = x;
            overlay.WindowPositionY = CurrentSettings.Overlay.WindowPositionY = y;
        }
        return saved;
    }

    public OperationResult SetSplitTime(int splitIndex, TimeSpan? time)
    {
        EnsureAccess();
        if (!CurrentSettings.General.PracticeMode)
        {
            return OperationResult.Failure("Practice time editing is disabled in settings.");
        }

        if (splitIndex < 0 || splitIndex >= RuntimeSnapshot.Statuses.Count)
        {
            return OperationResult.Failure("The selected split does not exist.");
        }

        if (time < TimeSpan.Zero)
        {
            return OperationResult.Failure("Split time cannot be negative.");
        }

        return ExecuteCommand(AppCommand.EditPracticeSplitTime(splitIndex, time));
    }

    public OperationResult SetTotalTime(TimeSpan time)
    {
        EnsureAccess();
        if (!CurrentSettings.General.PracticeMode)
        {
            return OperationResult.Failure("Practice time editing is disabled in settings.");
        }

        if (time < TimeSpan.Zero)
        {
            return OperationResult.Failure("Total time cannot be negative.");
        }

        return ExecuteCommand(AppCommand.EditPracticeTotalTime(time));
    }

    public OperationResult ApplySettings(AppSettings settings)
    {
        EnsureAccess();
        ArgumentNullException.ThrowIfNull(settings);
        AppSettings snapshot = settingsSnapshots.CreateSnapshot(settings);
        if (!ConfirmSettingsChange(snapshot))
        {
            return OperationResult.Failure("The settings change was canceled.");
        }

        return ExecuteCommand(AppCommand.ApplySettings(snapshot));
    }

    public OperationResult SwitchRoute(string routeId, Func<bool>? available = null)
    {
        EnsureAccess();
        if (RaceState.IsInRoom || available?.Invoke() == false) return OperationResult.Success();
        return Client.SettingsEditSession.SwitchRoute(BaseSettings, routeId,
            next => ConfirmSettingsChange(next) && !RaceState.IsInRoom && available?.Invoke() != false,
            next => ExecuteCommand(AppCommand.ApplySettings(next)));
    }

    public OperationResult SwitchSettingsFile(string path, Func<bool>? available = null)
    {
        EnsureAccess();
        if (RaceState.IsInRoom || available?.Invoke() == false) return OperationResult.Success();
        OperationResult commit = OperationResult.Success();
        var selection = Client.SettingsEditSession.SwitchProfile(settingsRepository, path,
            next => ConfirmSettingsChange(next) && !RaceState.IsInRoom && available?.Invoke() != false, next =>
        {
            AppSettings before = controller.BaseSettings;
            commit = ExecuteCommand(AppCommand.ApplySettings(next));
            // A run archive can fail after the profile has already committed.
            return !ReferenceEquals(before, controller.BaseSettings);
        });
        return commit.Failed ? commit : selection;
    }

    internal OperationResult FinalizeForExit()
    {
        EnsureAccess();
        if (exitFinalized) return OperationResult.Success();
        exitFinalized = true;
        monitor.WatcherPollCompleted -= HandleWatcherPollCompleted;
        return ExecuteCommand(AppCommand.ResetRun(recordStats: true, playResetSound: false, allowDuringRace: true));
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        EnsureAccess();
        var result = FinalizeForExit();
        if (result.Failed) OperationFailed?.Invoke(result);
        disposed = true;
        monitor.Dispose();
    }

    private bool ConfirmSettingsChange(AppSettings next)
    {
        if (!TerrariaSplit.Client.SettingsEditSession.RequiresConfirmation(controller, next))
        {
            return true;
        }

        return confirmSettingsChange?.Invoke(next) == true;
    }

    internal OperationResult ExecuteCommand(AppCommand command) => Dispatch(new ControlCommandSystemEvent(command));

    internal Task<bool> QueueRacePenalty(TimeSpan penalty, Task<bool> confirmation, CancellationToken cancellationToken)
    {
        EnsureAccess();
        return monitor.SubmitRacePenalty(controller, penalty, confirmation, cancellationToken);
    }

    internal OperationResult Dispatch(SystemEvent systemEvent)
    {
        EnsureAccess();
        var failures = new List<OperationResult>();
        ApplyUpdate(controller.HandleSystemEvent(systemEvent), failures);
        StateChanged?.Invoke();
        return failures.Count == 0 ? OperationResult.Success() : failures[0];
    }

    private void HandleWatcherPollCompleted(WatcherPollNotification notification)
    {
        if (disposed)
        {
            return;
        }

        EnsureAccess();
        var failures = new List<OperationResult>();
        ApplyUpdate(controller.HandleSystemEvent(new RuntimeWatcherSystemEvent(notification)), failures);
        monitor.UpdateRunPhase(RuntimeSnapshot.TimerPhase);
        StateChanged?.Invoke();
        foreach (var failure in failures) OperationFailed?.Invoke(failure);
    }

    private void ApplyUpdate(ApplicationUpdate update, List<OperationResult> failures)
    {
        effects.Apply(update.Effects, e => ApplyUpdate(controller.HandleSystemEvent(e), failures), failures.Add);
        DisplayRefreshLevel? refresh = null;
        foreach (var invalidation in update.DisplayInvalidations)
            if ((invalidation.Targets & DisplayInvalidationTarget.RaceLeaderboard) != 0 &&
                (refresh == null || invalidation.Level > refresh.Value))
                refresh = invalidation.Level;
        if (refresh.HasValue) RaceDisplayInvalidated?.Invoke(refresh.Value);
    }

    private void UpdateMonitorSettings()
    {
        AppLog.SetMinimumLevel(CurrentSettings.Advanced.MinimumLogLevel);
        monitor.UpdateReadyWatcherPollInterval(
            RefreshRateSettings.ToInterval(CurrentSettings.Advanced.ReadyWatcherPollHz));
    }

    private void ApplyPresentation(ApplicationEffect effect)
    {
        switch (effect)
        {
            case ApplySettingsToShellEffect:
                UpdateMonitorSettings();
                break;
            case ResetUiScalePatchStateEffect:
                monitor.ResetUiScalePatchState();
                break;
            case RefreshTimerOverlaySettingsEffect or RefreshRuntimeUiEffect:
                break; // StateChanged publishes the committed snapshot after dispatch.
            default:
                PresentationEffectRequested?.Invoke(effect);
                break;
        }
    }

    private void EnsureAccess()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (Environment.CurrentManagedThreadId != ownerThreadId)
        {
            throw new InvalidOperationException("The desktop run session must be accessed on its owning UI thread.");
        }
    }

    private sealed class UnsupportedUiScalePatchApplier : ITerrariaUiScalePatchApplier
    {
        public TerrariaUiScalePatchResult TryApply(CancellationToken cancellationToken)
        {
            return new TerrariaUiScalePatchResult(TerrariaUiScalePatchStatus.Unsupported, null,
                "The Windows UI scale patch is not supported on Linux.");
        }
    }
}
