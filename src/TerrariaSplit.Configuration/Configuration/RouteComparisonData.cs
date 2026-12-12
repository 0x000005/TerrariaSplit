using System.Text.Json.Serialization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TerrariaSplit.Configuration;

public sealed class RouteComparisonData
{
    public ComparisonSettings Comparison { get; set; } = new();
    public List<string> MainSplitIds { get; set; } = [];

    [JsonIgnore]
    public string LoadedFingerprint { get; set; } = string.Empty;

    [JsonIgnore]
    public Guid StorageSessionId { get; set; } = Guid.NewGuid();

    [JsonIgnore]
    public ComparisonSettings? LoadedComparison { get; set; }

    public RouteComparisonData Clone() => new()
    {
        Comparison = AppSettingsCloner.CloneComparisonSettings(Comparison),
        MainSplitIds = [.. MainSplitIds],
        LoadedFingerprint = LoadedFingerprint,
        StorageSessionId = StorageSessionId,
        LoadedComparison = LoadedComparison is null ? null : AppSettingsCloner.CloneComparisonSettings(LoadedComparison)
    };
}

public static class RouteComparisonService
{
    public static string Fingerprint(RouteComparisonData data)
    {
        var copy = new RouteComparisonData
        {
            Comparison = AppSettingsCloner.CloneComparisonSettings(data.Comparison),
            MainSplitIds = [.. data.MainSplitIds]
        };
        ComparisonSettings comparison = copy.Comparison;
        comparison.AutoUpdatePersonalBestData = false;
        comparison.AskBeforeUpdatingPersonalBestData = false;
        static Dictionary<string, string> Values(Dictionary<string, string> values) => values
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        static List<ReferenceSplitSet> Sets(List<ReferenceSplitSet> sets) => sets
            .OrderBy(set => set.Name, StringComparer.OrdinalIgnoreCase)
            .Select(set => new ReferenceSplitSet { Name = set.Name, Splits = Values(set.Splits) }).ToList();
        comparison.ReferenceSplitSets = Sets(comparison.ReferenceSplitSets);
        comparison.PersonalBestTimeSets = Sets(comparison.PersonalBestTimeSets);
        comparison.PersonalBestSegmentSets = Sets(comparison.PersonalBestSegmentSets);
        comparison.PersonalBestTimes = Values(comparison.PersonalBestTimes);
        comparison.PersonalBestSegmentTimes = Values(comparison.PersonalBestSegmentTimes);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(copy))));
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
                Reconcile(route);
            }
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
        var groups = SplitConditionDataRows.Describe(route.SplitRoute).ToList();
        var keys = groups.SelectMany(group => group.Rows.Select(row => row.Key)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var main = groups.Where(group => !group.IsAttached).ToList();
        var mainIds = main.Select(group => group.Id).ToList();
        var previousById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string predecessor = string.Empty;
        foreach (string id in data.MainSplitIds)
        {
            if (string.IsNullOrWhiteSpace(id)) continue;
            previousById[id] = predecessor;
            predecessor = id;
        }
        var changedSegments = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int index = 0; index < mainIds.Count; index++)
        {
            string id = mainIds[index];
            if (!previousById.TryGetValue(id, out var oldPrevious) ||
                !string.Equals(index == 0 ? string.Empty : mainIds[index - 1], oldPrevious, StringComparison.OrdinalIgnoreCase))
                changedSegments.Add(id);
        }

        foreach (ReferenceSplitSet set in data.Comparison.ReferenceSplitSets.Concat(data.Comparison.PersonalBestTimeSets))
        {
            CleanValues(set.Splits, keys);
            TimeSpan previous = TimeSpan.Zero;
            foreach (var group in main)
            {
                if (!group.TryGetTime(set.Splits, out TimeSpan time)) continue;
                if (time < previous)
                {
                    foreach (var row in group.Rows)
                        set.Splits.Remove(row.Key);
                }
                else previous = time;
            }
        }

        HashSet<string> segmentKeys = mainIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (ReferenceSplitSet set in data.Comparison.PersonalBestSegmentSets)
        {
            CleanValues(set.Splits, segmentKeys);
            if (data.MainSplitIds.Count > 0)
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
