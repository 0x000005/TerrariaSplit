namespace TerrariaSplit.Configuration;

public sealed record SplitConditionDataRow(
    string Key,
    string DisplayName,
    string SplitId,
    string SplitDisplayName,
    SplitCondition Condition,
    int RouteIndex,
    int ConditionIndex,
    bool IsAttached = false);

public readonly record struct SplitTimingRow(string Key, SplitCondition Condition);

public sealed record SplitTimingGroup(string Id, string DisplayName, int RouteIndex, bool IsAttached,
    SplitCondition Condition, IReadOnlyList<SplitTimingRow> Rows)
{
    public bool TryGetTime(IReadOnlyDictionary<string, string> values, out TimeSpan time) =>
        SplitConditionDataRows.TryGetSplitTime(values, Rows, Condition, IsAttached, out time);

    public IEnumerable<SplitConditionDataRow> DisplayRows(string? language)
    {
        for (int index = 0; index < Rows.Count; index++)
        {
            var (key, fact) = Rows[index];
            string name = IsAttached ? DisplayName :
                SplitConditionDataRows.CreateDisplayName(DisplayName, fact, Rows.Count, language);
            yield return new SplitConditionDataRow(key, name, Id, DisplayName,
                fact.Clone(), RouteIndex, IsAttached ? -1 : index, IsAttached);
        }
    }
}

public static class SplitConditionDataRows
{
    public static IReadOnlyList<string> BuildKeys(AppSettings settings) => BuildKeys(settings.Route.SplitRoute);

    public static IReadOnlyList<string> BuildKeys(IEnumerable<SplitRouteEntry> route) =>
        Describe(route).SelectMany(group => group.Rows.Select(row => row.Key)).ToList();

    public static IReadOnlyList<SplitConditionDataRow> Build(AppSettings settings) =>
        Build(settings.Route.SplitRoute, settings.General.Language);

    public static IReadOnlyList<SplitConditionDataRow> Build(IEnumerable<SplitRouteEntry> route, string? language = null) =>
        Describe(route).SelectMany(group => group.DisplayRows(language)).ToList();

    public static IEnumerable<SplitTimingGroup> Describe(IEnumerable<SplitRouteEntry> route)
    {
        int index = 0;
        foreach (SplitRouteEntry entry in route)
        {
            if (!entry.Enabled || string.IsNullOrWhiteSpace(entry.Id)) continue;
            string id = entry.Id.Trim();
            string name = string.IsNullOrWhiteSpace(entry.DisplayName) ? id : entry.DisplayName.Trim();
            var condition = entry.Condition ?? SplitCondition.All([]);
            yield return new SplitTimingGroup(id, name, index++, entry.IsAttached, condition,
                TimingRows(id, condition, entry.IsAttached));
        }
    }

    public static bool TryGetSplitTime(
        AppSettings settings,
        IReadOnlyDictionary<string, string> values,
        SplitDefinition definition,
        out TimeSpan split)
    {
        return TryGetSplitTime(
            values,
            BuildTimingRows(settings.Route.SplitRoute, definition.Id),
            definition.Condition,
            definition.IsAttached,
            out split);
    }

    public static bool TryGetSplitTime(
        AppSettings settings,
        IReadOnlyDictionary<string, string> values,
        string splitId,
        out TimeSpan split)
    {
        split = TimeSpan.Zero;
        SplitRouteEntry? entry = settings.Route.SplitRoute.FirstOrDefault(routeEntry =>
            routeEntry.Enabled &&
            string.Equals(routeEntry.Id, splitId, StringComparison.OrdinalIgnoreCase));
        if (entry is null)
        {
            return false;
        }

        return TryGetSplitTime(
            values,
            TimingRows(entry.Id.Trim(), entry.Condition, entry.IsAttached),
            entry.Condition,
            entry.IsAttached,
            out split);
    }

    public static IEnumerable<SplitConditionDataRow> ForSplit(AppSettings settings, string splitId)
    {
        int index = 0;
        foreach (var entry in settings.Route.SplitRoute)
        {
            if (!entry.Enabled || string.IsNullOrWhiteSpace(entry.Id)) continue;
            if (entry.Id.Trim().Equals(splitId, StringComparison.OrdinalIgnoreCase))
            {
                var group = Describe([entry]).Single() with { RouteIndex = index };
                return group.DisplayRows(settings.General.Language);
            }
            index++;
        }
        return [];
    }

    internal static bool TryGetSplitTime(IReadOnlyDictionary<string, string> values,
        IReadOnlyList<SplitTimingRow> rows, SplitCondition condition, bool isAttached, out TimeSpan split)
    {
        split = TimeSpan.Zero;
        if (rows.Count == 0) return false;
        if (isAttached) return TryGetTime(values, rows[0].Key, out split);
        var factTimes = new Dictionary<string, TimeSpan>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            if (!TryGetTime(values, row.Key, out TimeSpan value)) continue;
            string signature = CreateFactSignature(row.Condition);
            if (!factTimes.TryGetValue(signature, out var earlier) || value < earlier)
                factTimes[signature] = value;
        }
        return TryGetConditionCompletionTime(condition, factTimes, out split);
    }

    private static IReadOnlyList<SplitTimingRow> BuildTimingRows(
        IEnumerable<SplitRouteEntry> route,
        string splitId)
    {
        SplitRouteEntry? entry = route.FirstOrDefault(e => e.Enabled &&
            string.Equals(e.Id?.Trim(), splitId, StringComparison.OrdinalIgnoreCase));
        return entry is null ? [] : TimingRows(splitId, entry.Condition, entry.IsAttached);
    }

    public static IReadOnlyList<SplitTimingRow> TimingRows(string splitId, SplitCondition? condition, bool attached)
    {
        condition ??= SplitCondition.All([]);
        if (attached) return [new(CreateCompletedSplitKey(splitId), condition)];
        var rows = new List<SplitTimingRow>();
        var seenKeys = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (SplitCondition fact in condition.GetFactConditions())
        {
            string baseKey = CreateBaseKey(splitId, fact);
            int occurrence = seenKeys.GetValueOrDefault(baseKey) + 1;
            seenKeys[baseKey] = occurrence;
            rows.Add(new(occurrence == 1 ? baseKey : $"{baseKey}:{occurrence}", fact));
        }
        return rows;
    }

    public static Dictionary<string, string> RecordedTimes(
        IEnumerable<SplitStatusSnapshot> statuses, bool includeSplitTotals)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (SplitStatusSnapshot status in statuses)
        {
            if (status.IsSkipped || (!includeSplitTotals && status.Time is null)) continue;
            SplitDefinition split = status.Definition;
            string? total = status.Time is TimeSpan time ? TimeText.FormatRecord(time) : null;
            if (includeSplitTotals && total is not null) values[split.Id] = total;
            var rows = TimingRows(split.Id, split.Condition, split.IsAttached);
            foreach (var row in rows)
            {
                if (split.IsAttached)
                {
                    if (total is not null) values[row.Key] = total;
                }
                else if (status.TryGetFactCompletionTime(row.Condition.FactKey, out var observed))
                    values[row.Key] = TimeText.FormatRecord(observed);
                else if (total is not null && (rows.Count == 1 ||
                    status.CompletedFactKeys.Contains(row.Condition.FactKey, StringComparer.OrdinalIgnoreCase)))
                    values[row.Key] = total;
            }
        }
        return values;
    }

    private static bool TryGetTime(
        IReadOnlyDictionary<string, string> values,
        string key,
        out TimeSpan split)
    {
        split = TimeSpan.Zero;
        return values.TryGetValue(key, out string? value) &&
            TimeText.TryParse(value, out split);
    }

    private static string CreateBaseKey(string splitId, SplitCondition fact)
    {
        string suffix = Sanitize(CreateFactSignature(fact));
        return $"condition:{splitId}:{suffix}";
    }

    private static string CreateFactSignature(SplitCondition fact)
    {
        string factKey = NormalizeItemFactKey(fact.FactKey);
        return $"{factKey}:{SplitFactComparison.Normalize(fact.Comparison)}:{Math.Max(1, fact.Value)}";
    }

    private static string CreateCompletedSplitKey(string splitId)
    {
        return $"condition:{splitId}:complete";
    }

    private static string NormalizeItemFactKey(string factKey)
    {
        return SplitCatalog.TryParseItemOwnedCountFactKey(factKey, out int itemId)
            ? SplitCatalog.CreateItemEverOwnedFactKey(itemId)
            : factKey;
    }

    private static string Sanitize(string value)
    {
        string normalized = new(value
            .Select(ch => char.IsLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : '-')
            .ToArray());
        return normalized.Trim('-');
    }

    internal static string CreateDisplayName(string splitDisplayName, SplitCondition fact, int conditionCount, string? language)
    {
        string factName = SplitTargetDisplayNames.FormatFact(fact, language);
        return conditionCount == 1 && string.Equals(splitDisplayName, factName, StringComparison.OrdinalIgnoreCase)
            ? factName
            : $"{splitDisplayName}：{factName}";
    }

    private static bool TryGetConditionCompletionTime(
        SplitCondition condition,
        IReadOnlyDictionary<string, TimeSpan> factTimes,
        out TimeSpan time)
    {
        time = TimeSpan.Zero;
        string kind = SplitConditionKind.Normalize(condition.Kind);
        if (kind == SplitConditionKind.Fact)
        {
            return factTimes.TryGetValue(CreateFactSignature(condition), out time);
        }

        List<TimeSpan> childTimes = new();
        IReadOnlyList<SplitCondition> children = condition.Children ?? [];
        foreach (SplitCondition child in children)
        {
            if (TryGetConditionCompletionTime(child, factTimes, out TimeSpan childTime))
            {
                childTimes.Add(childTime);
            }
        }

        if (kind == SplitConditionKind.All)
        {
            if (childTimes.Count != children.Count || childTimes.Count == 0)
            {
                return false;
            }

            time = childTimes.Max();
            return true;
        }

        int requiredCount = kind == SplitConditionKind.AtLeast
            ? Math.Max(1, condition.Value)
            : 1;
        if (childTimes.Count < requiredCount)
        {
            return false;
        }

        time = childTimes
            .OrderBy(value => value)
            .ElementAt(requiredCount - 1);
        return true;
    }
}
