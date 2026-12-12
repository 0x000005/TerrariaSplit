using System.Globalization;

namespace TerrariaSplit.Statistics;

public sealed record StatisticsRowGroup(IReadOnlyList<StatisticsTableRow> Rows, StatisticsTableRow? Main);

public sealed record StatisticsReport(
    IReadOnlyList<StatisticsTableRow> Rows,
    IReadOnlyList<StatisticsRowGroup> Groups,
    bool ShowPersonalBest,
    bool ShowBestSegment,
    TimeSpan? RunTotal,
    TimeSpan? ReferenceTotal,
    TimeSpan? PersonalBestTotal,
    TimeSpan? SumOfBest)
{
    public static StatisticsReport Build(AppSettings settings, ReferenceSplitSet reference, Dictionary<string, string> values)
    {
        List<StatisticsTableRow> rows = StatisticsTableBuilder.Build(settings, reference, values);
        var groups = new List<StatisticsRowGroup>();
        var pending = new List<StatisticsTableRow>();
        foreach (StatisticsTableRow row in rows)
        {
            pending.Add(row);
            if (row.ConditionRow.IsAttached || row.GroupOffset + 1 < row.GroupRowCount) continue;
            groups.Add(new StatisticsRowGroup(pending, pending[^row.GroupRowCount]));
            pending = [];
        }
        if (pending.Count > 0) groups.Add(new StatisticsRowGroup(pending, null));

        List<RouteGroup> mainGroups = SplitRouteGroups.Build(settings);
        int valid = 0;
        TimeSpan? sum = TimeSpan.Zero;
        foreach (RouteGroup group in mainGroups)
        {
            if (!settings.Comparison.PersonalBestSegmentTimes.TryGetValue(group.Key, out string? text) ||
                !TimeText.TryParse(text, out TimeSpan segment) || segment < TimeSpan.Zero) continue;
            valid++;
            sum = sum is { } current && segment <= TimeSpan.MaxValue - current ? current + segment : null;
        }
        SplitRouteEntry? final = settings.Route.SplitRoute.LastOrDefault(entry => entry.Enabled && !entry.IsAttached);
        TimeSpan? Total(IReadOnlyDictionary<string, string> splits)
        {
            if (final is null) return null;
            if (SplitConditionDataRows.TryGetSplitTime(settings, splits, final.Id, out TimeSpan time)) return time;
            // Some last-run archives store only split-level times.
            return splits.TryGetValue(final.Id, out string? text) && TimeText.TryParse(text, out time) ? time : null;
        }
        return new StatisticsReport(rows, groups, !settings.Comparison.UsePersonalBestAsReferenceTime, valid > 0,
            Total(values), Total(reference.Splits), Total(settings.Comparison.PersonalBestTimes),
            valid > 0 && valid == mainGroups.Count ? sum : null);
    }

    public static string FormatDelta(TimeSpan delta)
    {
        string sign = delta < TimeSpan.Zero ? "-" : "+";
        TimeSpan absolute = delta.Duration();
        return absolute >= TimeSpan.FromMinutes(1)
            ? string.Create(CultureInfo.InvariantCulture, $"{sign}{absolute.Ticks / TimeSpan.TicksPerMinute}:{absolute.Seconds:00}.{absolute.Milliseconds / 10:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{sign}{absolute.Seconds}.{absolute.Milliseconds / 10:00}");
    }
}
