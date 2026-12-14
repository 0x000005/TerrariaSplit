namespace TerrariaSplit.UI.Settings;

internal static class ComparisonTimeEditor
{
    public static bool TryAddReferenceSet(AppSettings draft, string? input, out string name, out string error)
    {
        name = input?.Trim() ?? string.Empty;
        var sets = draft.Comparison.ReferenceSplitSets;
        if (!RoutePresetService.IsValidName(name) ||
            sets.Select(set => set.Name).Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            error = Localizer.Get("Enter a valid, unique set name.", draft);
            return false;
        }

        sets.Add(ReferenceSplitSetService.CreateReferenceSet(name, keys: SplitConditionDataRows.BuildKeys(draft)));
        error = string.Empty;
        return true;
    }

    public static IEnumerable<(string Key, string Name)> Rows(AppSettings settings, bool segments) =>
        segments
            ? SplitRouteGroups.Build(settings).Select(group => (group.Key, group.DisplayName))
            : SplitConditionDataRows.Build(settings).Select(row => (row.Key, row.DisplayName));

    public static string NormalizeText(string? text)
    {
        TryNormalize(text, out string value);
        return value;
    }

    private static bool TryNormalize(string? text, out string value)
    {
        value = text?.Trim() ?? string.Empty;
        if (value == "--") value = string.Empty;
        if (value.Length == 0) return true;
        if (!TimeText.TryParse(value, out TimeSpan parsed) || parsed < TimeSpan.Zero) return false;
        value = TimeText.FormatRecord(parsed);
        return true;
    }

    public static void StoreDraft(AppSettings settings, Dictionary<string, string> values,
        IEnumerable<(string Key, string? Text)> rows, bool segments)
    {
        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, text) in rows)
        {
            string value = NormalizeText(text);
            if (value != NormalizeText(values.GetValueOrDefault(key))) changed.Add(key);
            if (value.Length == 0) values.Remove(key);
            else values[key] = value;
        }
        if (segments || changed.Count == 0) return;
        foreach (var group in SplitConditionDataRows.Describe(settings.Route.SplitRoute))
            if (group.Rows.Any(row => changed.Contains(row.Key))) values.Remove(group.Id);
    }

    public static bool TryRead(AppSettings settings, IReadOnlyDictionary<string, string>? baseline,
        IEnumerable<(string Key, string Name, string? Text)> rows, bool segments,
        out Dictionary<string, string> values, out string error)
    {
        values = baseline is null ? new(StringComparer.OrdinalIgnoreCase) : new(baseline, StringComparer.OrdinalIgnoreCase);
        var accepted = new List<(string Key, string? Text)>();
        foreach ((string key, string name, string? text) in rows)
        {
            if (!TryNormalize(text, out string value))
            {
                error = string.Format(Localizer.Get("Invalid time for {0}: {1}", settings), name, value);
                return false;
            }
            accepted.Add((key, value));
        }
        StoreDraft(settings, values, accepted, segments);
        if (!segments)
        {
            TimeSpan previous = TimeSpan.Zero;
            foreach (var group in SplitConditionDataRows.Describe(settings.Route.SplitRoute))
            {
                if (group.IsAttached || !group.TryGetTime(values, out TimeSpan time)) continue;
                if (time < previous)
                {
                    error = Localizer.Get("Cumulative times must follow route order.", settings);
                    return false;
                }
                previous = time;
            }
        }
        error = string.Empty;
        return true;
    }
}
