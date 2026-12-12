using System.Text.Json;
using System.Globalization;

namespace TerrariaSplit.Storage;

public sealed class SplitTimeSetRepository
{
    private const int MaxLastRunSetsToLoad = 100;
    private readonly IRuntimeDataPaths paths;
    private readonly string? routeDirectory;
    private readonly bool raceScope;

    public SplitTimeSetRepository(IRuntimeDataPaths? paths = null, string? routeId = null)
    {
        this.paths = paths ?? AppContextRuntimeDataPaths.Default;
        raceScope = routeId == "race";
        if (!string.IsNullOrEmpty(routeId))
        {
            if (routeId != "race" && !Guid.TryParseExact(routeId, "N", out _)) throw new ArgumentException("Invalid route identity.", nameof(routeId));
            routeDirectory = routeId == "race" ? Path.Combine(this.paths.DataDirectory, "race-data") : Path.Combine(this.paths.DataDirectory, "route-data", routeId);
        }
    }

    public SplitTimeSetRepository ForRoute(string routeId) => new(paths, routeId);

    public string? RouteDirectory => routeDirectory;
    internal string RoutesDirectory => paths.RoutesDirectory;
    internal string SettingsDirectory => paths.SettingsDirectory;

    public string ReferenceDirectory => routeDirectory is null ? paths.ReferenceTimesDirectory : Path.Combine(routeDirectory, "reference-times");

    public string LastRunDirectory => routeDirectory is null ? paths.LastRunTimesDirectory : Path.Combine(routeDirectory, "last-times");

    public string PersonalBestTimeDirectory => routeDirectory is null ? paths.PersonalBestTimesDirectory : Path.Combine(routeDirectory, "personal-best-times");

    public string PersonalBestSegmentDirectory => routeDirectory is null ? paths.PersonalBestSegmentsDirectory : Path.Combine(routeDirectory, "personal-best-segments");

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(ReferenceDirectory);
        Directory.CreateDirectory(LastRunDirectory);
        Directory.CreateDirectory(PersonalBestTimeDirectory);
        Directory.CreateDirectory(PersonalBestSegmentDirectory);
    }

    public List<ReferenceSplitSet> LoadReferenceSets(bool createDefaults = true, bool preview = false)
    {
        List<ReferenceSplitSet> sets = LoadSets(ReferenceDirectory, newestFirst: false, maxCount: null, protectDamaged: !preview);
        return createDefaults && (sets.Count == 0 || AreReferenceSetsEmpty(sets))
            ? preview ? [LoadEmbeddedDefaultReferenceSet()] : LoadAndSaveDefaultReferenceSets()
            : sets;
    }

    public OperationResult SaveReferenceSets(IEnumerable<ReferenceSplitSet> sets)
    {
        return SaveSets(
            ReferenceDirectory,
            sets,
            "reference split time set", removeObsolete: true);
    }

    public List<ReferenceSplitSet> LoadPersonalBestTimeSets()
    {
        return LoadSets(PersonalBestTimeDirectory, newestFirst: true, maxCount: null);
    }

    public List<ReferenceSplitSet> LoadPersonalBestSegmentSets()
    {
        return LoadSets(PersonalBestSegmentDirectory, newestFirst: true, maxCount: null);
    }

    public OperationResult SavePersonalBestTimeSets(IEnumerable<ReferenceSplitSet> sets)
    {
        return SaveSets(
            PersonalBestTimeDirectory,
            sets,
            "personal best time set");
    }

    public OperationResult SavePersonalBestSegmentSets(IEnumerable<ReferenceSplitSet> sets)
    {
        return SaveSets(
            PersonalBestSegmentDirectory,
            sets,
            "personal best segment set");
    }

    internal OperationResult SaveComparisonSets(ComparisonSettings comparison, SettingsSaveTransaction transaction)
    {
        OperationResult result = SaveSets(ReferenceDirectory, comparison.ReferenceSplitSets,
            "reference split time set", transaction, removeObsolete: true);
        if (result.Failed) return result;
        result = SaveSets(PersonalBestTimeDirectory, comparison.PersonalBestTimeSets,
            "personal best time set", transaction);
        if (result.Failed) return result;
        return SaveSets(PersonalBestSegmentDirectory, comparison.PersonalBestSegmentSets,
            "personal best segment set", transaction);
    }

    public OperationResult TrySavePersonalBestTimeSnapshot(
        Dictionary<string, string> splits,
        string bossName,
        string? previousTime,
        string newTime,
        out ReferenceSplitSet? snapshot)
    {
        return TrySavePersonalBestSnapshot(
            PersonalBestTimeDirectory,
            "personal best time set",
            splits,
            bossName,
            previousTime,
            newTime,
            out snapshot);
    }

    public OperationResult TrySavePersonalBestSegmentSnapshot(
        Dictionary<string, string> splits,
        string bossName,
        string? previousTime,
        string newTime,
        out ReferenceSplitSet? snapshot)
    {
        return TrySavePersonalBestSnapshot(
            PersonalBestSegmentDirectory,
            "personal best segment set",
            splits,
            bossName,
            previousTime,
            newTime,
            out snapshot);
    }

    public Dictionary<string, string> LoadLatestLastRun()
    {
        ReferenceSplitSet? latest = LoadLatestSet(LastRunDirectory);
        return latest?.Splits ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    public List<ReferenceSplitSet> LoadLastRunSets()
    {
        return LoadSets(LastRunDirectory, newestFirst: true, MaxLastRunSetsToLoad);
    }

    public IReadOnlyList<string> GetHistoryRouteIds()
    {
        string directory = Path.Combine(paths.DataDirectory, "route-data");
        var ids = Directory.Exists(directory)
            ? Directory.EnumerateDirectories(directory).Select(Path.GetFileName).OfType<string>()
                .Where(id => Guid.TryParseExact(id, "N", out _)).ToList()
            : new List<string>();
        return ids;
    }

    public IEnumerable<RunHistoryEntry> IndexHistories(bool knownRoute, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(LastRunDirectory) || raceScope) yield break;
        foreach (string path in Directory.EnumerateFiles(LastRunDirectory, "*.json"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string name = Path.GetFileNameWithoutExtension(path);
            string? archivedRoute = null;
            // New archives use their display name as the file name, under their own route ID.
            if (!knownRoute || routeDirectory is null || name.Length <= 19 || name[19] != '-' ||
                !DateTime.TryParseExact(name.AsSpan(0, 19), "yyyy-MM-dd-HH-mm-ss", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out _))
            {
                var header = JsonFileStore.Read<HistoryHeader>(path, "run history header");
                if (header is null || header.Route?.Id == "race") continue;
                if (!string.IsNullOrWhiteSpace(header.Name)) name = header.Name;
                archivedRoute = header.Route?.Name;
            }
            yield return new RunHistoryEntry(name, archivedRoute, path);
        }
    }

    private sealed record HistoryHeader(string? Name, HistoryRouteHeader? Route);
    private sealed record HistoryRouteHeader(string? Id, string? Name);

    public List<RunHistoryRecord> LoadRunHistories() =>
        IndexHistories(false, CancellationToken.None).OrderByDescending(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .Select(entry => entry.Load()).OfType<RunHistoryRecord>().ToList();

    public void SaveLastRun(Dictionary<string, string> splits, string? lastBossName = null, TimeSpan? runDuration = null, RunHistoryRoute? route = null)
    {
        if (raceScope || route?.Id == "race") return;
        string name = BuildLastRunName(lastBossName, runDuration);
        Directory.CreateDirectory(LastRunDirectory);
        string path = Path.Combine(LastRunDirectory, name + ".json");
        if (File.Exists(path))
        {
            name += "-" + Guid.NewGuid().ToString("N")[..8];
            path = Path.Combine(LastRunDirectory, name + ".json");
        }
        OperationResult saved = JsonFileStore.TryWrite(path, new RunHistoryRecord
        {
            Name = name,
            Splits = new Dictionary<string, string>(splits, StringComparer.OrdinalIgnoreCase),
            Route = route
        }, "run history");
        if (saved.Failed) throw new IOException(saved.Message, saved.Exception);
    }

    private List<ReferenceSplitSet> LoadAndSaveDefaultReferenceSets()
    {
        ReferenceSplitSet set = LoadEmbeddedDefaultReferenceSet();
        _ = TrySaveSet(
            ReferenceDirectory,
            $"{SanitizeFileName(set.Name)}.json",
            set,
            "default reference split time set");
        return new List<ReferenceSplitSet> { set };
    }

    private static ReferenceSplitSet LoadEmbeddedDefaultReferenceSet()
    {
        try
        {
            ReferenceSplitSet? set = System.Text.Json.JsonSerializer.Deserialize<ReferenceSplitSet>(
                EmbeddedDefaults.ReferenceTimesWrJson,
                JsonFileStore.JsonOptions);
            if (set is not null)
            {
                set.Name = string.IsNullOrWhiteSpace(set.Name) ? "WR" : set.Name.Trim();
                set.Splits = new Dictionary<string, string>(
                    set.Splits ?? new Dictionary<string, string>(),
                    StringComparer.OrdinalIgnoreCase);
                return set;
            }
        }
        catch (Exception ex)
        {
            AppLog.ForSource().LogError(ex, "Failed to load embedded default WR reference times.");
        }

        return ReferenceSplitSetService.CreateReferenceSet("WR");
    }

    private static bool AreReferenceSetsEmpty(IEnumerable<ReferenceSplitSet> sets)
    {
        return sets.All(set => set.Splits.Values.All(string.IsNullOrWhiteSpace));
    }

    private static List<ReferenceSplitSet> LoadSets(string directory, bool newestFirst, int? maxCount, bool protectDamaged = false)
    {
        if (!Directory.Exists(directory))
        {
            return new List<ReferenceSplitSet>();
        }

        IEnumerable<string> paths = Directory.EnumerateFiles(directory, "*.json");
        paths = newestFirst
            ? paths.OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase)
            : paths.OrderBy(path => path, StringComparer.OrdinalIgnoreCase);
        if (maxCount is int limit)
        {
            paths = paths.Take(limit);
        }

        var sets = new List<ReferenceSplitSet>();
        foreach (string path in paths)
        {
            ReferenceSplitSet? set = protectDamaged ? ReadReference(path) : LoadSet(path);
            if (set is not null)
            {
                sets.Add(set);
            }
        }

        return sets;
    }

    private static ReferenceSplitSet? ReadReference(string path)
    {
        try
        {
            ReferenceSplitSet? set = JsonSerializer.Deserialize<ReferenceSplitSet>(File.ReadAllText(path), JsonFileStore.JsonOptions);
            if (set?.Splits is null) throw new JsonException("Missing reference data.");
            set.Name = string.IsNullOrWhiteSpace(set.Name) ? Path.GetFileNameWithoutExtension(path) : set.Name.Trim();
            return set;
        }
        catch (JsonException)
        {
            SettingsFileGuard.PreserveDamagedFile(path);
            return null;
        }
    }

    private static ReferenceSplitSet? LoadLatestSet(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return null;
        }

        return Directory.EnumerateFiles(directory, "*.json")
            .OrderByDescending(path => path)
            .Select(LoadSet)
            .FirstOrDefault(set => set is not null);
    }

    private static ReferenceSplitSet? LoadSet(string path)
    {
        try
        {
            ReferenceSplitSet? set = JsonFileStore.Read<ReferenceSplitSet>(path, "split time set");
            if (set is null)
            {
                return null;
            }

            set.Name = string.IsNullOrWhiteSpace(set.Name)
                ? Path.GetFileNameWithoutExtension(path)
                : set.Name.Trim();
            set.Splits ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            return set;
        }
        catch (Exception ex)
        {
            AppLog.ForSource().LogError(ex, $"Failed to load split time set: {path}");
            return null;
        }
    }

    private static OperationResult SaveSets(
        string directory,
        IEnumerable<ReferenceSplitSet> sets,
        string description,
        SettingsSaveTransaction? transaction = null,
        bool removeObsolete = false)
    {
        try
        {
            if (transaction is null) Directory.CreateDirectory(directory);
            else transaction.EnsureDirectory(directory);
            HashSet<string>? expectedFiles = removeObsolete ? new(SettingsProfileStore.PathComparer) : null;
            if (removeObsolete)
            {
                foreach (string path in Directory.EnumerateFiles(directory, "*.json"))
                    _ = ReadReference(path);
            }

            foreach (ReferenceSplitSet set in sets)
            {
                string path = Path.Combine(directory, $"{SanitizeFileName(set.Name)}.json");
                expectedFiles?.Add(path);
                OperationResult saveResult = transaction is null
                    ? JsonFileStore.TryWrite(path, set, description)
                    : transaction.Write(path, set, description);
                if (saveResult.Failed)
                {
                    return OperationResult.Failure(
                        $"Failed to save {description} '{set.Name}' in '{directory}'.",
                        saveResult.Exception);
                }
            }

            if (expectedFiles is null) return OperationResult.Success();
            foreach (string path in Directory.EnumerateFiles(directory, "*.json"))
            {
                if (expectedFiles.Contains(path))
                {
                    continue;
                }

                try
                {
                    if (transaction is null) File.Delete(path);
                    else transaction.Delete(path);
                }
                catch (Exception ex)
                {
                    AppLog.ForSource().LogError(ex, $"Failed to delete old split time set: {path}");
                    return OperationResult.Failure(
                        $"Failed to remove obsolete {description} '{path}'.",
                        ex);
                }
            }

            return OperationResult.Success();
        }
        catch (Exception ex)
        {
            AppLog.ForSource().LogError(ex, $"Failed to save {description} collection: {directory}");
            return OperationResult.Failure(
                $"Failed to save {description} collection in '{directory}'.",
                ex);
        }
    }

    private static OperationResult TrySavePersonalBestSnapshot(
        string directory,
        string description,
        Dictionary<string, string> splits,
        string bossName,
        string? previousTime,
        string newTime,
        out ReferenceSplitSet? snapshot)
    {
        snapshot = null;
        try
        {
            Directory.CreateDirectory(directory);
            string name = BuildPersonalBestSnapshotName(bossName, previousTime, newTime);
            snapshot = new ReferenceSplitSet
            {
                Name = name,
                Splits = new Dictionary<string, string>(splits, StringComparer.OrdinalIgnoreCase)
            };
            return TrySaveSet(directory, $"{name}.json", snapshot, description);
        }
        catch (Exception ex)
        {
            AppLog.ForSource().LogError(ex, $"Failed to save {description}: {directory}");
            snapshot = null;
            return OperationResult.Failure($"Failed to save {description}.", ex);
        }
    }

    private static OperationResult TrySaveSet(
        string directory,
        string fileName,
        ReferenceSplitSet set,
        string description)
    {
        return JsonFileStore.TryWrite(Path.Combine(directory, fileName), set, description);
    }

    private static string BuildLastRunName(string? lastBossName, TimeSpan? runDuration)
    {
        string dateTime = DateTime.Now.ToString("yyyy-MM-dd-HH-mm-ss", CultureInfo.InvariantCulture);
        string bossName = string.IsNullOrWhiteSpace(lastBossName) ? "Unknown" : lastBossName.Trim();
        string duration = runDuration is TimeSpan value ? FormatFileNameDuration(value) : "Unknown";
        return SanitizeFileName($"{dateTime}-{bossName}-{duration}");
    }

    internal static string BuildPersonalBestSnapshotName(string bossName, string? previousTime, string newTime)
    {
        string dateTime = DateTime.Now.ToString("yyyy-MM-dd-HH-mm-ss-fffffff");
        string normalizedBossName = string.IsNullOrWhiteSpace(bossName) ? "Unknown" : bossName.Trim();
        string oldTime = string.IsNullOrWhiteSpace(previousTime) ? "None" : previousTime.Trim();
        string normalizedNewTime = string.IsNullOrWhiteSpace(newTime) ? "Unknown" : newTime.Trim();
        return SanitizeFileName($"{dateTime}_{normalizedBossName}_{oldTime}-{normalizedNewTime}");
    }

    private static string FormatFileNameDuration(TimeSpan duration)
    {
        int hours = (int)duration.TotalHours;
        string milliseconds = (duration.Milliseconds / 10).ToString("00");
        return hours > 0
            ? $"{hours}h{duration.Minutes:00}m{duration.Seconds:00}.{milliseconds}s"
            : $"{duration.Minutes}m{duration.Seconds:00}.{milliseconds}s";
    }

    private static string SanitizeFileName(string name)
    {
        string trimmed = string.IsNullOrWhiteSpace(name) ? "Reference" : name.Trim();
        foreach (char invalid in Path.GetInvalidFileNameChars())
        {
            trimmed = trimmed.Replace(invalid, '_');
        }

        return trimmed.Length == 0 ? "Reference" : trimmed;
    }
}

public sealed record RunHistoryEntry(string Name, string? RouteName, string Path)
{
    public RunHistoryRecord? Load()
    {
        RunHistoryRecord? record = JsonFileStore.Read<RunHistoryRecord>(Path, "run history");
        if (record?.Splits is null || record.Route?.Id == "race") return null;
        if (string.IsNullOrWhiteSpace(record.Name)) record.Name = Name;
        return record;
    }
}
