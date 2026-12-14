using System.Text.Json.Serialization;
using System.Security.Cryptography;
using System.Runtime.InteropServices;

namespace TerrariaSplit.Configuration;

public sealed class RouteComparisonData
{
    public ComparisonSettings Comparison { get; set; } = new();
    public List<string> MainSplitIds { get; set; } = [];
    public Dictionary<string, string> DisabledSegmentStarts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    // In-memory, replaced on reconciliation. Display-only edits never invalidate a time.
    internal IReadOnlyDictionary<string, SplitCondition> PreviousConditions { get; set; } =
        new Dictionary<string, SplitCondition>(StringComparer.OrdinalIgnoreCase);

    [JsonIgnore]
    public string LoadedFingerprint { get; set; } = string.Empty;

    [JsonIgnore]
    public Guid StorageSessionId { get; set; } = Guid.NewGuid();

    // Only the merge operation can read this copy. Drafts can share it because
    // accepting an edit replaces the baseline instead of mutating it.
    internal ComparisonSettings? LoadedComparison { get; private set; }
    [JsonIgnore]
    public bool HasBaseline => LoadedComparison is not null;

    public void CaptureBaseline(ComparisonSettings? source = null) =>
        LoadedComparison = AppSettingsCloner.CloneComparisonSettings(source ?? Comparison);

    public RouteComparisonData Clone() => new()
    {
        Comparison = AppSettingsCloner.CloneComparisonSettings(Comparison),
        MainSplitIds = [.. MainSplitIds],
        PreviousConditions = PreviousConditions,
        DisabledSegmentStarts = new(DisabledSegmentStarts, StringComparer.OrdinalIgnoreCase),
        LoadedFingerprint = LoadedFingerprint,
        StorageSessionId = StorageSessionId,
        LoadedComparison = LoadedComparison
    };
}

public static class RouteComparisonService
{
    public static string Fingerprint(RouteComparisonData data)
    {
        // Only used in-process for conflict detection. Prefix every collection
        // and string with its length; never build a second object graph or JSON.
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Count(int count)
        {
            Span<byte> length = stackalloc byte[sizeof(int)];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(length, count);
            hash.AppendData(length);
        }
        void Text(string? text)
        {
            Count(text?.Length ?? -1);
            hash.AppendData(MemoryMarshal.AsBytes(text.AsSpan()));
        }
        void Values(Dictionary<string, string> values)
        {
            Count(values.Count);
            var keys = values.Keys.ToArray();
            Array.Sort(keys, StringComparer.OrdinalIgnoreCase);
            foreach (string key in keys) { Text(key); Text(values[key]); }
        }
        void Sets(List<ReferenceSplitSet> sets)
        {
            Count(sets.Count);
            foreach (var set in sets.OrderBy(set => set.Name, StringComparer.OrdinalIgnoreCase))
            {
                Text(set.Name);
                Values(set.Splits);
            }
        }

        var comparison = data.Comparison;
        Count(data.MainSplitIds.Count);
        foreach (string id in data.MainSplitIds) Text(id);
        Values(data.DisabledSegmentStarts);
        Text(comparison.ActiveReferenceSplitSet);
        Text(comparison.ActivePersonalBestTimeSet);
        Text(comparison.ActivePersonalBestSegmentSet);
        Count(comparison.UsePersonalBestAsReferenceTime ? 1 : 0);
        Sets(comparison.ReferenceSplitSets);
        Sets(comparison.PersonalBestTimeSets);
        Sets(comparison.PersonalBestSegmentSets);
        Values(comparison.PersonalBestTimes);
        Values(comparison.PersonalBestSegmentTimes);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public static void RefreshUneditedData(AppSettings current, AppSettings incoming)
    {
        if (string.IsNullOrEmpty(incoming.Route.ActiveRouteId) || incoming.Route.Presets.Count == 0) return;
        Capture(incoming);
        foreach (RoutePreset route in incoming.Route.Presets)
        {
            RoutePreset? latest = current.Route.Presets.FirstOrDefault(item => item.Id == route.Id);
            if (route.Data is not { } data || latest?.Data is not { } latestData) continue;
            if (Fingerprint(data) == data.LoadedFingerprint) route.Data = latestData.Clone();
            else if (data.LoadedComparison is { } baseline)
            {
                ComparisonSettings edited = data.Comparison;
                route.Data = latestData.Clone();
                ComparisonSettings merged = route.Data.Comparison;
                MergeSets(merged.ReferenceSplitSets, baseline.ReferenceSplitSets, edited.ReferenceSplitSets);
                MergeSets(merged.PersonalBestTimeSets, baseline.PersonalBestTimeSets, edited.PersonalBestTimeSets);
                MergeSets(merged.PersonalBestSegmentSets, baseline.PersonalBestSegmentSets, edited.PersonalBestSegmentSets);
                if (edited.ActiveReferenceSplitSet != baseline.ActiveReferenceSplitSet) merged.ActiveReferenceSplitSet = edited.ActiveReferenceSplitSet;
                if (edited.ActivePersonalBestTimeSet != baseline.ActivePersonalBestTimeSet) merged.ActivePersonalBestTimeSet = edited.ActivePersonalBestTimeSet;
                if (edited.ActivePersonalBestSegmentSet != baseline.ActivePersonalBestSegmentSet) merged.ActivePersonalBestSegmentSet = edited.ActivePersonalBestSegmentSet;
                if (edited.UsePersonalBestAsReferenceTime != baseline.UsePersonalBestAsReferenceTime) merged.UsePersonalBestAsReferenceTime = edited.UsePersonalBestAsReferenceTime;
            }
            Reconcile(route);
        }
        RoutePreset? active = incoming.Route.Presets.FirstOrDefault(route => route.Id == incoming.Route.ActiveRouteId);
        if (active?.Data is { } selected) Apply(incoming, selected);
    }

    private static void MergeSets(List<ReferenceSplitSet> latest, List<ReferenceSplitSet> baseline, List<ReferenceSplitSet> edited)
    {
        foreach (ReferenceSplitSet original in baseline)
            if (!edited.Any(set => set.Name == original.Name)) latest.RemoveAll(set => set.Name == original.Name);
        foreach (ReferenceSplitSet set in edited)
        {
            ReferenceSplitSet? original = baseline.FirstOrDefault(item => item.Name == set.Name);
            ReferenceSplitSet? destination = latest.FirstOrDefault(item => item.Name == set.Name);
            if (destination is null)
            {
                latest.Add(new ReferenceSplitSet { Name = set.Name, Splits = new(set.Splits, StringComparer.OrdinalIgnoreCase) });
                continue;
            }
            foreach ((string key, string value) in set.Splits)
                if (original is null || !original.Splits.TryGetValue(key, out string? old) || old != value)
                    destination.Splits[key] = value;
            if (original is not null)
                foreach (string key in original.Splits.Keys)
                    if (!set.Splits.ContainsKey(key)) destination.Splits.Remove(key);
        }
    }

    public static void Capture(AppSettings settings)
    {
        RoutePreset route = RoutePresetService.CaptureActive(settings.Route);
        route.Data ??= new RouteComparisonData();
        PersonalBestSetService.SyncActivePersonalBestTimeSetFromDictionary(settings);
        PersonalBestSetService.SyncActivePersonalBestSegmentSetFromDictionary(settings);
        route.Data.Comparison = AppSettingsCloner.CloneComparisonSettings(settings.Comparison);
        route.Data.Comparison.AutoUpdatePersonalBestData = false;
        route.Data.Comparison.AskBeforeUpdatingPersonalBestData = false;
        Reconcile(route);
        Apply(settings, route.Data);
    }

    public static void Apply(AppSettings settings, RouteComparisonData data)
    {
        bool autoUpdate = settings.Comparison.AutoUpdatePersonalBestData;
        bool ask = settings.Comparison.AskBeforeUpdatingPersonalBestData;
        settings.Comparison = AppSettingsCloner.CloneComparisonSettings(data.Comparison);
        settings.Comparison.AutoUpdatePersonalBestData = autoUpdate;
        settings.Comparison.AskBeforeUpdatingPersonalBestData = ask;
    }

    public static void Select(AppSettings settings)
    {
        RoutePreset route = RoutePresetService.CaptureActive(settings.Route);
        route.Data ??= new RouteComparisonData();
        Apply(settings, route.Data);
        SettingsNormalizer.Normalize(settings);
        PersonalBestSetService.SyncPersonalBestTimesFromActiveSet(settings);
        PersonalBestSetService.SyncPersonalBestSegmentsFromActiveSet(settings);
    }

    public static void Reconcile(RoutePreset route)
    {
        if (route.Data is not { } data) return;
        var current = new AppSettings { Route = new RouteSettings { SplitRoute = route.SplitRoute } };
        // Disabled rows remain part of the stored route. Only active rows participate
        // in comparisons and in the current run's segment boundaries.
        var groups = SplitConditionDataRows.Describe(route.SplitRoute, includeDisabled: true).ToList();
        var changedTargets = groups.Where(group =>
                data.PreviousConditions.TryGetValue(group.Id, out var previous) &&
                !SettingsChangePolicy.SameCondition(previous, group.Condition, ignoreOrder: true))
            .Select(group => group.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        data.PreviousConditions = groups.ToDictionary(group => group.Id, group => group.Condition.Clone(),
            StringComparer.OrdinalIgnoreCase);
        var keys = groups.SelectMany(group => group.Rows.Select(row => row.Key)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        keys.UnionWith(groups.Where(group => group.Rows.Count > 1).Select(group => group.Id));
        var main = SplitConditionDataRows.Describe(route.SplitRoute).Where(group => !group.IsAttached).ToList();
        var mainIds = main.Select(group => group.Id).ToList();
        var previousById = new Dictionary<string, string>(data.DisabledSegmentStarts, StringComparer.OrdinalIgnoreCase);
        string predecessor = string.Empty;
        foreach (string id in data.MainSplitIds)
        {
            if (string.IsNullOrWhiteSpace(id)) continue;
            previousById[id] = predecessor;
            predecessor = id;
        }
        var changedSegments = new HashSet<string>(changedTargets, StringComparer.OrdinalIgnoreCase);
        foreach (var (id, start) in previousById)
            if (changedTargets.Contains(start)) changedSegments.Add(id);
        data.DisabledSegmentStarts.Clear();
        foreach (var disabled in route.SplitRoute.Where(entry => !entry.Enabled && !entry.IsAttached))
            if (previousById.TryGetValue(disabled.Id, out string? from))
                data.DisabledSegmentStarts[disabled.Id] = from;
        for (int index = 0; index < mainIds.Count; index++)
        {
            string id = mainIds[index];
            if (previousById.TryGetValue(id, out var oldPrevious) &&
                !string.Equals(index == 0 ? string.Empty : mainIds[index - 1], oldPrevious, StringComparison.OrdinalIgnoreCase))
                changedSegments.Add(id);
        }

        foreach (ReferenceSplitSet set in data.Comparison.ReferenceSplitSets.Concat(data.Comparison.PersonalBestTimeSets))
        {
            foreach (var group in groups.Where(group => changedTargets.Contains(group.Id)))
            {
                set.Splits.Remove(group.Id);
                if (group.IsAttached) set.Splits.Remove(group.Rows[0].Key);
            }
            CleanValues(set.Splits, keys);
            TimeSpan previous = TimeSpan.Zero;
            foreach (var group in main)
            {
                if (!group.TryGetTime(set.Splits, out TimeSpan time)) continue;
                if (time < previous)
                {
                    set.Splits.Remove(group.Id);
                    foreach (var row in group.Rows)
                        set.Splits.Remove(row.Key);
                }
                else previous = time;
            }
        }

        HashSet<string> segmentKeys = groups.Where(group => !group.IsAttached)
            .Select(group => group.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (ReferenceSplitSet set in data.Comparison.PersonalBestSegmentSets)
        {
            CleanValues(set.Splits, segmentKeys);
            foreach (string id in changedSegments) set.Splits.Remove(id);
        }
        data.MainSplitIds = mainIds;
        var active = new AppSettings { Route = current.Route, Comparison = data.Comparison };
        SettingsSplitSetNormalizer.NormalizeReferenceSets(active);
        SettingsSplitSetNormalizer.NormalizePersonalBestTimeSets(active);
        SettingsSplitSetNormalizer.NormalizePersonalBestSegmentSets(active);
        PersonalBestSetService.SyncPersonalBestTimesFromActiveSet(active);
        PersonalBestSetService.SyncPersonalBestSegmentsFromActiveSet(active);
    }

    private static void CleanValues(Dictionary<string, string> values, HashSet<string> keys)
    {
        foreach (string key in values.Keys.ToArray())
        {
            if (!keys.Contains(key) || !TimeText.TryParse(values[key], out TimeSpan time) || time < TimeSpan.Zero)
                values.Remove(key);
            else values[key] = TimeText.FormatRecord(time);
        }
    }
}
