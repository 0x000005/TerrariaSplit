using TerrariaSplit.Desktop.Updating;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using TerrariaSplit.Desktop.Management;
using TerrariaSplit.Desktop.Overlay;
using TerrariaSplit.Desktop.Race;
using TerrariaSplit.Desktop.Runtime;
using TerrariaSplit.Linux;
using TerrariaSplit.Linux.Audio;
using TerrariaSplit.Linux.Automation;
using TerrariaSplit.Linux.Filtering;
using TerrariaSplit.Linux.Foreground;
using TerrariaSplit.Linux.Observation;
using TerrariaSplit.Linux.Desktop;
using TerrariaSplit.Terraria;
using TerrariaSplit.Terraria.Automation;
using TerrariaSplit.UI;

namespace TerrariaSplit.Desktop;

internal sealed partial class OverlayWindow : Window
{
    private readonly TimerOverlayControl overlay = new();
    private readonly Canvas viewport = new() { ClipToBounds = true };
    private readonly DesktopRunSession session;
    private readonly RaceShell race;
    private readonly LinuxDesktopIntegration desktop;
    private readonly LinuxSoundPlayerService sounds = new();
    private readonly LinuxTerrariaWorldWatcher watcher = new();
    private readonly LinuxForegroundWorldCreator foreground = new(new LinuxWorldSeedFilter());
    private readonly LinuxHeadlessWorldGenerator generator;
    private readonly LinuxWorldPoolService pool;
    private CancellationTokenSource? creation;
    private CancellationTokenSource? entering;
    private readonly DispatcherTimer controlTimer = new();
    private readonly ContextMenu menu = new();
    private Window? management;
    private StatisticsWindow? statistics;
    private AppSettings? lastSettings;
    private bool passThrough;
    private bool canTogglePassThrough;
    private bool ready;
    private bool launching;
    private string? lastWatchStatus;
    private string? lastHotkeyWarning;

    internal OverlayWindow(IRuntimeDataPaths paths)
    {
        Title = "TerrariaSplit";
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        SystemDecorations = SystemDecorations.None;
        CanResize = false;
        Action<Action> dispatch = action => Dispatcher.UIThread.Post(action);
        desktop = LinuxDesktopIntegration.Create(dispatch);
        session = new DesktopRunSession(dispatch, prompt => Confirm(prompt, T("Update Personal Data")), paths,
            _ => Confirm(T("The timing route has changed. End the current run and apply these settings?")), watcher);
        race = new RaceShell(new SettingsSnapshotFactory(), AppLog.ForSource(),
            () => session.CurrentSettings, () => session.BaseSettings, () => session.ViewState,
            () => session.WatcherDiagnostics.ProcessVersion,
            package => Report(session.ExecuteCommand(AppCommand.ApplyRouteOverride(package))),
            () => Report(session.ExecuteCommand(AppCommand.ClearRouteOverride())),
            settings =>
            {
                var result = session.ExecuteCommand(AppCommand.UpdateRaceSettings(settings));
                if (result.Failed) OnPersistenceFailed(result);
                return result.Succeeded;
            },
            PublishRaceEvent, ApplyRacePenaltyAsync, this, RefreshRacePresentation,
            () => Report(session.ExecuteCommand(AppCommand.ResetRun(recordStats: false, playResetSound: false, allowDuringRace: true))),
            new TerrariaRaceWorldLockService(), ApplyLeaderboardMode, Path.Combine(paths.DataDirectory, "RaceIcons"));
        session.RaceDisplayInvalidated += race.RefreshDisplay;
        generator = new LinuxHeadlessWorldGenerator(paths.WorldPoolScratchDirectory, new LinuxWorldSeedFilter());
        pool = new LinuxWorldPoolService(new WorldPoolStore(paths), generator, Path.Combine(paths.WorldPoolScratchDirectory, "finished"));
        viewport.Children.Add(overlay);
        Content = new Border
        {
            Background = Brushes.Transparent,
            Child = new Viewbox
            {
                Stretch = Stretch.Uniform,
                StretchDirection = Avalonia.Media.StretchDirection.DownOnly,
                Child = viewport
            }
        };
        ContextRequested += (_, e) =>
        {
            if (management is not null and not SettingsWindow) return;
            e.Handled = true;
            if (management is null && !race.IsRaceEnabled && session.CurrentSettings.General.PracticeMode &&
                e.TryGetPosition(overlay, out var point))
            {
                var split = overlay.HitTestCompletedSplitTime(point);
                if (split.HasValue || overlay.HitTestTimer(point))
                {
                    OpenManagement(() => TimeEditor(split)); return;
                }
            }
            // Avalonia raises Opening only for an attached ContextMenu, not for Open(control).
            BuildMenu();
            menu.Open(this);
        };
        InitializeOverlayResizing();
        overlay.IconLoadFailed += (path, ex) => AppLog.Event(Microsoft.Extensions.Logging.LogLevel.Warning,
            "Overlay", "overlay.icon.unavailable", new { path }, ex);
        session.StateChanged += Refresh;
        session.OperationFailed += OnPersistenceFailed;
        session.PresentationEffectRequested += ApplyShellEffect;
        controlTimer.Tick += (_, _) => session.Tick();
        desktop.HotkeyPressed += HandleHotkey;
        desktop.HotkeyRegistrationChanged += UpdateHotkeyState;
        desktop.BackendFailure += detail =>
        {
            if (!ready) return;
            passThrough = false;
            ApplyWindowMode();
            Notify(detail);
        };
        Opened += (_, _) =>
        {
            lastSettings = null;
            ready = true;
            Refresh();
            InitializeOverlayPlacement();
            controlTimer.Start();
            session.Tick();
            LinuxApplicationUpdateCommandLine.NotifyDesktopReady();
        };
        bool exitReady = false;
        Closing += (_, args) =>
        {
            if (!ready || exitReady) return;
            args.Cancel = true;
            if (closing) return;
            closing = true;
            session.StateChanged -= Refresh;
            session.PresentationEffectRequested -= ApplyShellEffect;
            session.RaceDisplayInvalidated -= race.RefreshDisplay;
            openingStatistics?.Cancel();
            desktop.SuspendHotkeys();
            controlTimer.Stop();
            creation?.Cancel();
            entering?.Cancel();
            if (management is PracticeWorldWindow picker) picker.Close();
            // Leave the closing callback before opening a modal PB confirmation.
            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    await Client.ClientLifetime.CloseAsync(() => automationTask, async () =>
                    {
                        PersistOverlayWindowPosition();
                        OperationResult result = session.FinalizeForExit();
                        if (!result.Failed) return;
                        var fault = PersistenceFault(result);
                        await DesktopDialogs.Message(Title!, fault.ToReport(), T("OK")).ShowDialog(this);
                    }, pool, generator, race);
                }
                finally
                {
                    exitReady = true;
                    Close();
                }
            });
        };
        Closed += (_, _) =>
        {
            ready = false;
            creation?.Cancel();
            entering?.Cancel();
            controlTimer.Stop();
            session.StateChanged -= Refresh;
            session.PresentationEffectRequested -= ApplyShellEffect;
            session.RaceDisplayInvalidated -= race.RefreshDisplay;
            race.Dispose();
            LinuxRaceRuntime.Close();
            session.Dispose();
            desktop.Dispose();
            sounds.Dispose();
            overlay.Dispose();
            if (!exitReady) _ = DisposeUnusedGenerationAsync();
        };
        Refresh();
    }

    private string T(string key) => Localizer.Get(key, session.CurrentSettings);
    private Task automationTask = Task.CompletedTask;

    private async Task DisposeUnusedGenerationAsync()
    {
        await pool.DisposeAsync();
        await generator.DisposeAsync();
    }
    private async Task LaunchAsync()
    {
        if (launching || !ready) return;
        launching = true;
        try
        {
            using var game = await Task.Run(NativeGameLauncher.Start);
            AppLog.Event(Microsoft.Extensions.Logging.LogLevel.Information, "Desktop", "game.started", new { pid = game.Id });
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            try { await game.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested) { return; }
            if (ready && game.ExitCode != 0)
                throw new InvalidOperationException($"Terraria exited during startup (exit code {game.ExitCode}).");
        }
        catch (Exception ex)
        {
            var fault = AppLog.Failure("Desktop", "game.start.failed", "Could not launch Terraria.", ex.Message, ex);
            if (ready) Notify(fault);
        }
        finally { launching = false; }
    }
    private bool Confirm(string prompt, string? title = null) =>
        IsVisible && DesktopDialogs.Confirm(management ?? this, prompt, T("OK"), T("Cancel"), title);
    private static AppFault PersistenceFault(OperationResult failure) =>
        AppLog.Failure("Storage", "desktop.persistence.failed", failure.Message,
            "The desktop session could not persist the requested change.", failure.Exception);

    private void OnPersistenceFailed(OperationResult failure)
    {
        var fault = PersistenceFault(failure);
        if (ready) Notify(fault);
    }
    private void ApplyShellEffect(ApplicationEffect effect)
    {
        switch (effect)
        {
            case PlaySoundEffect play: sounds.Play(play.Path); break;
            case StopAllSoundsEffect: sounds.StopAll(); break;
            case StartCreateWorldAutomationEffect:
                if (!closing && automationTask.IsCompleted) automationTask = CreateWorldAsync();
                break;
            case ShowPracticeWorldSelectorEffect:
                if (!closing && automationTask.IsCompleted) automationTask = OpenPracticeAsync();
                break;
            case CancelCreateWorldAutomationEffect: creation?.Cancel(); break;
            case CancelEnterWorldAutomationEffect: entering?.Cancel(); break;
            case ResetRaceProgressReportsEffect: race.ResetReportedProgress(); break;
            case QueueRaceProgressReportsEffect progress: race.QueueProgressReports(progress.RunStarted, progress.RunCompleted); break;
            case ToggleMouseClickThroughEffect when canTogglePassThrough:
                passThrough = !passThrough;
                ApplyWindowMode();
                break;
            case ClearOverlayAnimationEffect or ClearSplitCompletionAnimationEffect or
                TrackSegmentBestDeltaHighlightEffect or StartSplitCompletionAnimationEffect:
                Refresh();
                overlay.ApplyEffect(effect);
                break;
        }
    }
    private void PublishRaceEvent(SystemEvent systemEvent)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => PublishRaceEvent(systemEvent));
            return;
        }
        if (!ready) return;
        if (systemEvent is RaceModeSystemEvent mode)
        {
            watcher.SelectRaceClient(mode.Enabled ? LinuxRaceRuntime.Executable : null);
            if (!mode.Enabled) LinuxRaceRuntime.EndSession();
        }
        Report(session.Dispatch(systemEvent));
        if (systemEvent is RaceModeSystemEvent { Enabled: false } or RaceRosterSystemEvent { IsInRoom: false })
            RegisterHotkeys();
    }

    private Task<bool> ApplyRacePenaltyAsync(TimeSpan penalty, Task<bool> confirmation, CancellationToken token)
    {
        return ready ? session.QueueRacePenalty(penalty, confirmation, token) : Task.FromResult(false);
    }

    private void RefreshRacePresentation()
    {
        if (!ready) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(RefreshRacePresentation);
            return;
        }
        overlay.SetRacePresentation(race.GetMainTimerRankColor(session.ViewState.TimerPhase, session.ViewState.DisplayStatuses),
            race.IsInRoom ? race.CheatFilterIndicatorLevel : null);
    }

    private void ApplyLeaderboardMode(Window window, bool enabled)
    {
        if (ready && window.TryGetPlatformHandle() is { HandleDescriptor: "XID" } handle)
            desktop.ApplyOverlayWindow((nuint)handle.Handle, window.Topmost, enabled && canTogglePassThrough);
    }
    private void Refresh()
    {
        if (closing) return;
        var settings = session.CurrentSettings;
        if (!ReferenceEquals(lastSettings, settings))
        {
            lastSettings = settings;
            overlay.SetSettings(settings);
            ResizeToOverlay();
            Topmost = settings.General.AlwaysOnTop;
            if (ready) RegisterHotkeys();
            if (ready) pool.UpdateSettings(settings);
        }
        var observed = session.WatchSnapshot;
        var interval = observed.IsReady || session.RuntimeSnapshot.TimerPhase == SplitTimerPhase.Running
            ? RefreshRateSettings.ToInterval(settings.Advanced.ReadyUiControlHz)
            : TimeSpan.FromMilliseconds(250);
        if (controlTimer.Interval != interval) controlTimer.Interval = interval;
        if (!string.Equals(lastWatchStatus, observed.Status, StringComparison.Ordinal))
        {
            lastWatchStatus = observed.Status;
            var diagnostics = session.WatcherDiagnostics;
            AppLog.Provider.SetDependency("NativeTerraria", new
            {
                observed.ProcessId, observed.IsReady, observed.Status, diagnostics.ProcessVersion,
                diagnostics.Stage, diagnostics.LayoutStatus, diagnostics.CompatibilityHint
            });
        }
        overlay.SetState(session.RuntimeSnapshot, observed.Facts);
    }
    private void RegisterHotkeys(bool resume = false)
    {
        if (closing || management is not null) return;
        UpdateHotkeyState(resume ? desktop.ResumeHotkeys(session.CurrentSettings) : desktop.RegisterConfiguredHotkeys(session.CurrentSettings));
    }
    private void UpdateHotkeyState(IReadOnlyList<DesktopHotkeyRegistrationWarning> warnings)
    {
        if (!ready) return;
        var capabilities = desktop.Capabilities;
        AppLog.Provider.SetDependency("Desktop", new { capabilities, warnings });
        var key = session.CurrentSettings.Hotkeys.MouseClickThroughKey;
        canTogglePassThrough = capabilities.GlobalHotkeys.IsSupported && capabilities.MouseClickThrough.IsSupported &&
            !HotkeyGesture.IsUnassigned(key) &&
            warnings.All(w => w.Action != HotkeyAction.MouseClickThrough);
        if (!canTogglePassThrough) passThrough = false;
        ApplyWindowMode();
        string? summary = warnings.Count == 0 ? null : string.Join(Environment.NewLine, warnings.Select(FormatHotkeyWarning));
        if (lastHotkeyWarning == summary) return;
        lastHotkeyWarning = summary;
        if (summary is null) return;
        foreach (var warning in warnings)
            AppLog.Event(LogLevel.Warning, "Desktop", "desktop.hotkey.unavailable", warning);
        Dispatcher.UIThread.Post(() =>
        {
            if (ready && lastHotkeyWarning == summary)
                Notify(T("Some hotkeys could not be registered:") + Environment.NewLine + summary);
        });
    }

    private string FormatHotkeyWarning(DesktopHotkeyRegistrationWarning warning)
    {
        string action = T(HotkeyBindings.GetLabel(warning.Action));
        string keys = HotkeyGesture.Parse(warning.Keys)?.Format() ?? warning.Keys;
        return warning.Kind switch
        {
            DesktopHotkeyWarningKind.Duplicate => string.Format(T("{0}: {1} is duplicated; only the first action using this key is active."), action, keys),
            DesktopHotkeyWarningKind.Invalid => string.Format(T("{0}: {1} is not allowed as a hotkey."), action, keys),
            DesktopHotkeyWarningKind.SystemRegistrationFailed =>
                string.Format(T("{0}: {1} registration failed. It may be used by another program. ({2})"), action, keys, warning.Detail),
            _ => $"{action}: {warning.Detail}"
        };
    }
    private void ApplyWindowMode()
    {
        if (TryGetPlatformHandle() is not { HandleDescriptor: "XID" } handle)
        {
            passThrough = false;
            overlay.SetMouseClickThrough(false);
            return;
        }
        var result = desktop.ApplyOverlayWindow((nuint)handle.Handle, Topmost, passThrough);
        if (!result.ClickThrough.Succeeded)
        {
            passThrough = false;
            AppLog.Event(Microsoft.Extensions.Logging.LogLevel.Debug, "Desktop", "overlay.click-through.unavailable", result.ClickThrough);
        }
        overlay.SetMouseClickThrough(passThrough);
        race.ApplyMouseClickThrough(passThrough);
    }
    private void BuildMenu()
    {
        MenuItem ActionItem(string key, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = T(key), IsEnabled = enabled };
            item.Click += (_, _) => action();
            return item;
        }
        var settings = session.CurrentSettings;
        bool CanSwitch() => !closing && Client.SettingsEditSession.CanSwitch(management is not null, race.IsInRoom || session.RaceState.IsInRoom);
        MenuItem Choice(string name, bool active, Func<OperationResult> select)
        {
            var item = new MenuItem { Header = name, IsEnabled = !active, ToggleType = MenuItemToggleType.CheckBox, IsChecked = active };
            item.Click += (_, _) => { if (CanSwitch()) Report(select()); };
            return item;
        }
        bool canChange = CanSwitch();
        var routes = new MenuItem { Header = T("Switch route"), IsEnabled = canChange };
        routes.ItemsSource = session.Routes.Select(r => Choice(r.Name, string.Equals(r.Id, settings.Route.ActiveRouteId, StringComparison.OrdinalIgnoreCase),
            () => session.SwitchRoute(r.Id, CanSwitch))).ToArray();
        var configs = new MenuItem { Header = T("Switch config"), IsEnabled = canChange };
        configs.ItemsSource = session.SettingsFiles.Select(path => Choice(Path.GetFileName(path), path == session.SettingsPath,
            () => session.SwitchSettingsFile(path, CanSwitch))).ToArray();
        var seed = ActionItem("Seed Filtering", () => Report(session.ExecuteCommand(AppCommand.ToggleCheats())));
        seed.ToggleType = MenuItemToggleType.CheckBox;
        seed.IsChecked = settings.Automation.AutoCreate.EnableSeedFiltering;
        seed.IsEnabled = !session.RaceState.IsModeEnabled;
        var items = new List<Control> {
            ActionItem("Statistics...", OpenStatistics),
            ActionItem("Race...", race.OpenRaceEntryPoint),
            ActionItem("Settings...", () => OpenManagement(CreateSettingsWindow), !race.IsInRoom),
            seed, routes, configs, new Separator()
        };
        if (watcher.CurrentProcess is null && !race.IsRaceEnabled && !LinuxRaceRuntime.IsRunning)
            items.Add(ActionItem("Launch Terraria", () => _ = LaunchAsync(), !launching));
        else if (!session.WatchSnapshot.IsReady && watcher.CurrentProcess is not null)
            items.Add(ActionItem("Terraria connection…", () =>
            {
                var diagnostics = session.WatcherDiagnostics;
                string message = diagnostics.Stage == "cannot read process memory"
                    ? T("Close the game, keep Steam running, then choose Launch Terraria from the timer menu.")
                    : session.WatchSnapshot.Status;
                Notify(message + Environment.NewLine + diagnostics.CompatibilityHint);
            }));
        items.Add(ActionItem("Exit", Close));
        menu.ItemsSource = items;
    }

    private CancellationTokenSource? openingStatistics;
    private bool closing;

    private async void OpenStatistics()
    {
        if (openingStatistics is not null || closing) return;
        if (statistics is not null)
        {
            if (statistics.WindowState == WindowState.Minimized) statistics.WindowState = WindowState.Normal;
            statistics.Activate();
            return;
        }
        using var cancellation = new CancellationTokenSource();
        openingStatistics = cancellation;
        try
        {
            var snapshot = session.CreateSettingsSnapshot();
            var index = await TerrariaSplit.Client.StatisticsHistoryIndex.LoadAsync(snapshot, session.TimeSets, cancellation.Token);
            if (closing || cancellation.IsCancellationRequested) return;
            statistics = new StatisticsWindow(snapshot, session.TimeSets, index);
            statistics.Closed += (_, _) => statistics = null;
            statistics.Show(this);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception error)
        {
            statistics = null;
            if (!closing) Notify(AppLog.Failure("Statistics", "statistics.open.failed", "Failed to open statistics.", error.Message, error));
        }
        finally { openingStatistics = null; }
    }

    private SettingsWindow CreateSettingsWindow()
    {
        AppSettings initial = session.CreateSettingsSnapshot();
        var edit = new TerrariaSplit.Client.SettingsEditSession(initial);
        return new SettingsWindow(initial, draft =>
        {
            if (race.IsInRoom) return OperationResult.Failure(T("Settings cannot be saved while in a Race room."));
            var result = session.ApplySettings(edit.Prepare(draft, session.BaseSettings));
            if (result.Succeeded) edit.Accept(draft);
            return result;
        }, desktop.RequiresGlobalHotkeyAuthorization ? RequestHotkeysAsync : null, () => Dispatcher.UIThread.Post(Close),
            backup => GameSaveSession.PrepareFolder(watcher.CurrentProcess, backup));
    }

    private async Task RequestHotkeysAsync(AppSettings draft)
    {
        var warnings = await desktop.RequestGlobalHotkeyPermissionAsync(draft);
        if (warnings.Count > 0) Notify(string.Join(Environment.NewLine, warnings.Select(w => w.Detail)));
    }

    private Window TimeEditor(int? split)
    {
        TimeSpan? value = split is int i ? session.RuntimeSnapshot.Statuses[i].Time : session.RuntimeSnapshot.ElapsedNow();
        var window = new Window { Title = T(split.HasValue ? "Edit split time" : "Edit total time"),
            Width = 320, SizeToContent = SizeToContent.Height, CanResize = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var input = new TextBox
        {
            Text = value is TimeSpan time ? TimeText.FormatRecord(time) : string.Empty,
            FontFamily = new FontFamily("monospace"), FontSize = 17, FontWeight = FontWeight.SemiBold,
            Height = 36, Padding = new Thickness(12, 0), TextAlignment = TextAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
        };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
        window.Classes.Add("management");
        var ok = new Button { Content = T("OK"), IsDefault = true, Classes = { "primary" } };
        var cancel = new Button { Content = T("Cancel"), IsCancel = true };
        void ValidateTime()
        {
            ok.IsEnabled = (split.HasValue && string.IsNullOrWhiteSpace(input.Text)) ||
                (TimeText.TryParse(input.Text, out var parsed) && parsed >= TimeSpan.Zero);
            error.IsVisible = false;
        }
        input.TextChanged += (_, _) => ValidateTime();
        ValidateTime();
        cancel.Click += (_, _) => window.Close();
        ok.Click += (_, _) =>
        {
            TimeSpan? parsed = null;
            if (TimeText.TryParse(input.Text, out var time) && time >= TimeSpan.Zero) parsed = time;
            else if (!split.HasValue || !string.IsNullOrWhiteSpace(input.Text)) { error.Text = T("Invalid time"); return; }
            var result = split is int index ? session.SetSplitTime(index, parsed) : session.SetTotalTime(parsed!.Value);
            if (result.Succeeded) window.Close();
            else { error.Text = result.Message; error.IsVisible = true; }
        };
        ok.MinWidth = cancel.MinWidth = 74;
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 6, Children = { cancel, ok } };
        var footer = new Border { Classes = { "footer" }, Child = actions };
        DockPanel.SetDock(footer, Dock.Bottom);
        window.Content = new DockPanel { Children = { footer,
            new StackPanel { Margin = new Thickness(18, 12, 18, 16), Children = { input, error } } } };
        window.Opened += (_, _) => { input.Focus(); input.SelectAll(); };
        return window;
    }
    private async void OpenManagement(Func<Window> create)
    {
        if (management is not null) { management.Activate(); return; }
        try
        {
            management = create();
            session.ClearPendingMenuActions();
            desktop.SuspendHotkeys();
            if (management is SettingsWindow settings)
            {
                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                settings.Closed += (_, _) => closed.TrySetResult();
                settings.Show(this);
                await closed.Task;
            }
            else await management.ShowDialog(this);
        }
        catch (Exception ex)
        {
            AppLog.Failure("Desktop", "desktop.window.failed", "Could not open the window.", ex.Message, ex);
            if (ready) Notify(ex.Message);
        }
        finally
        {
            management = null;
            if (ready) RegisterHotkeys(resume: true);
        }
    }
    private void Notify(string message) => DesktopDialogs.Message(Title!, message, T("OK")).Show(management ?? this);
    private void Notify(AppFault fault) => DesktopDialogs.Message(Title!, fault.ToReport(), T("OK"),
        fault: fault, chinese: LanguageNames.IsChinese(session.CurrentSettings.General.Language)).Show(management ?? this);
    private void ReportAutomationFailure(LinuxForegroundWorldCreationResult result, bool practice)
    {
        if (!ready || result.Succeeded) return;
        if (result.Fault is { } fault) ShowAutomationFailure(fault, practice);
        else Notify(T(result.Diagnostic));
    }

    private void ShowAutomationFailure(AppFault fault, bool practice)
    {
        if (!ready || closing) return;
        string title = T(practice ? "Practice world" : "Create World");
        string summary = T(practice ? "Could not load the practice world." : "World generation failed.");
        DesktopDialogs.Message(title, summary + Environment.NewLine + fault.ToReport(), T("OK"),
            fault: fault, chinese: LanguageNames.IsChinese(session.CurrentSettings.General.Language)).Show(management ?? this);
    }
    private void Report(OperationResult result) { if (result.Failed) Notify(result.Message); }
    private void HandleHotkey(HotkeyAction action)
    {
        if (!ready || closing || management is not null) return;
        Report(session.HandleHotkey(action, creation is not null, entering is not null));
    }

    private async Task OpenPracticeAsync()
    {
        if (creation is not null || entering is not null || management is not null) return;
        var target = watcher.CurrentProcess;
        if (target is null || session.WatchSnapshot is not { IsReady: true, IsGameMenu: true } ||
            target.ProcessId != session.WatchSnapshot.ProcessId)
        {
            Notify(session.WatchSnapshot.Status);
            return;
        }
        using var cancellation = new CancellationTokenSource();
        entering = cancellation;
        using var operation = AppLog.BeginOperation("Enter world", new { target.ProcessId, target.GameVersion });
        try
        {
            var picker = new PracticeWorldWindow(session.CurrentSettings);
            if (LinuxForegroundWindowActivation.TryGetGameClientBounds(target, out var bounds, out _))
                picker.CenterOnGame(bounds);
            management = picker;
            desktop.SuspendHotkeys();
            try { await picker.ShowDialog(this); }
            finally
            {
                management = null;
                if (ready && !closing) RegisterHotkeys(resume: true);
            }
            if (closing || !ready || picker.SelectedSlot is not { } slot) return;
            session.ClearPendingMenuActions();
            var validation = PracticeSaveSources.Resolve(slot, out _);
            if (validation.Failed)
            {
                ShowAutomationFailure(AutomationResult.InvalidPracticeSlot(validation).RecordFailure().Fault!, practice: true);
                return;
            }
            async Task InstallAsync(CancellationToken token)
            {
                var saves = await Task.Run(() => GameSaveSession.Open(target), token);
                var files = await saves.InstallPracticeAsync(slot, token);
                if (!files.Succeeded) throw new IOException(files.Diagnostic);
            }
            var result = await foreground.OpenPracticeMenuAsync(target, InstallAsync, cancellation.Token);
            ReportAutomationFailure(result, practice: true);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            ShowAutomationFailure(AutomationResult.PracticeFailure(ex).RecordFailure().Fault!, practice: true);
        }
        finally
        {
            entering = null;
        }
    }

    private async Task CreateWorldAsync()
    {
        if (creation is not null || entering is not null || management is not null) return;
        if (watcher.CurrentProcess is not { } target || !session.WatchSnapshot.IsReady ||
            session.WatchSnapshot.IsGameMenu != true || session.WatchSnapshot.ProcessId != target.ProcessId)
        {
            Notify(session.WatchSnapshot.Status);
            return;
        }
        using var cancellation = new CancellationTokenSource();
        creation = cancellation;
        using var operation = AppLog.BeginOperation("Create world", new { target.ProcessId, target.GameVersion,
            options = AutomationDiagnostics.WorldOptions(session.CurrentSettings.Automation.AutoCreate) });
        try
        {
            var settings = session.CreateSettingsSnapshot();
            var options = settings.Automation.AutoCreate;
            async Task<LinuxSaveService> PrepareSavesAsync(CancellationToken token)
            {
                var saves = await Task.Run(() => GameSaveSession.Open(target), token);
                var prepared = await saves.PrepareAsync(options.PreserveExistingSaves, token);
                if (!prepared.Succeeded) throw new IOException(prepared.Diagnostic);
                return saves;
            }
            LinuxForegroundWorldCreationResult result;
            var server = pool.CurrentInstallation;
            if (options.EnableWorldPool && server?.Version == target.GameVersion &&
                LinuxWorldPoolService.TryGetSignature(settings, server, out var signature) &&
                pool.TryAcquireWorld(signature, out var lease, out _) && lease is not null)
            {
                using (lease)
                {
                    async Task<string> InstallWorldAsync(CancellationToken token)
                    {
                        if (!lease.Metadata.MatchesWorldOptions(options))
                            throw new InvalidDataException("The pooled world does not match the requested world settings.");
                        var saves = await PrepareSavesAsync(token);
                        var installed = await saves.InstallPooledWorldAsync(lease, token);
                        if (!installed.Succeeded || installed.InstalledWorldPath is null) throw new IOException(installed.Diagnostic);
                        return installed.InstalledWorldPath;
                    }
                    result = await foreground.PrepareInstalledWorldAsync(target, options, InstallWorldAsync, false, cancellation.Token);
                }
            }
            else
            {
                result = await foreground.CreateAsync(target, options, false, cancellation.Token, PrepareSavesAsync);
            }
            ReportAutomationFailure(result, practice: false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            ShowAutomationFailure(AutomationResult.WorldFailure(ex).RecordFailure().Fault!, practice: false);
        }
        finally { creation = null; }
    }
}
