using TerrariaSplit.Application;

namespace TerrariaSplit.Storage;

public sealed class RouteDataRepository
{
    private readonly SplitTimeSetRepository splitTimeSets;
    private readonly Dictionary<Guid, string> savedRevisions = new();

    public RouteDataRepository(SplitTimeSetRepository? splitTimeSets = null)
    {
        this.splitTimeSets = splitTimeSets ?? new SplitTimeSetRepository();
    }

    internal bool LoadInto(AppSettings settings, ComparisonSettings? legacySelection = null, bool preview = false)
    {
        bool imported = false;
        foreach (RoutePreset route in settings.Route.Presets)
        {
            RouteComparisonData? data = Load(route.Id, preview);
            if (data is null)
            {
                imported = true;
                bool legacyRoute = string.IsNullOrEmpty(route.LoadedFingerprint) || route.LoadedFingerprint.StartsWith(':');
                data = legacyRoute ? ImportLegacy(legacySelection ?? settings.Comparison, preview) : new RouteComparisonData();
                data.MainSplitIds = route.SplitRoute.Where(entry => entry.Enabled && !entry.IsAttached).Select(entry => entry.Id).ToList();
            }
            else if (string.IsNullOrEmpty(data.LoadedFingerprint)) imported = true;
            route.Data = data;
            RouteComparisonService.Reconcile(route);
        }

        if (imported && !preview) ImportLegacyHistory(settings.Route.Presets);
        RouteComparisonService.Select(settings);
        return imported;
    }

    public RouteComparisonData? Load(string routeId)
    {
        using var lease = SettingsFileGuard.AcquireSettings(splitTimeSets.SettingsDirectory);
        return Load(routeId, preview: false);
    }

    private RouteComparisonData? Load(string routeId, bool preview)
    {
        SplitTimeSetRepository repository = splitTimeSets.ForRoute(routeId);
        string path = Path.Combine(repository.RouteDirectory!, "selection.json");
        bool hasSelection = File.Exists(path);
        if (!hasSelection && (!Directory.Exists(repository.RouteDirectory) ||
            !Directory.EnumerateFiles(repository.RouteDirectory, "*.json", SearchOption.AllDirectories).Any())) return null;
        RouteComparisonData data = new();
        if (hasSelection)
        {
            try
            {
                data = System.Text.Json.JsonSerializer.Deserialize<RouteComparisonData>(
                    File.ReadAllText(path), JsonFileStore.JsonOptions) ??
                    throw new System.Text.Json.JsonException("Missing route selection.");
            }
            catch (System.Text.Json.JsonException)
            {
                // The time sets are independent files. Rebuild only the selector;
                // a preview must not write to disk. Never treat an I/O error as corruption.
                if (!preview) SettingsFileGuard.PreserveDamagedFile(path);
                hasSelection = false;
            }
        }
        data.MainSplitIds ??= [];
        data.DisabledSegmentStarts ??= new(StringComparer.OrdinalIgnoreCase);
        data.Comparison ??= new();
        data.Comparison.ReferenceSplitSets = repository.LoadReferenceSets(createDefaults: false, preview);
        data.Comparison.PersonalBestTimeSets = repository.LoadPersonalBestTimeSets();
        data.Comparison.PersonalBestSegmentSets = repository.LoadPersonalBestSegmentSets();
        var settings = new AppSettings { Comparison = data.Comparison };
        PersonalBestSetService.SyncPersonalBestTimesFromActiveSet(settings);
        PersonalBestSetService.SyncPersonalBestSegmentsFromActiveSet(settings);
        data.LoadedFingerprint = hasSelection ? RouteComparisonService.Fingerprint(data) : string.Empty;
        data.CaptureBaseline();
        return data;
    }

    public OperationResult Save(RouteSettings routes)
    {
        using var lease = SettingsFileGuard.AcquireSettings(splitTimeSets.SettingsDirectory);
        return SaveUnderLease(routes);
    }

    private OperationResult SaveUnderLease(RouteSettings routes)
    {
        using var transaction = new SettingsSaveTransaction(splitTimeSets.SettingsDirectory);
        OperationResult result = Save(routes, transaction);
        if (result.Succeeded) transaction.Commit();
        return result;
    }

    internal OperationResult Save(RouteSettings routes, SettingsSaveTransaction transaction)
    {
        try
        {
            var pending = new List<(RoutePreset Route, string Fingerprint)>();
            foreach (RoutePreset route in routes.Presets.Where(route => route.Data is not null))
            {
                RouteComparisonData data = route.Data!;
                RouteComparisonService.Reconcile(route);
                string desired = RouteComparisonService.Fingerprint(data);
                string baseline = savedRevisions.GetValueOrDefault(data.StorageSessionId, data.LoadedFingerprint);
                if (desired == baseline) continue;
                RouteComparisonData? current = Load(route.Id, preview: false);
                string actual = current?.LoadedFingerprint ?? string.Empty;
                if (actual != desired && actual != baseline)
                    return OperationResult.Failure($"Data for route '{route.Name}' changed on disk. Reopen settings before editing it.");
                pending.Add((route, desired));
            }

            foreach ((RoutePreset route, string fingerprint) in pending)
            {
                SplitTimeSetRepository repository = splitTimeSets.ForRoute(route.Id);
                ComparisonSettings comparison = route.Data!.Comparison;
                OperationResult result = repository.SaveComparisonSets(comparison, transaction);
                if (result.Failed) return result;

                var selection = new RouteComparisonData
                {
                    MainSplitIds = route.Data.MainSplitIds,
                    DisabledSegmentStarts = route.Data.DisabledSegmentStarts,
                    Comparison = new ComparisonSettings
                    {
                        ActiveReferenceSplitSet = comparison.ActiveReferenceSplitSet,
                        ActivePersonalBestTimeSet = comparison.ActivePersonalBestTimeSet,
                        ActivePersonalBestSegmentSet = comparison.ActivePersonalBestSegmentSet,
                        UsePersonalBestAsReferenceTime = comparison.UsePersonalBestAsReferenceTime
                    }
                };
                OperationResult selectionResult = transaction.Write(
                    Path.Combine(repository.RouteDirectory!, "selection.json"), selection, "route data selection");
                if (selectionResult.Failed) return selectionResult;
                transaction.OnCommit(() => savedRevisions[route.Data.StorageSessionId] = fingerprint);
            }
            return OperationResult.Success();
        }
        catch (Exception exception)
        {
            return OperationResult.Failure("Failed to save route data.", exception);
        }
    }

    public PersonalBestFinalizationResult FinalizePersonalBest(PersonalBestFinalizationPlan plan)
    {
        if (plan.RouteId == "race") return PersonalBestFinalizationResult.Declined(plan.PlanId);
        try
        {
            using var lease = SettingsFileGuard.AcquireSettings(splitTimeSets.SettingsDirectory);
            RouteComparisonData data = Load(plan.RouteId, preview: false) ?? new RouteComparisonData();
            List<SplitRouteEntry> entries = ReadRouteEntries(plan.RouteId) ?? AppSettingsCloner.CloneRouteEntries(plan.RouteEntries ?? []);
            var route = new RoutePreset { Id = plan.RouteId, Name = plan.RouteId, SplitRoute = entries, Data = data };
            // A settings commit can finish changing the route before the previous run's PB arrives.
            var original = (plan.RouteEntries ?? []).Where(entry => entry.Enabled && !entry.IsAttached).ToList();
            var current = entries.Where(entry => entry.Enabled && !entry.IsAttached).ToList();
            bool SameBoundary(int oldIndex, int currentIndex) =>
                oldIndex < 0 || currentIndex < 0 ? oldIndex == currentIndex :
                original[oldIndex].Id == current[currentIndex].Id &&
                SettingsChangePolicy.SameCondition(original[oldIndex].Condition, current[currentIndex].Condition, ignoreOrder: true);
            ComparisonSettings comparison = data.Comparison;
            ReferenceSplitSet? segmentSnapshot = null;
            ReferenceSplitSet? timeSnapshot = null;
            if (plan.SegmentSnapshot is { } segmentRequest)
            {
                ReferenceSplitSet target = comparison.PersonalBestSegmentSets.FirstOrDefault(set => set.Name == plan.TargetSegmentSet)
                    ?? new ReferenceSplitSet { Name = plan.TargetSegmentSet };
                var values = new Dictionary<string, string>(target.Splits, StringComparer.OrdinalIgnoreCase);
                bool changed = false;
                foreach ((string id, string text) in segmentRequest.Splits)
                {
                    int oldIndex = original.FindIndex(item => item.Id == id);
                    int currentIndex = current.FindIndex(item => item.Id == id);
                    if (oldIndex < 0 || currentIndex < 0 || !SameBoundary(oldIndex, currentIndex) ||
                        !SameBoundary(oldIndex - 1, currentIndex - 1)) continue;
                    if (TimeText.TryParse(text, out TimeSpan time) &&
                        (!values.TryGetValue(id, out string? existing) || !TimeText.TryParse(existing, out TimeSpan best) || time < best))
                    {
                        values[id] = text;
                        changed = true;
                    }
                }
                if (changed)
                {
                    segmentSnapshot = new ReferenceSplitSet
                    {
                        Name = SplitTimeSetRepository.BuildPersonalBestSnapshotName(segmentRequest.BossName, segmentRequest.PreviousTime, segmentRequest.NewTime),
                        Splits = values
                    };
                    comparison.PersonalBestSegmentSets.Add(segmentSnapshot);
                    if (comparison.ActivePersonalBestSegmentSet == plan.TargetSegmentSet)
                        comparison.ActivePersonalBestSegmentSet = segmentSnapshot.Name;
                }
            }
            if (plan.TimeSnapshot is { } timeRequest && original.Count == current.Count &&
                Enumerable.Range(0, current.Count).All(index => SameBoundary(index, index)))
            {
                ReferenceSplitSet? target = comparison.PersonalBestTimeSets.FirstOrDefault(set => set.Name == plan.TargetTimeSet);
                SplitRouteEntry? final = (plan.RouteEntries ?? []).LastOrDefault(entry => entry.Enabled && !entry.IsAttached);
                var runSettings = new AppSettings { Route = new RouteSettings { SplitRoute = AppSettingsCloner.CloneRouteEntries(plan.RouteEntries ?? []) } };
                if (final is not null && SplitConditionDataRows.TryGetSplitTime(runSettings, timeRequest.Splits, final.Id, out TimeSpan time) &&
                    (target is null || !SplitConditionDataRows.TryGetSplitTime(runSettings, target.Splits, final.Id, out TimeSpan best) || time < best))
                {
                    timeSnapshot = new ReferenceSplitSet
                    {
                        Name = SplitTimeSetRepository.BuildPersonalBestSnapshotName(timeRequest.BossName, timeRequest.PreviousTime, timeRequest.NewTime),
                        Splits = new Dictionary<string, string>(timeRequest.Splits, StringComparer.OrdinalIgnoreCase)
                    };
                    comparison.PersonalBestTimeSets.Add(timeSnapshot);
                    if (comparison.ActivePersonalBestTimeSet == plan.TargetTimeSet)
                        comparison.ActivePersonalBestTimeSet = timeSnapshot.Name;
                }
            }
            RouteComparisonService.Reconcile(route);
            OperationResult saved = SaveUnderLease(new RouteSettings { Presets = [route] });
            return new PersonalBestFinalizationResult(plan.PlanId, true, segmentSnapshot, timeSnapshot,
                saved.Failed ? [saved] : [], saved.Succeeded ? Load(plan.RouteId, preview: false) : null);
        }
        catch (Exception exception)
        {
            return new PersonalBestFinalizationResult(plan.PlanId, true, null, null,
                [OperationResult.Failure("Failed to save route personal best data.", exception)]);
        }
    }

    private List<SplitRouteEntry>? ReadRouteEntries(string routeId)
    {
        if (!Directory.Exists(splitTimeSets.RoutesDirectory)) return null;
        foreach (string path in Directory.EnumerateFiles(splitTimeSets.RoutesDirectory, "*.json"))
        {
            RoutePreset? preset = JsonFileStore.Read<RoutePreset>(path, "route");
            if (preset?.Id == routeId) return preset.SplitRoute;
        }
        return null;
    }

    private RouteComparisonData ImportLegacy(ComparisonSettings original, bool preview)
    {
        ComparisonSettings comparison = AppSettingsCloner.CloneComparisonSettings(original);
        List<ReferenceSplitSet> references = splitTimeSets.LoadReferenceSets(preview: preview);
        List<ReferenceSplitSet> times = splitTimeSets.LoadPersonalBestTimeSets();
        List<ReferenceSplitSet> segments = splitTimeSets.LoadPersonalBestSegmentSets();
        comparison.ReferenceSplitSets = references;
        if (times.Count > 0) comparison.PersonalBestTimeSets = times;
        if (segments.Count > 0) comparison.PersonalBestSegmentSets = segments;
        var settings = new AppSettings { Comparison = comparison };
        if (comparison.PersonalBestTimeSets.Count == 0) PersonalBestSetService.SyncActivePersonalBestTimeSetFromDictionary(settings);
        if (comparison.PersonalBestSegmentSets.Count == 0) PersonalBestSetService.SyncActivePersonalBestSegmentSetFromDictionary(settings);
        PersonalBestSetService.SyncPersonalBestTimesFromActiveSet(settings);
        PersonalBestSetService.SyncPersonalBestSegmentsFromActiveSet(settings);
        comparison.AutoUpdatePersonalBestData = false;
        comparison.AskBeforeUpdatingPersonalBestData = false;
        return new RouteComparisonData { Comparison = comparison };
    }

    private void ImportLegacyHistory(IReadOnlyList<RoutePreset> routes)
    {
        if (!Directory.Exists(splitTimeSets.LastRunDirectory)) return;
        var keys = routes.ToDictionary(route => route.Id, route => route.SplitRoute.Select(entry => entry.Id)
            .Concat(SplitConditionDataRows.BuildKeys(route.SplitRoute)).ToHashSet(StringComparer.OrdinalIgnoreCase));
        int unassigned = 0;
        foreach (string path in Directory.EnumerateFiles(splitTimeSets.LastRunDirectory, "*.json"))
        {
            ReferenceSplitSet? run = JsonFileStore.Read<ReferenceSplitSet>(path, "legacy run history");
            if (run?.Splits is not { Count: > 0 }) continue;
            RoutePreset[] candidates = routes.Where(route => run.Splits.Keys.All(keys[route.Id].Contains)).ToArray();
            if (candidates.Length != 1) { unassigned++; continue; }
            string directory = splitTimeSets.ForRoute(candidates[0].Id).LastRunDirectory;
            Directory.CreateDirectory(directory);
            string destination = Path.Combine(directory, Path.GetFileName(path));
            if (!File.Exists(destination)) File.Copy(path, destination);
        }
        if (unassigned > 0) AppLog.ForSource().LogWarning(
            "Legacy histories with ambiguous route ownership were retained in the original directory. Count={Count}; Directory={Directory}",
            unassigned, splitTimeSets.LastRunDirectory);
    }

}
