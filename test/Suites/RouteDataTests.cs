using TerrariaSplit.UI.Wpf.Settings;
using TerrariaSplit.UI.Wpf.Windows;
using TerrariaSplit.Client;

namespace TerrariaSplit.Tests;

internal static class RouteDataTests
{
    public static IEnumerable<TestCase> All()
    {
        yield return TestCase.Sync("entering Race archives the solo run once and updates its original PBs", TestSuite.Flow, SoloToRace);
        yield return TestCase.Sync("editing multi-target routes retires stale totals without losing unrelated times", TestSuite.Flow, ReplaceConditions);
        yield return TestCase.Sync("route data switches reference and PB selections independently of profiles and shared split ids", TestSuite.Flow, StorageJourney);
        yield return TestCase.Sync("route data editing preserves valid cumulatives and clears only invalid keys and changed segment boundaries", TestSuite.Flow, CleanupJourney);
        yield return TestCase.Sync("route data survives disabling a split and recovering another route's damaged selection", TestSuite.Flow, DisableAndRecoverJourney);
        yield return TestCase.Sync("route data migration copies legacy files into each route without changing the originals", TestSuite.Flow, MigrationJourney);
        yield return TestCase.Sync("route data hot settings preserve running and paused progress while timing changes finalize the original route", TestSuite.Flow, HotSettingsJourney);
        yield return TestCase.Sync("route data PB finalization writes the original route after another route becomes active", TestSuite.Flow, FinalizationJourney);
        yield return TestCase.Sync("declining a PB update keeps both bests and still archives the run", TestSuite.Flow, DeclinePersonalBestJourney);
        yield return TestCase.Sync("route data race completion reset and exit cannot archive histories or update ordinary PBs", TestSuite.Flow, RaceJourney);
        yield return TestCase.Sync("route data stale settings merge reference edits without overwriting a newly finalized PB", TestSuite.Flow, StaleDraftJourney);
        yield return TestCase.Async("route data settings switch shared row ids without leaking old controls or losing drafts", TestSuite.Windows, EditorJourney);
        yield return TestCase.Sync("route data histories retain original values when route cleanup removes a split", TestSuite.Flow, HistoryJourney);
        yield return TestCase.Sync("route data PB file switches leave the active run target fixed until the next run", TestSuite.Flow, DeferredTargetJourney);
        yield return TestCase.Sync("route data successful save acknowledges the baseline of a newly created route", TestSuite.Flow, SaveAcknowledgementJourney);
        yield return TestCase.Sync("failed route saves preserve the live run until a successful retry", TestSuite.Flow, FailedSaveJourney);
        yield return TestCase.Sync("repeated settings applies preserve concurrent edits and allow explicit reversions", TestSuite.Flow, RepeatedApplyJourney);
        yield return TestCase.Sync("route data profile switch cancellation restores the selected profile without applying a new route", TestSuite.Flow, ProfileConfirmationJourney);
        yield return TestCase.Sync("route data imported identities start empty and a missing selection cannot discard existing files", TestSuite.Flow, ImportSafetyJourney);
        yield return TestCase.Async("route data statistics browse all routes and switch reference PB and rows without changing active settings", TestSuite.Windows, StatisticsHistoryJourney);
        yield return TestCase.Sync("route data histories archive independent route and reference snapshots", TestSuite.Flow, HistorySnapshotJourney);
        yield return TestCase.Async("route context menu switches route-owned data with run confirmation and keeps the current profile", TestSuite.Windows, RouteContextMenuJourney);
    }

    private static AppSettings Settings()
    {
        AppSettings settings = AppSettingsDefaults.Create();
        SplitCondition[] conditions = settings.Route.SplitRoute.Take(3).Select(entry => entry.Condition.Clone()).ToArray();
        settings.Route.SplitRoute = new[] { "first", "middle", "last" }.Select((id, index) => new SplitRouteEntry
        {
            Id = id, DisplayName = id, Condition = conditions[index]
        }).ToList();
        settings.Comparison.ReferenceSplitSets = [new ReferenceSplitSet { Name = "Target" }];
        settings.Comparison.ActiveReferenceSplitSet = "Target";
        settings.Comparison.PersonalBestTimeSets = [];
        settings.Comparison.PersonalBestSegmentSets = [];
        settings.Comparison.PersonalBestTimes.Clear();
        settings.Comparison.PersonalBestSegmentTimes.Clear();
        settings.Comparison.AutoUpdatePersonalBestData = true;
        settings.Comparison.AskBeforeUpdatingPersonalBestData = false;
        SettingsNormalizer.Normalize(settings);
        RouteComparisonService.Capture(settings);
        return settings;
    }

    private static string Key(AppSettings settings, string id) => SplitConditionDataRows.Build(settings).Single(row => row.SplitId == id).Key;

    private static void Fill(AppSettings settings, int step)
    {
        int index = 0;
        ReferenceSplitSet reference = ReferenceSplitSetService.GetActiveReferenceSet(settings);
        foreach (SplitConditionDataRow row in SplitConditionDataRows.Build(settings))
        {
            index++;
            settings.Comparison.PersonalBestTimes[row.Key] = TimeText.FormatRecord(TimeSpan.FromSeconds(index * step));
            settings.Comparison.PersonalBestSegmentTimes[row.SplitId] = TimeText.FormatRecord(TimeSpan.FromSeconds(step));
            reference.Splits[row.Key] = TimeText.FormatRecord(TimeSpan.FromSeconds(index * step + 2));
        }
        RouteComparisonService.Capture(settings);
    }

    private static void Select(AppSettings settings, string name)
    {
        RouteComparisonService.Capture(settings);
        Check.True(RoutePresetService.Select(settings.Route, name));
        RouteComparisonService.Select(settings);
    }

    private static void AddOther(AppSettings settings)
    {
        List<SplitRouteEntry> entries = AppSettingsCloner.CloneRouteEntries(settings.Route.SplitRoute);
        RouteComparisonService.Capture(settings);
        Check.True(RoutePresetService.Add(settings.Route, "Other"));
        settings.Route.SplitRoute = entries;
        RouteComparisonService.Select(settings);
    }

    private static void StorageJourney()
    {
        using var directory = new TestDirectory("route-data-storage");
        var paths = new AppContextRuntimeDataPaths(directory.Path);
        var repository = new AppSettingsRepository(paths);
        AppSettings settings = Settings();
        Fill(settings, 10);
        string firstId = settings.Route.ActiveRouteId;
        Check.True(repository.Save(settings).Succeeded);
        AddOther(settings);
        Check.True(string.IsNullOrEmpty(settings.Comparison.PersonalBestTimes[Key(settings, "first")]));
        Fill(settings, 100);
        settings.Comparison.UsePersonalBestAsReferenceTime = true;
        Check.True(repository.Save(settings).Succeeded);
        AppSettings? parsed = SettingsSerializer.ReadSettingsWithEmbeddedDefaults(repository.SettingsPath, "test profile", out bool fallback);
        Check.False(fallback);
        Check.Equal("Other", parsed!.Route.ActiveRouteName);
        AppSettings loaded = repository.Load();
        Check.Equal("Other", loaded.Route.ActiveRouteName);
        Check.Equal("1:40.00", loaded.Comparison.PersonalBestTimes[Key(loaded, "first")]);
        Select(loaded, "Default");
        Check.Equal(firstId, loaded.Route.ActiveRouteId);
        Check.Equal("0:10.00", loaded.Comparison.PersonalBestTimes[Key(loaded, "first")]);
        Check.False(loaded.Comparison.UsePersonalBestAsReferenceTime);
        Check.True(repository.Save(loaded).Succeeded);
        AppSettings secondProfile = new AppSettingsRepository(paths).Load("second.json");
        Check.Equal(firstId, secondProfile.Route.ActiveRouteId);
        Check.Equal("0:10.00", secondProfile.Comparison.PersonalBestTimes[Key(secondProfile, "first")]);
        Check.True(File.Exists(Path.Combine(paths.DataDirectory, "route-data", firstId, "selection.json")));
    }

    private static void DisableAndRecoverJourney()
    {
        using var directory = new TestDirectory("route-recovery");
        var paths = new AppContextRuntimeDataPaths(directory.Path);
        var repo = new AppSettingsRepository(paths);
        var settings = Settings();
        Fill(settings, 10);
        string key = Key(settings, "middle");
        string selection = Path.Combine(paths.DataDirectory, "route-data", settings.Route.ActiveRouteId, "selection.json");
        Check.True(repo.Save(settings).Succeeded);
        settings.Route.SplitRoute[1].Enabled = false;
        Check.True(repo.Save(settings).Succeeded);
        settings = repo.Load();
        Check.False(SplitConditionDataRows.BuildKeys(settings).Contains(key));
        AddOther(settings);
        Check.True(repo.Save(settings).Succeeded);
        File.WriteAllText(selection, "{broken");
        settings = repo.Load();
        Check.Equal("Other", settings.Route.ActiveRouteName);
        Check.Equal("{broken", File.ReadAllText(selection + ".bak"));
        Select(settings, "Default");
        settings.Route.SplitRoute[1].Enabled = true;
        Check.True(repo.Save(settings).Succeeded);
        settings = repo.Load();
        Check.Equal("0:22.00", ReferenceSplitSetService.GetActiveReferenceSet(settings).Splits[key]);
        Check.Equal("0:20.00", settings.Comparison.PersonalBestTimes[key]);
        Check.Equal("0:10.00", settings.Comparison.PersonalBestSegmentTimes["middle"]);
        settings.Route.SplitRoute[1].Enabled = false;
        Check.True(repo.Save(settings).Succeeded);
        settings = repo.Load();
        var middle = settings.Route.SplitRoute[1];
        settings.Route.SplitRoute.RemoveAt(1);
        settings.Route.SplitRoute.Add(middle);
        Check.True(repo.Save(settings).Succeeded);
        settings = repo.Load();
        settings.Route.SplitRoute[^1].Enabled = true;
        Check.True(repo.Save(settings).Succeeded);
        settings = repo.Load();
        Check.True(string.IsNullOrEmpty(settings.Comparison.PersonalBestSegmentTimes["middle"]));
        Check.Equal("0:10.00", settings.Comparison.PersonalBestSegmentTimes["first"]);
    }

    private static void CleanupJourney()
    {
        AppSettings settings = Settings();
        Fill(settings, 10);
        string first = Key(settings, "first"), middle = Key(settings, "middle"), last = Key(settings, "last");
        settings.Route.SplitRoute.RemoveAt(1);
        settings.Comparison.PersonalBestTimes["missing"] = "0:01.00";
        RouteComparisonService.Capture(settings);
        Check.Equal("0:10.00", settings.Comparison.PersonalBestTimes[first]);
        Check.Equal("0:30.00", settings.Comparison.PersonalBestTimes[last]);
        Check.False(settings.Comparison.PersonalBestTimes.ContainsKey(middle));
        Check.False(settings.Comparison.PersonalBestTimes.ContainsKey("missing"));
        Check.Equal("0:10.00", settings.Comparison.PersonalBestSegmentTimes["first"]);
        Check.True(string.IsNullOrEmpty(settings.Comparison.PersonalBestSegmentTimes["last"]));
        ReferenceSplitSet reference = ReferenceSplitSetService.GetActiveReferenceSet(settings);
        reference.Splits[last] = "0:05.00";
        settings.Comparison.PersonalBestTimes[first] = "invalid";
        RouteComparisonService.Capture(settings);
        Check.True(string.IsNullOrEmpty(settings.Comparison.PersonalBestTimes[first]));
        Check.True(string.IsNullOrEmpty(ReferenceSplitSetService.GetActiveReferenceSet(settings).Splits[last]));
        Check.Equal("0:30.00", settings.Comparison.PersonalBestTimes[last]);
    }

    private static void MigrationJourney()
    {
        using var directory = new TestDirectory("route-data-migration");
        var paths = new AppContextRuntimeDataPaths(directory.Path);
        var legacy = new SplitTimeSetRepository(paths);
        AppSettings original = Settings();
        Fill(original, 10);
        Check.True(legacy.SaveReferenceSets(original.Comparison.ReferenceSplitSets).Succeeded);
        Check.True(legacy.SavePersonalBestTimeSets(original.Comparison.PersonalBestTimeSets).Succeeded);
        Check.True(legacy.SavePersonalBestSegmentSets(original.Comparison.PersonalBestSegmentSets).Succeeded);
        foreach (string name in new[] { "Default", "Other" })
            Check.True(JsonFileStore.TryWrite(Path.Combine(paths.RoutesDirectory, name + ".json"),
                new RoutePreset { Name = name, SplitRoute = AppSettingsCloner.CloneRouteEntries(original.Route.SplitRoute) }, "test route").Succeeded);
        original.Route.ActiveRouteId = string.Empty;
        Check.True(JsonFileStore.TryWrite(Path.Combine(paths.SettingsDirectory, "settings.json"),
            new SettingsDocument(AppSettingsPersistenceProjection.Create(original)), "legacy test profile").Succeeded);
        string oldFile = Directory.GetFiles(paths.PersonalBestTimesDirectory).Single();
        string before = File.ReadAllText(oldFile);
        var repository = new AppSettingsRepository(paths);
        AppSettings migrated = repository.Load();
        Check.Equal("Target", migrated.Comparison.ActiveReferenceSplitSet);
        string firstId = migrated.Route.ActiveRouteId;
        Check.Equal("0:10.00", migrated.Comparison.PersonalBestTimes[Key(migrated, "first")]);
        Select(migrated, "Other");
        Check.False(firstId == migrated.Route.ActiveRouteId);
        Check.Equal("0:10.00", migrated.Comparison.PersonalBestTimes[Key(migrated, "first")]);
        Fill(migrated, 20);
        Check.True(repository.Save(migrated).Succeeded);
        Select(migrated, "Default");
        Check.Equal("0:10.00", migrated.Comparison.PersonalBestTimes[Key(migrated, "first")]);
        Check.Equal(before, File.ReadAllText(oldFile));
    }

    private static ApplicationUpdate Publish(ApplicationController controller, SplitTimerPhase phase, bool complete = false, bool started = false, bool completed = false)
    {
        SplitStatusSnapshot[] statuses = controller.Definitions.Select((definition, index) => new SplitStatusSnapshot(
            definition, index == 0 || complete ? TimeSpan.FromSeconds((index + 1) * 10) : null, false, [])).ToArray();
        var runtime = new RuntimeRunSnapshot(new SplitTimerState(phase, TimeSpan.FromSeconds(35), 0), statuses, complete ? 3 : 1, 0, 1);
        var world = new TerrariaWatchSnapshot(true, 1, true, false, CoreAndRunTests.Facts(), TerrariaWorldGenerationState.Unknown, false, "In world");
        var events = new List<RunEvent>();
        if (started) events.Add(new RunEvent(RunEventKind.RunStarted));
        if (completed) events.Add(new RunEvent(RunEventKind.RunCompleted));
        return controller.HandleSystemEvent(new RuntimeWatcherSystemEvent(new WatcherPollNotification(world, world,
            TerrariaSplit.Application.Diagnostics.TerrariaWatcherDiagnosticsDefaults.Empty, runtime,
            events, controller.MinimumAcceptedRuntimeCommandSequence, 0, null)));
    }

    private static void SoloToRace()
    {
        foreach (bool finished in new[] { false, true })
        {
            using var directory = new TestDirectory("solo-race");
            var paths = new AppContextRuntimeDataPaths(directory.Path);
            var repository = new AppSettingsRepository(paths);
            var sets = new SplitTimeSetRepository(paths);
            Check.True(repository.Save(Settings()).Succeeded);
            var controller = new ApplicationController(repository.Load(), new SettingsSnapshotFactory());
            var run = Publish(controller, finished ? SplitTimerPhase.Paused : SplitTimerPhase.Running,
                complete: finished, started: true, completed: finished);
            var mode = controller.HandleSystemEvent(new RaceModeSystemEvent(true));
            var persistence = new RunFinalizationPersistence(new RunStatsRepository(sets), sets, _ => true);
            var archive = run.Effects.Concat(mode.Effects).OfType<RecordRunStatisticsEffect>().Single();
            Check.True(persistence.RecordStatistics(archive.Statuses, archive.RouteId, archive.Route).Succeeded);
            var pb = mode.Effects.OfType<FinalizePersonalBestEffect>().Single();
            Check.Equal(0, persistence.FinalizePersonalBest(pb.Plan).Failures.Count);
            Check.Equal(SplitTimerPhase.NotStarted, controller.ViewState.TimerPhase);
            var saved = repository.Load();
            Check.Equal(1, sets.ForRoute(saved.Route.ActiveRouteId).LoadRunHistories().Count);
            Check.Equal("0:10.00", saved.Comparison.PersonalBestSegmentTimes["first"]);
            Check.Equal(finished ? "0:30.00" : "", saved.Comparison.PersonalBestTimes[Key(saved, "last")]);
        }
    }

    private static void ReplaceConditions()
    {
        using var directory = new TestDirectory("replace-targets");
        var repository = new AppSettingsRepository(new AppContextRuntimeDataPaths(directory.Path));
        var settings = Settings();
        var first = settings.Route.SplitRoute[0];
        first.Condition = SplitCondition.All([SplitCondition.Fact("boss:skeletron:defeated"),
            SplitCondition.Fact("boss:wall-of-flesh:defeated")]);
        RouteComparisonService.Capture(settings);
        Fill(settings, 10);
        settings.Comparison.PersonalBestTimes[first.Id] = "0:20.00";
        ReferenceSplitSetService.GetActiveReferenceSet(settings).Splits[first.Id] = "0:22.00";
        Check.True(repository.Save(settings).Succeeded);
        var draft = repository.Load();
        first = draft.Route.SplitRoute[0];
        first.Condition.Children.Reverse();
        first.DisplayName = "Edited";
        RouteComparisonService.Capture(draft);
        Check.Equal("0:20.00", draft.Comparison.PersonalBestTimes[first.Id]);
        first.Condition = SplitCondition.All([SplitCondition.Fact("boss:plantera:defeated"),
            SplitCondition.Fact("boss:golem:defeated")]);
        Check.True(repository.Save(draft).Succeeded);
        var loaded = repository.Load();
        Check.False(SplitConditionDataRows.TryGetSplitTime(loaded, loaded.Comparison.PersonalBestTimes, first.Id, out _));
        Check.False(ReferenceSplitSetService.TryGetReferenceSplit(loaded, SplitCatalog.Build(loaded)[0], out _));
        Check.Equal("", loaded.Comparison.PersonalBestSegmentTimes[first.Id]);
        Check.Equal("", loaded.Comparison.PersonalBestSegmentTimes["middle"]);
        Check.Equal("0:10.00", loaded.Comparison.PersonalBestSegmentTimes["last"]);
    }

    private static void HotSettingsJourney()
    {
        foreach (SplitTimerPhase phase in new[] { SplitTimerPhase.Running, SplitTimerPhase.Paused })
        {
            AppSettings settings = Settings();
            var controller = new ApplicationController(settings, new SettingsSnapshotFactory());
            Publish(controller, phase, started: true);
            SplitTimerState before = controller.ViewState.TimerState;
            AppSettings changed = AppSettingsCloner.Clone(controller.BaseSettings);
            changed.General.AlwaysOnTop = !changed.General.AlwaysOnTop;
            changed.Route.VisibleGroupCountLimit++;
            changed.Route.SplitRoute[0].DisplayName = "Renamed";
            changed.Automation.AutoCreate.WorldSize = AutoCreateWorldSize.Large;
            ApplicationUpdate update = Commit(controller, changed);
            Check.Equal(before, controller.ViewState.TimerState);
            Check.Equal(TimeSpan.FromSeconds(10), controller.ViewState.DisplayStatuses[0].Time);
            Check.Equal("Renamed", controller.ViewState.DisplayStatuses[0].Definition.DisplayName);
            Check.False(update.Effects.OfType<SubmitRuntimeCommandEffect>().Any());
            Check.False(update.Effects.OfType<RecordRunStatisticsEffect>().Any());
            changed = AppSettingsCloner.Clone(controller.BaseSettings);
            changed.Route.SplitRoute[0].Condition = SplitCondition.Fact("event:other");
            update = Commit(controller, changed);
            Check.True(update.Effects.OfType<SubmitRuntimeCommandEffect>().Any(effect => effect.Command.Kind == RuntimeCommandKind.Reset));
            Check.Equal(settings.Route.ActiveRouteId, update.Effects.OfType<RecordRunStatisticsEffect>().Single().RouteId);
        }
    }

    private static ApplicationUpdate Commit(ApplicationController controller, AppSettings changes)
    {
        var pending = controller.HandleSystemEvent(new ControlCommandSystemEvent(AppCommand.ApplySettings(changes)));
        return controller.HandleSystemEvent(pending.Effects.OfType<SaveSettingsEffect>().Single().Acknowledge());
    }

    private static void FailedSaveJourney()
    {
        using var directory = new TestDirectory("failed-route-save");
        var sets = new SplitTimeSetRepository(new AppContextRuntimeDataPaths(directory.Path));
        var persistence = new RunFinalizationPersistence(new RunStatsRepository(sets), sets,
            _ => throw new InvalidOperationException("A failed save must not prompt to update PB."));
        var controller = new ApplicationController(Settings(), new SettingsSnapshotFactory());
        Publish(controller, SplitTimerPhase.Running, started: true);
        var original = controller.BaseSettings;
        var timer = controller.ViewState.TimerState;
        var edit = AppSettingsCloner.Clone(original);
        edit.Route.SplitRoute[0].Condition = SplitCondition.Fact("event:changed");
        var pending = controller.HandleSystemEvent(new ControlCommandSystemEvent(AppCommand.ApplySettings(edit)));
        Check.True(pending.Effects.Single() is SaveSettingsEffect);
        var failure = OperationResult.Failure("Simulated write failure");
        var failures = new List<OperationResult>();
        var effects = new ClientEffectExecutor(_ => failure, persistence,
            _ => throw new InvalidOperationException("Unexpected runtime command."),
            _ => throw new InvalidOperationException("Unexpected presentation effect."));
        effects.Apply(pending.Effects, _ => throw new InvalidOperationException("Unexpected acknowledgement."), failures.Add);
        Check.Equal(failure, failures.Single());
        Check.True(ReferenceEquals(original, controller.BaseSettings));
        Check.Equal(timer, controller.ViewState.TimerState);
        Check.Equal(TimeSpan.FromSeconds(10), controller.ViewState.DisplayStatuses[0].Time);
        var retry = Commit(controller, edit);
        Check.Equal(original.Route.ActiveRouteId, retry.Effects.OfType<RecordRunStatisticsEffect>().Single().RouteId);
        var commands = retry.Effects.OfType<SubmitRuntimeCommandEffect>().Select(effect => effect.Command.Kind).ToArray();
        Check.Equal(1, commands.Count(kind => kind == RuntimeCommandKind.Reset));
        Check.Equal(RuntimeCommandKind.SetDefinitions, commands.Last());
    }

    private static void RepeatedApplyJourney()
    {
        var settings = Settings();
        settings.Automation.AutoCreate.EnableSeedFiltering = false;
        var session = new SettingsEditSession(settings);
        var draft = AppSettingsCloner.Clone(settings);
        draft.General.AlwaysOnTop = !settings.General.AlwaysOnTop;
        settings.Race.Nickname = "Edited in the race window";
        settings.Overlay.WindowPositionX = -80;
        settings.Overlay.WindowPositionY = 120;
        settings.Automation.AutoCreate.EnableSeedFiltering = true;
        var first = session.Prepare(draft, settings);
        Check.Equal(draft.General.AlwaysOnTop, first.General.AlwaysOnTop);
        Check.Equal(settings.Race.Nickname, first.Race.Nickname);
        Check.Equal(settings.Overlay.WindowPositionX, first.Overlay.WindowPositionX);
        Check.Equal(settings.Overlay.WindowPositionY, first.Overlay.WindowPositionY);
        Check.True(first.Automation.AutoCreate.EnableSeedFiltering);
        Check.False(draft.Automation.AutoCreate.EnableSeedFiltering);
        session.Accept(draft);

        draft.Automation.AutoCreate.EnableSeedFiltering = true;
        var second = session.Prepare(draft, first);
        session.Accept(draft);
        draft.Automation.AutoCreate.EnableSeedFiltering = false;
        Check.False(session.Prepare(draft, second).Automation.AutoCreate.EnableSeedFiltering);
        Check.True(second.Automation.AutoCreate.EnableSeedFiltering);
    }

    private static void DeclinePersonalBestJourney()
    {
        using var directory = new TestDirectory("route-data-decline-pb");
        var paths = new AppContextRuntimeDataPaths(directory.Path);
        var repository = new AppSettingsRepository(paths);
        var sets = new SplitTimeSetRepository(paths);
        var settings = Settings();
        Fill(settings, 20);
        settings.Comparison.AskBeforeUpdatingPersonalBestData = true;
        Check.True(repository.Save(settings).Succeeded);
        var controller = new ApplicationController(repository.Load(), new SettingsSnapshotFactory());
        Publish(controller, SplitTimerPhase.Paused, complete: true, started: true);
        var update = controller.HandleSystemEvent(new ControlCommandSystemEvent(AppCommand.ResetRun(true, false)));
        var archive = update.Effects.OfType<RecordRunStatisticsEffect>().Single();
        var plan = update.Effects.OfType<FinalizePersonalBestEffect>().Single().Plan;
        int decisions = 0;
        var storage = new RunFinalizationPersistence(new RunStatsRepository(sets), sets, prompt =>
        {
            Check.True(!string.IsNullOrWhiteSpace(prompt));
            decisions++;
            return false;
        });
        Check.True(storage.RecordStatistics(archive.Statuses, archive.RouteId, archive.Route).Succeeded);
        var result = storage.FinalizePersonalBest(plan);
        Check.False(result.Approved);
        Check.Equal(1, decisions);
        controller.HandleSystemEvent(new PersonalBestFinalizationSystemEvent(result));
        var saved = repository.Load();
        Check.Equal("1:00.00", saved.Comparison.PersonalBestTimes[Key(saved, "last")]);
        Check.Equal("0:20.00", saved.Comparison.PersonalBestSegmentTimes["last"]);
        Check.Equal("0:30.00", sets.ForRoute(archive.RouteId).LoadRunHistories().Single().Splits["last"]);
    }

    private static void FinalizationJourney()
    {
        using var directory = new TestDirectory("route-data-finalization");
        var paths = new AppContextRuntimeDataPaths(directory.Path);
        var repository = new AppSettingsRepository(paths);
        AppSettings settings = Settings();
        Fill(settings, 20);
        Check.True(repository.Save(settings).Succeeded);
        settings = repository.Load();
        string originalId = settings.Route.ActiveRouteId;
        var controller = new ApplicationController(settings, new SettingsSnapshotFactory());
        Publish(controller, SplitTimerPhase.Paused, complete: true, started: true);
        ApplicationUpdate reset = controller.HandleSystemEvent(new ControlCommandSystemEvent(AppCommand.ResetRun(recordStats: true, playResetSound: false)));
        PersonalBestFinalizationPlan plan = reset.Effects.OfType<FinalizePersonalBestEffect>().Single().Plan;
        Check.Equal(originalId, plan.RouteId);
        AppSettings other = AppSettingsCloner.Clone(controller.BaseSettings);
        AddOther(other);
        Fill(other, 100);
        Check.True(repository.Save(other).Succeeded);
        Commit(controller, other);
        var storage = new RunFinalizationPersistence(new RunStatsRepository(new SplitTimeSetRepository(paths)), new SplitTimeSetRepository(paths), _ => true);
        PersonalBestFinalizationResult result = storage.FinalizePersonalBest(plan);
        if (result.Failures.Count > 0) throw new InvalidOperationException(string.Join("; ", result.Failures.Select(failure => failure.Message + " " + failure.Exception)));
        Check.Equal(0, result.Failures.Count);
        controller.HandleSystemEvent(new PersonalBestFinalizationSystemEvent(result));
        Check.Equal(other.Route.ActiveRouteId, controller.BaseSettings.Route.ActiveRouteId);
        Check.Equal("1:40.00", controller.BaseSettings.Comparison.PersonalBestTimes[Key(other, "first")]);
        RouteComparisonData saved = new RouteDataRepository(new SplitTimeSetRepository(paths)).Load(originalId)!;
        Check.Equal("0:30.00", saved.Comparison.PersonalBestTimes[Key(settings, "last")]);
        Check.Equal("0:10.00", saved.Comparison.PersonalBestSegmentTimes["last"]);
    }

    private static void RaceJourney()
    {
        using var directory = new TestDirectory("route-data-race");
        var paths = new AppContextRuntimeDataPaths(directory.Path);
        AppSettings settings = Settings();
        var controller = new ApplicationController(settings, new SettingsSnapshotFactory());
        controller.HandleSystemEvent(new ControlCommandSystemEvent(AppCommand.ApplyRouteOverride(new SettingsRouteOverridePackage
        {
            Key = "room", SplitRoute = AppSettingsCloner.CloneRouteEntries(settings.Route.SplitRoute)
        })));
        AssertNoArchive(Publish(controller, SplitTimerPhase.Paused, complete: true, started: true, completed: true));
        AssertNoArchive(controller.HandleSystemEvent(new ControlCommandSystemEvent(AppCommand.ResetRun(true, false))));
        Publish(controller, SplitTimerPhase.Running, started: true);
        AssertNoArchive(controller.HandleSystemEvent(new ControlCommandSystemEvent(AppCommand.ClearRouteOverride())));
        var times = new SplitTimeSetRepository(paths);
        new RunStatsRepository(times).RecordRun(controller.ViewState.DisplayStatuses, "race");
        times.ForRoute("race").SaveLastRun(new() { ["first"] = "0:10.00" });
        Check.False(Directory.Exists(times.ForRoute("race").RouteDirectory));
        Check.Equal(0, times.ForRoute("race").LoadLastRunSets().Count);
        Check.Equal(0, times.ForRoute(settings.Route.ActiveRouteId).LoadLastRunSets().Count);
        Check.Equal(settings.Route.ActiveRouteId, controller.Settings.Route.ActiveRouteId);

        // Race mode also suppresses archival before a room route arrives and after leaving the room.
        controller.HandleSystemEvent(new RaceModeSystemEvent(true));
        AssertNoArchive(Publish(controller, SplitTimerPhase.Paused, complete: true, started: true, completed: true));
        controller.HandleSystemEvent(new RaceModeSystemEvent(false));
        AssertNoArchive(controller.HandleSystemEvent(new ControlCommandSystemEvent(AppCommand.ResetRun(true, false))));

        static void AssertNoArchive(ApplicationUpdate update)
        {
            Check.False(update.Effects.OfType<FinalizePersonalBestEffect>().Any());
            Check.False(update.Effects.OfType<RecordRunStatisticsEffect>().Any());
        }
    }

    private static void StaleDraftJourney()
    {
        using var directory = new TestDirectory("route-data-stale-draft");
        var paths = new AppContextRuntimeDataPaths(directory.Path);
        var repository = new AppSettingsRepository(paths);
        AppSettings settings = Settings();
        Fill(settings, 20);
        Check.True(repository.Save(settings).Succeeded);
        settings = repository.Load();
        var controller = new ApplicationController(settings, new SettingsSnapshotFactory());
        AppSettings draft = AppSettingsCloner.Clone(settings);
        ReferenceSplitSetService.GetActiveReferenceSet(draft).Splits[Key(draft, "first")] = "0:15.00";
        draft.General.AlwaysOnTop = !draft.General.AlwaysOnTop;
        Publish(controller, SplitTimerPhase.Paused, complete: true, started: true);
        ApplicationUpdate reset = controller.HandleSystemEvent(new ControlCommandSystemEvent(AppCommand.ResetRun(true, false)));
        PersonalBestFinalizationPlan plan = reset.Effects.OfType<FinalizePersonalBestEffect>().Single().Plan;
        var storage = new RunFinalizationPersistence(new RunStatsRepository(new SplitTimeSetRepository(paths)), new SplitTimeSetRepository(paths), _ => true);
        PersonalBestFinalizationResult result = storage.FinalizePersonalBest(plan);
        Check.Equal(0, result.Failures.Count);
        controller.HandleSystemEvent(new PersonalBestFinalizationSystemEvent(result));
        ApplicationUpdate applied = controller.HandleSystemEvent(new ControlCommandSystemEvent(AppCommand.ApplySettings(draft)));
        SaveSettingsEffect prepared = applied.Effects.OfType<SaveSettingsEffect>().Single();
        Check.True(repository.Save(prepared.Settings).Succeeded);
        controller.HandleSystemEvent(prepared.Acknowledge());
        Check.Equal("0:30.00", controller.BaseSettings.Comparison.PersonalBestTimes[Key(settings, "last")]);
        Check.Equal("0:15.00", ReferenceSplitSetService.GetActiveReferenceSet(controller.BaseSettings).Splits[Key(settings, "first")]);
        AppSettings reloaded = repository.Load();
        Check.Equal("0:30.00", reloaded.Comparison.PersonalBestTimes[Key(settings, "last")]);
    }

    private static Task EditorJourney(CancellationToken cancellationToken) => StaTestHost.RunAsync(() =>
    {
        AppSettings source = Settings();
        Fill(source, 10);
        AddOther(source);
        Fill(source, 100);
        source.Comparison.UsePersonalBestAsReferenceTime = true;
        Select(source, "Default");
        using var window = new SettingsWindow(source,
            messageBoxPresenter: (_, message, _, _, _) => throw new InvalidOperationException(message),
            applicationUpdateService: new FakeUpdateService(new Version(1, 0, 0, 0)));
        window.PageHost.Select(SettingsPageId.Data);
        var data = window.PageHost.GetOrCreatePage<WpfDataSettingsPage>(SettingsPageId.Data);
        string key = Key(source, "first");
        data.SplitTextBoxes[key].Text = "0:15.00";
        window.PageHost.Select(SettingsPageId.Splits);
        var routes = window.PageHost.GetOrCreatePage<WpfSplitSettingsPage>(SettingsPageId.Splits);
        routes.RoutePresetBoxForTests.SelectedItem = "Other";
        Check.True(data.UsePersonalBestAsReferenceTimeBox.IsChecked == true);
        Check.Equal("1:40.00", data.SplitTextBoxes[key].Text);
        Check.True(data.SplitTextBoxes[key].IsReadOnly);
        routes.RoutePresetBoxForTests.SelectedItem = "Default";
        Check.False(data.UsePersonalBestAsReferenceTimeBox.IsChecked == true);
        Check.Equal("0:15.00", data.SplitTextBoxes[key].Text);
        Check.False(data.SplitTextBoxes[key].IsReadOnly);
        Check.True(window.TryApplyForTests(out _));
        Check.Equal("0:15.00", ReferenceSplitSetService.GetActiveReferenceSet(window.Result).Splits[key]);
        Check.Equal("0:12.00", ReferenceSplitSetService.GetActiveReferenceSet(source).Splits[key]);
    }, cancellationToken);

    private static void HistoryJourney()
    {
        using var directory = new TestDirectory("route-data-history");
        var paths = new AppContextRuntimeDataPaths(directory.Path);
        AppSettings settings = Settings();
        Fill(settings, 10);
        var timeSets = new SplitTimeSetRepository(paths).ForRoute(settings.Route.ActiveRouteId);
        timeSets.SaveLastRun(new Dictionary<string, string> { ["first"] = "0:10.00", ["middle"] = "0:20.00", ["last"] = "0:30.00" });
        string path = Directory.GetFiles(timeSets.LastRunDirectory).Single();
        string original = File.ReadAllText(path);
        settings.Route.SplitRoute.RemoveAt(1);
        RouteComparisonService.Capture(settings);
        Check.Equal(original, File.ReadAllText(path));
        Check.Equal("0:20.00", timeSets.LoadLastRunSets().Single().Splits["middle"]);
        Check.Equal(0, new SplitTimeSetRepository(paths).ForRoute(Guid.NewGuid().ToString("N")).LoadLastRunSets().Count);
    }

    private static void DeferredTargetJourney()
    {
        using var directory = new TestDirectory("route-data-target");
        var paths = new AppContextRuntimeDataPaths(directory.Path);
        var repository = new AppSettingsRepository(paths);
        AppSettings settings = Settings();
        Fill(settings, 20);
        settings.Comparison.PersonalBestTimeSets.Add(new ReferenceSplitSet
        {
            Name = "Next run", Splits = SplitConditionDataRows.Build(settings).Select((row, index) => (row.Key, Value: TimeText.FormatRecord(TimeSpan.FromSeconds((index + 1) * 100))))
                .ToDictionary(pair => pair.Key, pair => pair.Value)
        });
        Check.True(repository.Save(settings).Succeeded);
        settings = repository.Load();
        string originalTarget = settings.Comparison.ActivePersonalBestTimeSet;
        var controller = new ApplicationController(settings, new SettingsSnapshotFactory());
        Publish(controller, SplitTimerPhase.Running, started: true);
        AppSettings next = AppSettingsCloner.Clone(controller.BaseSettings);
        next.Comparison.ActivePersonalBestTimeSet = "Next run";
        PersonalBestSetService.SyncPersonalBestTimesFromActiveSet(next);
        ApplicationUpdate applied = controller.HandleSystemEvent(new ControlCommandSystemEvent(AppCommand.ApplySettings(next)));
        Check.False(applied.Effects.OfType<SubmitRuntimeCommandEffect>().Any());
        SaveSettingsEffect save = applied.Effects.OfType<SaveSettingsEffect>().Single();
        Check.True(repository.Save(save.Settings).Succeeded);
        controller.HandleSystemEvent(save.Acknowledge());
        Publish(controller, SplitTimerPhase.Paused, complete: true);
        ApplicationUpdate reset = controller.HandleSystemEvent(new ControlCommandSystemEvent(AppCommand.ResetRun(true, false)));
        PersonalBestFinalizationPlan plan = reset.Effects.OfType<FinalizePersonalBestEffect>().Single().Plan;
        Check.Equal(originalTarget, plan.TargetTimeSet);
        var storage = new RunFinalizationPersistence(new RunStatsRepository(new SplitTimeSetRepository(paths)), new SplitTimeSetRepository(paths), _ => true);
        PersonalBestFinalizationResult result = storage.FinalizePersonalBest(plan);
        if (result.Failures.Count > 0) throw new InvalidOperationException(string.Join("; ", result.Failures.Select(failure => failure.Message + " " + failure.Exception)));
        Check.Equal(0, result.Failures.Count);
        Check.Equal("Next run", result.LatestData!.Comparison.ActivePersonalBestTimeSet);
        Check.Equal("5:00.00", result.LatestData.Comparison.PersonalBestTimes[Key(settings, "last")]);
        Check.Equal("0:30.00", result.TimeSnapshot!.Splits[Key(settings, "last")]);
    }

    private static void SaveAcknowledgementJourney()
    {
        using var directory = new TestDirectory("route-data-save-ack");
        var paths = new AppContextRuntimeDataPaths(directory.Path);
        var repository = new AppSettingsRepository(paths);
        AppSettings settings = Settings();
        Fill(settings, 20);
        var controller = new ApplicationController(settings, new SettingsSnapshotFactory());
        AppSettings edited = AppSettingsCloner.Clone(controller.BaseSettings);
        edited.General.AlwaysOnTop = !edited.General.AlwaysOnTop;
        ApplicationUpdate update = controller.HandleSystemEvent(new ControlCommandSystemEvent(AppCommand.ApplySettings(edited)));
        SaveSettingsEffect save = update.Effects.OfType<SaveSettingsEffect>().Single();
        Check.True(repository.Save(save.Settings).Succeeded);
        controller.HandleSystemEvent(save.Acknowledge());
        RouteComparisonData data = controller.BaseSettings.Route.Presets.Single().Data!;
        Check.Equal(RouteComparisonService.Fingerprint(data), data.LoadedFingerprint);
        Check.True(data.HasBaseline);
        Check.Equal(SplitTimerPhase.NotStarted, controller.ViewState.TimerPhase);
    }

    private static void ProfileConfirmationJourney()
    {
        using var directory = new TestDirectory("route-data-profile-confirmation");
        var paths = new AppContextRuntimeDataPaths(directory.Path);
        var repository = new AppSettingsRepository(paths);
        AppSettings settings = Settings();
        Check.True(repository.Save(settings).Succeeded);
        AppSettings current = repository.Load();
        var otherRepository = new AppSettingsRepository(paths);
        AppSettings visual = otherRepository.Load("visual.json");
        visual.General.AlwaysOnTop = !current.General.AlwaysOnTop;
        Check.True(otherRepository.Save(visual).Succeeded);
        AppSettings other = otherRepository.Load("other.json");
        AddOther(other);
        Check.True(otherRepository.Save(other).Succeeded);
        int applications = 0;
        using var shell = new TerrariaSplit.UI.SettingsShell(() => current, () => false, repository,
            new SettingsSnapshotFactory(), action => action(), value => { current = value; applications++; return true; },
            () => { }, () => { }, () => { }, () => false, () => System.Drawing.Rectangle.Empty, _ => { },
            next => !SettingsChangePolicy.RequiresRunReset(current, next));
        shell.SwitchSettingsFile("visual.json");
        Check.Equal(1, applications);
        Check.Equal("visual.json", repository.SettingsFileName);
        string routeId = current.Route.ActiveRouteId;
        shell.SwitchSettingsFile("other.json");
        Check.Equal(1, applications);
        Check.Equal("visual.json", repository.SettingsFileName);
        Check.Equal(routeId, current.Route.ActiveRouteId);
    }

    private static void ImportSafetyJourney()
    {
        using var directory = new TestDirectory("route-data-import-safety");
        var paths = new AppContextRuntimeDataPaths(directory.Path);
        var times = new SplitTimeSetRepository(paths);
        AppSettings settings = Settings();
        Fill(settings, 10);
        Check.True(times.SavePersonalBestTimeSets(settings.Comparison.PersonalBestTimeSets).Succeeded);
        var repository = new AppSettingsRepository(paths);
        Check.True(repository.Save(settings).Succeeded);
        AppSettings loaded = repository.Load();
        Fill(loaded, 20);
        Check.True(repository.Save(loaded).Succeeded);
        var imported = new RoutePreset
        {
            Id = Guid.NewGuid().ToString("N"), Name = "Imported",
            SplitRoute = AppSettingsCloner.CloneRouteEntries(loaded.Route.SplitRoute)
        };
        Check.True(JsonFileStore.TryWrite(Path.Combine(paths.RoutesDirectory, "Imported.json"), imported, "imported test route").Succeeded);
        loaded = repository.Load();
        Check.True(string.IsNullOrEmpty(loaded.Route.Presets.Single(route => route.Id == imported.Id).Data!
            .Comparison.PersonalBestTimes[Key(loaded, "first")]));
        string selection = Path.Combine(times.ForRoute(loaded.Route.ActiveRouteId).RouteDirectory!, "selection.json");
        File.Delete(selection);
        loaded = repository.Load();
        Check.Equal("0:20.00", loaded.Comparison.PersonalBestTimes[Key(loaded, "first")]);
        Check.True(File.Exists(selection));
        Check.Equal("0:10.00", times.LoadPersonalBestTimeSets().Single().Splits[Key(loaded, "first")]);
    }

    private static Task StatisticsHistoryJourney(CancellationToken cancellationToken) => StaTestHost.RunAsync(() =>
    {
        using var directory = new TestDirectory("route-data-statistics-history");
        var paths = new AppContextRuntimeDataPaths(directory.Path);
        var repository = new AppSettingsRepository(paths);
        var histories = new SplitTimeSetRepository(paths);
        AppSettings source = Settings();
        Fill(source, 10);
        string firstId = source.Route.ActiveRouteId;
        var alternate = new ReferenceSplitSet { Name = "Alternate" };
        foreach (SplitConditionDataRow row in SplitConditionDataRows.Build(source)) alternate.Splits[row.Key] = "0:40.00";
        source.Comparison.ReferenceSplitSets.Add(alternate);
        var firstRun = new RunHistoryRecord
        {
            Name = "same run", Splits = new() { ["first"] = "0:01.00", ["middle"] = "0:02.00", ["last"] = "0:03.00" },
            Route = RunHistorySnapshot.Capture(source)
        };
        AddOther(source);
        Fill(source, 100);
        source.Route.SplitRoute.Add(new SplitRouteEntry
        {
            Id = "other-final", DisplayName = "Other final", Condition = source.Route.SplitRoute[^1].Condition.Clone()
        });
        SettingsNormalizer.Normalize(source);
        source.Comparison.PersonalBestTimes[Key(source, "other-final")] = "6:40.00";
        source.Comparison.PersonalBestSegmentTimes["other-final"] = "1:40.00";
        source.Comparison.UsePersonalBestAsReferenceTime = true;
        RouteComparisonService.Capture(source);
        string otherId = source.Route.ActiveRouteId;
        var secondRun = new RunHistoryRecord
        {
            Name = "same run", Splits = new() { ["first"] = "0:10.00", ["middle"] = "0:20.00", ["last"] = "0:30.00", ["other-final"] = "0:40.00" },
            Route = RunHistorySnapshot.Capture(source)
        };
        Select(source, "Default");
        Check.True(repository.Save(source).Succeeded);
        foreach ((string id, RunHistoryRecord run) in new[] { (firstId, firstRun), (otherId, secondRun) })
        {
            string path = Path.Combine(histories.ForRoute(id).LastRunDirectory, "same.json");
            Check.True(JsonFileStore.TryWrite(path, run, "test run").Succeeded);
        }
        SplitRouteEntry raceEntry = new() { Id = "race-only", DisplayName = "Race only", Condition = source.Route.SplitRoute[0].Condition.Clone() };
        string raceKey = SplitConditionDataRows.BuildKeys([raceEntry]).Single();
        var oldRaceRun = new RunHistoryRecord
        {
            Name = "old race", Splits = new() { ["race-only"] = "0:15.00" },
            Route = new RunHistoryRoute("race", "Race", [raceEntry], new ReferenceSplitSet { Name = "Room target", Splits = new() { [raceKey] = "0:17.00" } })
        };
        string oldRacePath = Path.Combine(histories.ForRoute("race").LastRunDirectory, "old.json");
        Check.True(JsonFileStore.TryWrite(oldRacePath, oldRaceRun, "legacy race history").Succeeded);
        Check.True(JsonFileStore.TryWrite(Path.Combine(histories.LastRunDirectory, "old-race.json"), oldRaceRun, "legacy race history").Succeeded);

        string selectionPath = Path.Combine(histories.ForRoute(firstId).RouteDirectory!, "selection.json");
        string before = File.ReadAllText(selectionPath);
        var window = new StatisticsWindow(source, histories);
        var selected = (System.Windows.Controls.ComboBox)window.FindName("SelectedRunComboBox");
        var references = (System.Windows.Controls.ComboBox)window.FindName("ReferenceRunComboBox");
        var toggle = (System.Windows.Controls.CheckBox)window.FindName("ShowComparisonToggle");
        var choices = selected.Items.Cast<TerrariaSplit.Statistics.HistoricalRun>().ToArray();
        Check.Equal(2, choices.Length);
        Check.False(choices.Any(choice => choice.RouteId == "race"));
        Check.Equal(2, choices.Count(choice => choice.Name == "same run"));
        Check.True(choices.Single(choice => choice.RouteId == firstId).ToString().Contains("Default"));
        Check.True(choices.Single(choice => choice.RouteId == otherId).ToString().Contains("Other"));
        selected.SelectedItem = choices.Single(choice => choice.RouteId == firstId);
        Check.Equal("Target", references.SelectedItem as string);
        Check.Equal("0:32.00", window.ReferenceTotalDisplayText);
        Check.Equal("0:03.00", window.SelectedTotalDisplayText);
        Check.Equal("0:30.00", window.PersonalBestDisplayText);
        Check.Equal(3, window.RowCount);
        references.SelectedItem = "Alternate";
        Check.Equal("0:40.00", window.ReferenceTotalDisplayText);
        selected.SelectedItem = choices.Single(choice => choice.RouteId == otherId);
        Check.Equal("PB", references.SelectedItem as string);
        Check.False(references.IsEnabled);
        Check.Equal("6:40.00", window.ReferenceTotalDisplayText);
        Check.Equal("0:40.00", window.SelectedTotalDisplayText);
        Check.Equal(4, window.RowCount);
        toggle.IsChecked = true;
        Check.Equal("-6:00.00", window.ReferenceTotalDeltaDisplayText);
        selected.SelectedItem = choices.Single(choice => choice.RouteId == firstId);
        Check.True(references.IsEnabled);
        Check.Equal("Alternate", references.SelectedItem as string);
        Check.Equal(3, window.RowCount);
        window.Close();
        Check.True(File.Exists(oldRacePath));
        Check.Equal(firstId, source.Route.ActiveRouteId);
        Check.Equal("Target", source.Comparison.ActiveReferenceSplitSet);
        Check.False(source.Comparison.UsePersonalBestAsReferenceTime);
        Check.Equal("0:30.00", source.Comparison.PersonalBestTimes[Key(source, "last")]);
        Check.Equal(before, File.ReadAllText(selectionPath));
    }, cancellationToken);

    private static void HistorySnapshotJourney()
    {
        using var directory = new TestDirectory("route-data-history-snapshot");
        var paths = new AppContextRuntimeDataPaths(directory.Path);
        var histories = new SplitTimeSetRepository(paths);
        AppSettings source = Settings();
        Fill(source, 10);
        var controller = new ApplicationController(source, new SettingsSnapshotFactory());
        Publish(controller, SplitTimerPhase.Paused, complete: true, started: true);
        RecordRunStatisticsEffect effect = controller.HandleSystemEvent(new ControlCommandSystemEvent(AppCommand.ResetRun(true, false)))
            .Effects.OfType<RecordRunStatisticsEffect>().Single();
        Check.True(effect.Route is not null);
        string oldName = effect.Route!.Entries[0].DisplayName;
        source.Route.SplitRoute[0].DisplayName = "Changed later";
        new RunStatsRepository(histories).RecordRun(effect.Statuses, effect.RouteId, effect.Route);
        RunHistoryRecord saved = histories.ForRoute(effect.RouteId).LoadRunHistories().Single();
        Check.Equal(source.Route.ActiveRouteId, saved.Route!.Id);
        Check.Equal(oldName, saved.Route.Entries[0].DisplayName);
        Check.Equal("Target", saved.Route.Reference!.Name);
        Check.Equal("0:30.00", saved.Splits["last"]);
        Check.Equal("0:30.00", histories.ForRoute(effect.RouteId).LoadLastRunSets().Single().Splits["last"]);
    }

    private static Task RouteContextMenuJourney(CancellationToken token) => StaTestHost.RunAsync(() =>
    {
        using var directory = new TestDirectory("route-context-menu");
        var paths = new AppContextRuntimeDataPaths(directory.Path);
        var repository = new AppSettingsRepository(paths);
        AppSettings source = Settings();
        source.General.Language = "English";
        source.General.AlwaysOnTop = false;
        Fill(source, 10);
        string firstId = source.Route.ActiveRouteId;
        AddOther(source);
        Fill(source, 100);
        string otherId = source.Route.ActiveRouteId;
        source.Route.Presets.Single(route => route.Id == otherId).Name = "Other & practice";
        source.Route.ActiveRouteName = "Other & practice";
        Check.True(RoutePresetService.Add(source.Route, "Empty"));
        RouteComparisonService.Select(source);
        string emptyId = source.Route.ActiveRouteId;
        Select(source, "Default");
        Check.True(repository.Save(source).Succeeded);
        source = repository.Load();
        string profilePath = repository.SettingsPath;
        var controller = new ApplicationController(source, new SettingsSnapshotFactory());
        Publish(controller, SplitTimerPhase.Paused, started: true);
        bool allow = false;
        int applications = 0, confirmations = 0;
        ApplicationUpdate? applied = null;
        using var shell = new SettingsShell(() => controller.BaseSettings, () => false, repository,
            new SettingsSnapshotFactory(), action => action(), next =>
            {
                applications++;
                applied = controller.HandleSystemEvent(new ControlCommandSystemEvent(AppCommand.ApplySettings(next)));
                SaveSettingsEffect save = applied.Effects.OfType<SaveSettingsEffect>().Single();
                Check.True(repository.Save(save.Settings).Succeeded);
                applied = controller.HandleSystemEvent(save.Acknowledge());
                return true;
            }, () => { }, () => { }, () => { }, () => false, () => System.Drawing.Rectangle.Empty, _ => { },
            _ => { confirmations++; return allow; });
        using var menu = new ContextMenuStrip();
        var builder = new MainFormContextMenuBuilder(repository);
        void Rebuild() => builder.Rebuild(menu, controller.BaseSettings, true, shell.CanSwitchSettingsFile, shell.CanSwitchRoute,
            true, () => { }, () => { }, shell.Open, () => { }, shell.SwitchSettingsFile, shell.SwitchRoute, () => { });
        Rebuild();
        var routes = Check.Is<ToolStripMenuItem>(menu.Items[MainFormContextMenuBuilder.RouteMenuItemName]);
        Check.Equal("Switch route", routes.Text);
        Check.Equal(3, routes.DropDownItems.Count);
        Check.True(Check.Is<ToolStripMenuItem>(routes.DropDownItems[0]).Checked);
        Check.False(routes.DropDownItems[0].Enabled);
        var other = routes.DropDownItems.OfType<ToolStripMenuItem>().Single(item => item.Text == "Other && practice");
        other.PerformClick();
        Check.Equal(1, confirmations);
        Check.Equal(0, applications);
        Check.Equal(firstId, controller.BaseSettings.Route.ActiveRouteId);
        Check.Equal(SplitTimerPhase.Paused, controller.ViewState.TimerPhase);
        Check.Equal(TimeSpan.FromSeconds(35), controller.ViewState.TimerState.ElapsedBeforePause);
        allow = true;
        other.PerformClick();
        Check.Equal(1, applications);
        Check.Equal(otherId, controller.BaseSettings.Route.ActiveRouteId);
        Check.Equal("5:00.00", controller.BaseSettings.Comparison.PersonalBestTimes[Key(source, "last")]);
        Check.Equal("5:02.00", ReferenceSplitSetService.GetActiveReferenceSet(controller.BaseSettings).Splits[Key(source, "last")]);
        Check.Equal("1:40.00", controller.BaseSettings.Comparison.PersonalBestSegmentTimes["last"]);
        Check.False(controller.BaseSettings.General.AlwaysOnTop);
        Check.Equal(SplitTimerPhase.NotStarted, controller.ViewState.TimerPhase);
        Check.Equal(firstId, applied!.Effects.OfType<RecordRunStatisticsEffect>().Single().RouteId);
        Check.Equal(profilePath, repository.SettingsPath);
        Check.Equal(otherId, repository.Load().Route.ActiveRouteId);
        shell.SwitchRoute(otherId);
        shell.SwitchRoute("missing");
        Check.Equal(2, confirmations);
        Check.Equal(1, applications);
        Rebuild();
        routes = Check.Is<ToolStripMenuItem>(menu.Items[MainFormContextMenuBuilder.RouteMenuItemName]);
        Check.True(routes.DropDownItems.OfType<ToolStripMenuItem>().Single(item => item.Text == "Other && practice").Checked);
        shell.SwitchRoute(emptyId);
        Check.Equal(0, controller.Definitions.Count);
        Check.Equal(emptyId, controller.BaseSettings.Route.ActiveRouteId);
        shell.SwitchRoute(firstId);
        Check.Equal("0:30.00", controller.BaseSettings.Comparison.PersonalBestTimes[Key(source, "last")]);
        Check.Equal("0:32.00", ReferenceSplitSetService.GetActiveReferenceSet(controller.BaseSettings).Splits[Key(source, "last")]);
    }, token);

    private sealed class FakeUpdateService(Version version) : IApplicationUpdateService
    {
        public Version CurrentVersion { get; } = version;
        public Task<ApplicationUpdateCheckResult> CheckAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<PreparedApplicationUpdate> PrepareAsync(ApplicationUpdateRelease release, IProgress<ApplicationUpdateProgress>? progress, CancellationToken cancellationToken) => throw new NotSupportedException();
        public void Dispose() { }
    }
}
