namespace TerrariaSplit.Application;

public abstract record ApplicationEffect;

public sealed record SubmitRuntimeCommandEffect(RuntimeCommand Command)
    : ApplicationEffect;

public sealed record StopAllSoundsEffect()
    : ApplicationEffect;

public sealed record PlaySoundEffect(string Path)
    : ApplicationEffect;

public sealed record ToggleMouseClickThroughEffect()
    : ApplicationEffect;

public sealed record ClearOverlayAnimationEffect()
    : ApplicationEffect;

public sealed record ClearSplitCompletionAnimationEffect()
    : ApplicationEffect;

public sealed record TrackSegmentBestDeltaHighlightEffect(int SplitIndex)
    : ApplicationEffect;

public sealed record StartSplitCompletionAnimationEffect(int SplitIndex)
    : ApplicationEffect;

public sealed record SaveSettingsEffect(AppSettings Settings, SettingsCommitKind Kind = SettingsCommitKind.PersistOnly)
    : ApplicationEffect
{
    public SettingsSavedSystemEvent Acknowledge() => new(Settings, Kind);
}

public sealed record ShowPersistenceFailureEffect(OperationResult Result)
    : ApplicationEffect;

public sealed record StartCreateWorldAutomationEffect()
    : ApplicationEffect;

public sealed record ShowPracticeWorldSelectorEffect()
    : ApplicationEffect;

public sealed record CancelCreateWorldAutomationEffect()
    : ApplicationEffect;

public sealed record CancelEnterWorldAutomationEffect()
    : ApplicationEffect;

public sealed record ResetUiScalePatchStateEffect()
    : ApplicationEffect;

public sealed record ApplySettingsToShellEffect(AppSettings PreviousSettings, int SplitCount)
    : ApplicationEffect;

public sealed record RefreshTimerOverlaySettingsEffect()
    : ApplicationEffect;

public sealed record RefreshRuntimeUiEffect()
    : ApplicationEffect;

public sealed record ResetRaceProgressReportsEffect()
    : ApplicationEffect;

public sealed record QueueRaceProgressReportsEffect(bool RunStarted, bool RunCompleted)
    : ApplicationEffect;

public sealed record RecordRunStatisticsEffect(IReadOnlyList<SplitStatusSnapshot> Statuses, string RouteId = "", RunHistoryRoute? Route = null)
    : ApplicationEffect;

public sealed record FinalizePersonalBestEffect(PersonalBestFinalizationPlan Plan)
    : ApplicationEffect;

public sealed class ApplicationController
{
    private readonly RunLifecycleController runLifecycle = new();
    private readonly ISettingsSnapshotFactory settingsSnapshots;
    private readonly Dictionary<long, PendingPersonalBestCommit> pendingPersonalBestCommits = [];
    private AppSettings baseSettings;
    private SettingsRouteOverridePackage? activeRouteOverride;
    private long minimumAcceptedRuntimeCommandSequence;
    private long minimumMenuSequence;
    private RaceSystemState raceState = new();

    public ApplicationController(
        AppSettings settings,
        ISettingsSnapshotFactory settingsSnapshots)
    {
        this.settingsSnapshots = settingsSnapshots;
        baseSettings = settingsSnapshots.CreateSnapshot(settings);
        SettingsNormalizer.Normalize(baseSettings);
        Settings = settingsSnapshots.CreateSnapshot(baseSettings);
        Definitions = SplitCatalog.Build(Settings);
        ViewState = ApplicationViewState.FromDefinitions(Settings, Definitions);
    }

    public AppSettings BaseSettings => baseSettings;

    public AppSettings Settings { get; private set; }

    public IReadOnlyList<SplitDefinition> Definitions { get; private set; }

    public ApplicationViewState ViewState { get; private set; }

    public long MinimumAcceptedRuntimeCommandSequence => minimumAcceptedRuntimeCommandSequence;

    public SystemState SystemState => new(raceState);

    public void AcceptRuntimeCommandSequence(long sequence, RuntimeCommandKind kind)
    {
        // Only a reset or replacement invalidates snapshots of a run already in the FIFO.
        if (kind is RuntimeCommandKind.SetDefinitions or RuntimeCommandKind.Reset)
            minimumAcceptedRuntimeCommandSequence = Math.Max(minimumAcceptedRuntimeCommandSequence, sequence);
        if (kind is RuntimeCommandKind.ClearPendingMenuActions or RuntimeCommandKind.QueueMenuAction)
            minimumMenuSequence = Math.Max(minimumMenuSequence, sequence);
    }

    public ApplicationUpdate HandleSystemEvent(SystemEvent systemEvent)
    {
        return systemEvent switch
        {
            ControlCommandSystemEvent control => HandleCommand(control.Command),
            RuntimeWatcherSystemEvent runtime => HandleWatcherNotification(runtime.Notification),
            RacePackageSystemEvent racePackage => HandleRacePackageEvent(racePackage),
            RaceProgressSystemEvent raceProgress => HandleRaceProgressEvent(raceProgress),
            RaceRosterSystemEvent raceRoster => HandleRaceRosterEvent(raceRoster),
            RaceModeSystemEvent raceMode => HandleRaceModeEvent(raceMode),
            RaceTimePenaltySystemEvent racePenalty => HandleRaceTimePenaltyEvent(racePenalty),
            PersonalBestFinalizationSystemEvent finalization => HandlePersonalBestFinalization(finalization.Result),
            RunStatisticsResultSystemEvent archive => runLifecycle.ArchiveResult(archive),
            SettingsSavedSystemEvent saved => HandleSettingsSaved(saved),
            _ => throw new NotSupportedException($"Unsupported system event {systemEvent.GetType().Name}.")
        };
    }

    private ApplicationUpdate HandleRacePackageEvent(RacePackageSystemEvent racePackage)
    {
        bool enteredRoom = racePackage.IsInRoom && !raceState.IsInRoom;
        raceState = new RaceSystemState(
            racePackage.IsInRoom,
            racePackage.IsInRoom ? racePackage.RoomCode : string.Empty,
            racePackage.IsInRoom ? racePackage.PackageRevision : string.Empty,
            raceState.IsModeEnabled);
        return new ApplicationUpdate(
            enteredRoom ? CreateRaceRoomEntryEffects() : [],
            [DisplayInvalidation.For(DisplayRefreshLevel.RoutePackage, DisplayInvalidationTarget.All)]);
    }

    private ApplicationUpdate HandleRaceProgressEvent(RaceProgressSystemEvent raceProgress)
    {
        if (!raceState.IsInRoom ||
            !string.Equals(raceState.RoomCode, raceProgress.RoomCode, StringComparison.OrdinalIgnoreCase))
        {
            return ApplicationUpdate.Empty;
        }

        return new ApplicationUpdate(
            [],
            [DisplayInvalidation.For(DisplayRefreshLevel.SplitProgress, DisplayInvalidationTarget.RaceLeaderboard)]);
    }

    private ApplicationUpdate HandleRaceRosterEvent(RaceRosterSystemEvent raceRoster)
    {
        bool enteredRoom = raceRoster.IsInRoom && !raceState.IsInRoom;
        raceState = raceRoster.IsInRoom
            ? raceState with { IsInRoom = true, RoomCode = raceRoster.RoomCode }
            : raceState with { IsInRoom = false, RoomCode = string.Empty, PackageRevision = string.Empty };
        return new ApplicationUpdate(
            enteredRoom ? CreateRaceRoomEntryEffects() : [],
            [DisplayInvalidation.For(DisplayRefreshLevel.RuntimeFacts, DisplayInvalidationTarget.RaceLeaderboard)]);
    }

    private ApplicationUpdate HandleRaceModeEvent(RaceModeSystemEvent raceMode)
    {
        bool enteredMode = raceMode.Enabled && !raceState.IsModeEnabled;
        List<ApplicationEffect> effects = [];
        if (enteredMode)
        {
            effects.AddRange(CreateRaceRoomEntryEffects());
            if (!raceState.IsInRoom && ViewState.TimerPhase != SplitTimerPhase.NotStarted)
                AddResetEffects(effects, recordStats: true, playResetSound: false);
        }
        raceState = raceState with { IsModeEnabled = raceMode.Enabled };
        return new ApplicationUpdate(
            effects,
            [DisplayInvalidation.For(DisplayRefreshLevel.RuntimeFacts, DisplayInvalidationTarget.All)]);
    }

    private ApplicationUpdate HandleRaceTimePenaltyEvent(RaceTimePenaltySystemEvent racePenalty)
    {
        if (!raceState.IsModeEnabled ||
            !raceState.IsInRoom ||
            racePenalty.Penalty < TimeSpan.Zero ||
            (racePenalty.Penalty == TimeSpan.Zero && racePenalty.Confirmation is null))
        {
            return ApplicationUpdate.Empty;
        }

        return new ApplicationUpdate(
            [new SubmitRuntimeCommandEffect(RuntimeCommand.AddElapsedPenalty(racePenalty.Penalty) with
                { PenaltyConfirmation = racePenalty.Confirmation })],
            []);
    }

    private ApplicationUpdate HandleSettingsSaved(SettingsSavedSystemEvent acknowledgement)
    {
        AppSettings saved = acknowledgement.Settings;
        if (acknowledgement.Kind != SettingsCommitKind.PersistOnly)
        {
            // The effect executor acknowledges synchronously on the owner thread.
            // Until then the running route and all of its completion state remain intact.
            AppSettings next = settingsSnapshots.CreateSnapshot(saved);
            foreach (RoutePreset route in next.Route.Presets)
            {
                if (route.Data is not { } data) continue;
                string revision = RouteComparisonService.Fingerprint(data);
                if (revision == data.LoadedFingerprint && data.HasBaseline) continue;
                data.LoadedFingerprint = revision;
                data.CaptureBaseline();
            }
            var effects = new List<ApplicationEffect>();
            if (acknowledgement.Kind == SettingsCommitKind.Apply)
            {
                bool reset = CommitSettings(next, effects);
                return new ApplicationUpdate(effects, [DisplayInvalidation.For(
                    reset ? DisplayRefreshLevel.FullRebuild : DisplayRefreshLevel.DisplaySettings, DisplayInvalidationTarget.All)]);
            }
            AppSettings previous = Settings;
            baseSettings = next;
            Settings = CreateEffectiveSettings(next);
            ViewState = ViewState.WithSettings(Settings);
            bool raceOnly = acknowledgement.Kind == SettingsCommitKind.RacePreferences;
            effects.Add(raceOnly ? new RefreshTimerOverlaySettingsEffect() : new ApplySettingsToShellEffect(previous, Definitions.Count));
            return new ApplicationUpdate(effects, [DisplayInvalidation.For(DisplayRefreshLevel.DisplaySettings,
                raceOnly ? DisplayInvalidationTarget.RaceLeaderboard | DisplayInvalidationTarget.TimerOverlay : DisplayInvalidationTarget.All)]);
        }
        AppSettings updated = settingsSnapshots.CreateSnapshot(baseSettings);
        bool changed = false;
        foreach (RoutePreset persisted in saved.Route.Presets)
        {
            RoutePreset? current = updated.Route.Presets.FirstOrDefault(route => route.Id == persisted.Id);
            if (current?.Data is not { } data || persisted.Data is not { } savedData) continue;
            string fingerprint = RouteComparisonService.Fingerprint(savedData);
            if (RouteComparisonService.Fingerprint(data) != fingerprint ||
                (data.LoadedFingerprint == fingerprint && data.HasBaseline)) continue;
            data.LoadedFingerprint = fingerprint;
            data.CaptureBaseline();
            changed = true;
        }
        if (!changed) return ApplicationUpdate.Empty;
        baseSettings = updated;
        Settings = CreateEffectiveSettings(baseSettings);
        ViewState = ViewState.WithSettings(Settings);
        return ApplicationUpdate.Empty;
    }

    private ApplicationUpdate HandlePersonalBestFinalization(PersonalBestFinalizationResult result)
    {
        if (!pendingPersonalBestCommits.Remove(result.PlanId, out PendingPersonalBestCommit? pending))
        {
            return ApplicationUpdate.Empty;
        }

        if (!result.Approved)
        {
            return ApplicationUpdate.Empty;
        }

        if (result.Failures.Count > 0)
        {
            var failureEffects = new List<ApplicationEffect>();
            AddPersistenceFailureEffects(failureEffects, result.Failures);
            return new ApplicationUpdate(failureEffects, []);
        }

        if (result.LatestData is { } latestData)
        {
            AppSettings updated = settingsSnapshots.CreateSnapshot(baseSettings);
            RoutePreset? route = updated.Route.Presets.FirstOrDefault(route => route.Id == pending.Plan.RouteId);
            if (route is null) return ApplicationUpdate.Empty;
            route.Data = latestData.Clone();
            RouteComparisonService.Reconcile(route);
            if (updated.Route.ActiveRouteId == route.Id)
                RouteComparisonService.Apply(updated, route.Data);
            baseSettings = updated;
            Settings = CreateEffectiveSettings(baseSettings);
            ViewState = ViewState.WithSettings(Settings);
            return new ApplicationUpdate([CreateSaveSettingsEffect(baseSettings)],
                [DisplayInvalidation.For(DisplayRefreshLevel.SplitProgress, DisplayInvalidationTarget.All)]);
        }

        AppSettings nextBaseSettings = settingsSnapshots.CreateSnapshot(pending.TargetBaseSettings);
        if (!RunFinalizer.TryApplySuccessfulPlan(
                nextBaseSettings,
                pending.Plan,
                result,
                out IReadOnlyList<OperationResult> failures))
        {
            var failureEffects = new List<ApplicationEffect>();
            AddPersistenceFailureEffects(failureEffects, failures);
            return new ApplicationUpdate(failureEffects, []);
        }

        if (!ReferenceEquals(baseSettings, pending.TargetBaseSettings))
        {
            return new ApplicationUpdate(
                [
                    new ShowPersistenceFailureEffect(OperationResult.Failure(
                        "Personal best snapshots were saved, but settings changed before they could be applied."))
                ],
                []);
        }

        baseSettings = nextBaseSettings;
        Settings = CreateEffectiveSettings(baseSettings);
        ViewState = ViewState.WithSettings(Settings);
        return new ApplicationUpdate(
            [CreateSaveSettingsEffect(baseSettings)],
            [DisplayInvalidation.For(DisplayRefreshLevel.SplitProgress, DisplayInvalidationTarget.All)]);
    }

    private ApplicationUpdate HandleCommand(AppCommand command)
    {
        if (!RaceInteractionPolicy.Allows(command, raceState.IsModeEnabled, raceState.IsInRoom))
        {
            return ApplicationUpdate.Empty;
        }

        var effects = new List<ApplicationEffect>();
        var invalidations = new List<DisplayInvalidation>();

        switch (command)
        {
            case TogglePauseCommand:
                if (ViewState.TimerPhase != SplitTimerPhase.NotStarted)
                {
                    effects.Add(new SubmitRuntimeCommandEffect(RuntimeCommand.TogglePause()));
                }
                break;
            case ResetRunCommand reset:
                AddResetEffects(effects, reset.RecordStats, reset.PlayResetSound);
                invalidations.Add(DisplayInvalidation.For(DisplayRefreshLevel.RunReset, DisplayInvalidationTarget.All));
                break;
            case ToggleMouseClickThroughCommand:
                effects.Add(new ToggleMouseClickThroughEffect());
                invalidations.Add(DisplayInvalidation.For(DisplayRefreshLevel.DisplaySettings, DisplayInvalidationTarget.All));
                break;
            case ToggleCheatsCommand:
                AppSettings toggle = settingsSnapshots.CreateSnapshot(baseSettings);
                toggle.Automation.AutoCreate.EnableSeedFiltering = !toggle.Automation.AutoCreate.EnableSeedFiltering;
                effects.Add(new SaveSettingsEffect(toggle, SettingsCommitKind.SeedFiltering));
                break;
            case QueueMenuActionCommand queueMenuAction:
                effects.Add(new SubmitRuntimeCommandEffect(
                    RuntimeCommand.QueueMenuAction(queueMenuAction.Action, queueMenuAction.RequestedAtUtc)));
                break;
            case CancelCreateWorldCommand:
                effects.Add(new CancelCreateWorldAutomationEffect());
                break;
            case CancelEnterWorldCommand:
                effects.Add(new CancelEnterWorldAutomationEffect());
                break;
            case EditPracticeSplitTimeCommand editSplitTime:
                effects.Add(new SubmitRuntimeCommandEffect(
                    RuntimeCommand.SetPracticeSplitTime(editSplitTime.SplitIndex, editSplitTime.Time)));
                break;
            case EditPracticeTotalTimeCommand editTotalTime:
                effects.Add(new SubmitRuntimeCommandEffect(RuntimeCommand.SetPracticeTotalTime(editTotalTime.Time)));
                break;
            case CompleteNextSplitManuallyCommand:
                effects.Add(new SubmitRuntimeCommandEffect(RuntimeCommand.CompleteNextSplitManually()));
                break;
            case ApplySettingsCommand applySettings:
                effects.Add(new SaveSettingsEffect(PrepareSettings(applySettings.Settings), SettingsCommitKind.Apply));
                break;
            case ApplyTemporarySettingsCommand applySettings:
                bool resetTemporaryRun = CommitSettings(PrepareSettings(applySettings.Settings), effects);
                invalidations.Add(DisplayInvalidation.For(resetTemporaryRun ? DisplayRefreshLevel.RoutePackage : DisplayRefreshLevel.DisplaySettings, DisplayInvalidationTarget.All));
                break;
            case UpdateRaceSettingsCommand updateRaceSettings:
                AppSettings preferences = settingsSnapshots.CreateSnapshot(baseSettings);
                preferences.Race = AppSettingsCloner.CloneRaceSettings(updateRaceSettings.Settings);
                SettingsNormalizer.Normalize(preferences);
                effects.Add(new SaveSettingsEffect(preferences, SettingsCommitKind.RacePreferences));
                break;
            case ApplyRouteOverrideCommand applyOverride:
                ApplyRouteOverride(applyOverride.Package, effects);
                invalidations.Add(DisplayInvalidation.For(DisplayRefreshLevel.RoutePackage, DisplayInvalidationTarget.All));
                invalidations.Add(DisplayInvalidation.For(DisplayRefreshLevel.RunReset, DisplayInvalidationTarget.All));
                break;
            case ClearRouteOverrideCommand:
                ClearRouteOverride(effects);
                invalidations.Add(DisplayInvalidation.For(DisplayRefreshLevel.RoutePackage, DisplayInvalidationTarget.All));
                invalidations.Add(DisplayInvalidation.For(DisplayRefreshLevel.RunReset, DisplayInvalidationTarget.All));
                break;
            default:
                throw new NotSupportedException($"Unsupported application command {command.GetType().Name}.");
        }

        return new ApplicationUpdate(effects, invalidations);
    }

    private ApplicationUpdate HandleWatcherNotification(WatcherPollNotification notification)
    {
        if (notification.RuntimeCommandSequence < minimumAcceptedRuntimeCommandSequence)
        {
            return ApplicationUpdate.Empty;
        }

        var previous = ViewState.RuntimeSnapshot;
        ViewState = ApplicationViewState.FromRuntimeSnapshot(Settings, notification.RuntimeSnapshot, Definitions);
        minimumAcceptedRuntimeCommandSequence = Math.Max(
            minimumAcceptedRuntimeCommandSequence,
            notification.RuntimeCommandSequence);

        var events = notification.RuntimeCommandSequence < minimumMenuSequence
            ? notification.RunEvents.Where(e => e.Kind != RunEventKind.MenuActionRequested).ToArray()
            : notification.RunEvents;
        IReadOnlyList<ApplicationEffect> effects = RunEventProcessor.Process(
            events,
            Settings,
            ViewState,
            runLifecycle,
            ResolveMenuActionEffects,
            raceState.IsModeEnabled || raceState.IsInRoom,
            raceState.IsInRoom && HasNewConditionProgress(previous, notification.RuntimeSnapshot));
        IReadOnlyList<DisplayInvalidation> invalidations = ResolveRuntimeInvalidations(events);
        return new ApplicationUpdate(effects, invalidations);
    }

    private static bool HasNewConditionProgress(RuntimeRunSnapshot previous, RuntimeRunSnapshot next)
    {
        if (ReferenceEquals(previous, next) || next.TimerPhase != SplitTimerPhase.Running) return false;
        for (int index = 0; index < next.Statuses.Count; index++)
        {
            var status = next.Statuses[index];
            if (status.IsSkipped || status.IsCompleted || status.FactCompletionTimes is not { Count: > 0 } times)
                continue;
            if (index >= previous.Statuses.Count || previous.Statuses[index].Definition.Id != status.Definition.Id ||
                times.Count > (previous.Statuses[index].FactCompletionTimes?.Count ?? 0)) return true;
        }
        return false;
    }

    private static IReadOnlyList<DisplayInvalidation> ResolveRuntimeInvalidations(IReadOnlyList<RunEvent> events)
    {
        if (events.Count == 0)
        {
            return
            [
                DisplayInvalidation.For(
                    DisplayRefreshLevel.RuntimeFacts,
                    DisplayInvalidationTarget.SplitOverlay | DisplayInvalidationTarget.TimerOverlay)
            ];
        }

        var invalidations = new List<DisplayInvalidation>();
        if (events.Any(static item => item.Kind == RunEventKind.SplitCompleted ||
                item.Kind == RunEventKind.PracticeSplitTimeEdited ||
                item.Kind == RunEventKind.PracticeTotalTimeEdited ||
                item.Kind == RunEventKind.RunCompleted))
        {
            invalidations.Add(DisplayInvalidation.For(DisplayRefreshLevel.SplitProgress, DisplayInvalidationTarget.All));
        }

        if (events.Any(static item => item.Kind == RunEventKind.RunStarted ||
                item.Kind == RunEventKind.PauseChanged ||
                item.Kind == RunEventKind.MenuActionRequested))
        {
            invalidations.Add(DisplayInvalidation.For(
                DisplayRefreshLevel.RuntimeFacts,
                DisplayInvalidationTarget.SplitOverlay | DisplayInvalidationTarget.TimerOverlay));
        }

        return invalidations.Count == 0
            ? [DisplayInvalidation.For(DisplayRefreshLevel.RuntimeFacts, DisplayInvalidationTarget.SplitOverlay | DisplayInvalidationTarget.TimerOverlay)]
            : invalidations;
    }

    private void AddResetEffects(List<ApplicationEffect> effects, bool recordStats, bool playResetSound)
    {
        RunFinalizationRequest finalization = runLifecycle.Reset(
            Settings,
            baseSettings,
            ViewState.DisplayStatuses,
            recordStats,
            isRace: raceState.IsModeEnabled || raceState.IsInRoom);
        AddRunStatisticsEffect(effects, finalization);
        AddPersonalBestEffect(effects, finalization, baseSettings);
        ViewState = ApplicationViewState.FromDefinitions(Settings, Definitions);

        effects.Add(new ClearOverlayAnimationEffect());
        effects.Add(new RefreshTimerOverlaySettingsEffect());
        if (playResetSound)
        {
            effects.Add(new StopAllSoundsEffect());
            effects.Add(new PlaySoundEffect(Settings.Overlay.Sounds.Reset));
        }

        effects.Add(new SubmitRuntimeCommandEffect(RuntimeCommand.Reset()));
        effects.Add(new ResetRaceProgressReportsEffect());
        effects.Add(new RefreshRuntimeUiEffect());
    }

    private void AddStartCreateWorldEffects(List<ApplicationEffect> effects)
    {
        AddResetEffects(effects, recordStats: true, playResetSound: true);
        effects.Add(new StartCreateWorldAutomationEffect());
    }

    private void AddStartPracticeWorldEffects(List<ApplicationEffect> effects)
    {
        AddResetEffects(effects, recordStats: true, playResetSound: true);
        effects.Add(new ShowPracticeWorldSelectorEffect());
    }

    private IReadOnlyList<ApplicationEffect> ResolveMenuActionEffects(MenuActionKind action)
    {
        if (!RaceInteractionPolicy.Allows(action, raceState.IsModeEnabled))
        {
            return [];
        }

        var effects = new List<ApplicationEffect>();
        switch (action)
        {
            case MenuActionKind.Reset:
                AddResetEffects(effects, recordStats: true, playResetSound: true);
                break;
            case MenuActionKind.CreateWorld:
                AddStartCreateWorldEffects(effects);
                break;
            case MenuActionKind.PracticeWorld:
                AddStartPracticeWorldEffects(effects);
                break;
        }

        return effects;
    }

    private static IReadOnlyList<ApplicationEffect> CreateRaceRoomEntryEffects()
    {
        return
        [
            new CancelCreateWorldAutomationEffect(),
            new CancelEnterWorldAutomationEffect(),
            new SubmitRuntimeCommandEffect(RuntimeCommand.ClearPendingMenuActions())
        ];
    }

    private AppSettings PrepareSettings(AppSettings appliedSettings)
    {
        AppSettings nextBaseSettings = settingsSnapshots.CreateSnapshot(appliedSettings);
        SettingsNormalizer.Normalize(nextBaseSettings);
        RouteComparisonService.RefreshUneditedData(baseSettings, nextBaseSettings);
        return nextBaseSettings;
    }

    private bool CommitSettings(AppSettings nextBaseSettings, List<ApplicationEffect> effects)
    {
        AppSettings previousSettings = settingsSnapshots.CreateSnapshot(Settings);
        if (!SettingsChangePolicy.RequiresRunReset(baseSettings, nextBaseSettings))
        {
            baseSettings = nextBaseSettings;
            Settings = CreateEffectiveSettings(baseSettings);
            Definitions = SplitCatalog.Build(Settings);
            ViewState = ViewState.WithSettings(Settings);
            effects.Add(new ClearOverlayAnimationEffect());
            effects.Add(new RefreshTimerOverlaySettingsEffect());
            if (previousSettings.Advanced.EnableTerrariaUiScalePatch != Settings.Advanced.EnableTerrariaUiScalePatch)
                effects.Add(new ResetUiScalePatchStateEffect());
            effects.Add(new ApplySettingsToShellEffect(previousSettings, Definitions.Count));
            return false;
        }
        RunFinalizationRequest finalization = runLifecycle.Reset(
            Settings,
            baseSettings,
            ViewState.DisplayStatuses,
            recordStats: true,
            isRace: raceState.IsModeEnabled || raceState.IsInRoom);
        AddRunStatisticsEffect(effects, finalization);
        baseSettings = nextBaseSettings;
        Settings = CreateEffectiveSettings(baseSettings);
        Definitions = SplitCatalog.Build(Settings);
        ViewState = ApplicationViewState.FromDefinitions(Settings, Definitions);

        AddPersonalBestEffect(effects, finalization, baseSettings);
        effects.Add(new ClearOverlayAnimationEffect());
        effects.Add(new RefreshTimerOverlaySettingsEffect());
        effects.Add(new SubmitRuntimeCommandEffect(RuntimeCommand.Reset()));
        effects.Add(new SubmitRuntimeCommandEffect(RuntimeCommand.SetDefinitions(Definitions)));
        effects.Add(new ResetUiScalePatchStateEffect());
        effects.Add(new ResetRaceProgressReportsEffect());
        effects.Add(new ApplySettingsToShellEffect(previousSettings, Definitions.Count));
        return true;
    }

    private void ApplyRouteOverride(
        SettingsRouteOverridePackage package,
        List<ApplicationEffect> effects)
    {
        activeRouteOverride = SettingsRouteOverrideService.Clone(package);
        RebuildEffectiveSettings(effects, resetRaceProgress: true);
    }

    private void ClearRouteOverride(List<ApplicationEffect> effects)
    {
        if (activeRouteOverride is null)
        {
            return;
        }

        activeRouteOverride = null;
        RebuildEffectiveSettings(effects, resetRaceProgress: false);
    }

    private void RebuildEffectiveSettings(List<ApplicationEffect> effects, bool resetRaceProgress)
    {
        AppSettings previousSettings = settingsSnapshots.CreateSnapshot(Settings);
        RunFinalizationRequest finalization = runLifecycle.Reset(
            Settings,
            baseSettings,
            ViewState.DisplayStatuses,
            recordStats: true,
            isRace: raceState.IsModeEnabled || raceState.IsInRoom);
        AddRunStatisticsEffect(effects, finalization);
        AddPersonalBestEffect(effects, finalization, baseSettings);
        Settings = CreateEffectiveSettings(baseSettings);
        Definitions = SplitCatalog.Build(Settings);
        ViewState = ApplicationViewState.FromDefinitions(Settings, Definitions);

        effects.Add(new ClearOverlayAnimationEffect());
        effects.Add(new RefreshTimerOverlaySettingsEffect());
        effects.Add(new SubmitRuntimeCommandEffect(RuntimeCommand.Reset()));
        effects.Add(new SubmitRuntimeCommandEffect(RuntimeCommand.SetDefinitions(Definitions)));
        effects.Add(new ResetUiScalePatchStateEffect());
        if (resetRaceProgress)
        {
            effects.Add(new ResetRaceProgressReportsEffect());
        }

        effects.Add(new ApplySettingsToShellEffect(previousSettings, Definitions.Count));
    }

    private AppSettings CreateEffectiveSettings(AppSettings sourceBaseSettings)
    {
        AppSettings normalizedBase = settingsSnapshots.CreateSnapshot(sourceBaseSettings);
        SettingsNormalizer.Normalize(normalizedBase);
        return activeRouteOverride is null
            ? normalizedBase
            : SettingsRouteOverrideService.Apply(normalizedBase, activeRouteOverride, settingsSnapshots);
    }

    private ApplicationEffect CreateSaveSettingsEffect(AppSettings settings)
    {
        return new SaveSettingsEffect(settingsSnapshots.CreateSnapshot(settings));
    }

    private void AddRunStatisticsEffect(
        List<ApplicationEffect> effects,
        RunFinalizationRequest finalization)
    {
        effects.AddRange(runLifecycle.FailedArchives);
        if (finalization.Statistics.Count > 0)
        {
            effects.Add(new RecordRunStatisticsEffect(finalization.Statistics, finalization.RouteId, finalization.HistoryRoute));
        }
    }

    private void AddPersonalBestEffect(
        List<ApplicationEffect> effects,
        RunFinalizationRequest finalization,
        AppSettings targetBaseSettings)
    {
        if (finalization.PersonalBestPlan is not PersonalBestFinalizationPlan plan)
        {
            return;
        }

        pendingPersonalBestCommits[plan.PlanId] = new PendingPersonalBestCommit(plan, targetBaseSettings);
        effects.Add(new FinalizePersonalBestEffect(plan));
    }

    private static void AddPersistenceFailureEffects(
        List<ApplicationEffect> effects,
        IReadOnlyList<OperationResult> failures)
    {
        foreach (OperationResult failure in failures)
        {
            effects.Add(new ShowPersistenceFailureEffect(failure));
        }
    }

    private sealed record PendingPersonalBestCommit(
        PersonalBestFinalizationPlan Plan,
        AppSettings TargetBaseSettings);
}

internal static class RunEventProcessor
{
    public static IReadOnlyList<ApplicationEffect> Process(
        IReadOnlyList<RunEvent> events,
        AppSettings settings,
        ApplicationViewState viewState,
        RunLifecycleController runLifecycle,
        Func<MenuActionKind, IReadOnlyList<ApplicationEffect>> resolveMenuActionEffects,
        bool isRace = false,
        bool queueRaceProgress = false)
    {
        if (events.Count == 0 && !queueRaceProgress)
        {
            return [];
        }

        var effects = new List<ApplicationEffect>();
        bool raceRunStarted = false;
        bool raceRunCompleted = false;
        foreach (RunEvent runEvent in events)
        {
            switch (runEvent.Kind)
            {
                case RunEventKind.PauseChanged:
                    if (runEvent.CurrentPhase == SplitTimerPhase.Paused)
                    {
                        effects.Add(new PlaySoundEffect(settings.Overlay.Sounds.Pause));
                    }
                    else if (runEvent.CurrentPhase == SplitTimerPhase.Running)
                    {
                        effects.Add(new PlaySoundEffect(settings.Overlay.Sounds.Resume));
                    }
                    break;
                case RunEventKind.MenuActionRequested:
                    if (runEvent.MenuAction is MenuActionKind menuAction)
                    {
                        effects.AddRange(resolveMenuActionEffects(menuAction));
                    }
                    break;
                case RunEventKind.RunStarted:
                    runLifecycle.MarkRunStarted(settings, isRace);
                    queueRaceProgress = true;
                    raceRunStarted = true;
                    effects.Add(new PlaySoundEffect(settings.Overlay.Sounds.EnterWorld));
                    break;
                case RunEventKind.SplitCompleted:
                    effects.Add(new TrackSegmentBestDeltaHighlightEffect(runEvent.SplitIndex));
                    if (!IsAttachedSplit(viewState, runEvent.SplitIndex))
                    {
                        effects.Add(settings.Overlay.ShowSplitCompletionAnimation
                            ? new StartSplitCompletionAnimationEffect(runEvent.SplitIndex)
                            : new ClearSplitCompletionAnimationEffect());
                    }

                    effects.Add(new PlaySoundEffect(
                        SoundFeedbackService.GetSplitSoundPath(settings, viewState.DisplayStatuses, runEvent.SplitIndex)));
                    queueRaceProgress = true;
                    break;
                case RunEventKind.RunCompleted:
                    var archive = runLifecycle.CaptureRunStatisticsOnce(settings, viewState.DisplayStatuses,
                        isRace || settings.Route.ActiveRouteId == "race");
                    if (archive is not null) effects.Add(archive);
                    queueRaceProgress = true;
                    raceRunCompleted = true;
                    break;
                case RunEventKind.PracticeSplitTimeEdited:
                    effects.Add(new TrackSegmentBestDeltaHighlightEffect(runEvent.SplitIndex));
                    break;
                case RunEventKind.PracticeTotalTimeEdited:
                    effects.Add(new RefreshRuntimeUiEffect());
                    break;
            }
        }

        if (queueRaceProgress)
        {
            effects.Add(new QueueRaceProgressReportsEffect(raceRunStarted, raceRunCompleted));
        }

        return effects;
    }

    private static bool IsAttachedSplit(ApplicationViewState viewState, int splitIndex)
    {
        return splitIndex >= 0 &&
            splitIndex < viewState.DisplayStatuses.Count &&
            viewState.DisplayStatuses[splitIndex].Definition.IsAttached;
    }
}
