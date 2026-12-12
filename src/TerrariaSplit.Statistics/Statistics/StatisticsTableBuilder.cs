namespace TerrariaSplit.Statistics;

public static class StatisticsTableBuilder
{
    public static List<StatisticsTableRow> Build(AppSettings settings, RunStats stats)
    {
        return Build(
            settings,
            ReferenceSplitSetService.GetActiveReferenceSet(settings),
            stats.LastRunSplits);
    }

    public static List<StatisticsTableRow> Build(
        AppSettings settings,
        ReferenceSplitSet referenceTimeSet,
        Dictionary<string, string> personalSplits)
    {
        var rows = new List<StatisticsTableRow>();
        TimeSpan? previousReference = TimeSpan.Zero;
        TimeSpan? previousPersonal = TimeSpan.Zero;
        foreach (var group in SplitConditionDataRows.Describe(settings.Route.SplitRoute))
        {
            string reference = group.IsAttached ? "--" : FormatSegment(referenceTimeSet.Splits, group, ref previousReference);
            string personal = group.IsAttached ? "--" : FormatSegment(personalSplits, group, ref previousPersonal);
            string bestSegment = group.IsAttached ? "--" : GetValue(settings.Comparison.PersonalBestSegmentTimes, group.Id);
            int offset = 0;
            foreach (var row in group.DisplayRows(settings.General.Language))
            {
                rows.Add(new StatisticsTableRow(row, GetValue(referenceTimeSet.Splits, row.Key),
                    group.Rows.Count == 1 ? GetConditionOrSplitValue(personalSplits, row) : GetValue(personalSplits, row.Key),
                    reference, personal, GetValue(settings.Comparison.PersonalBestTimes, row.Key), bestSegment,
                    group.Rows.Count, offset++));
            }
        }
        return rows;
    }

    private static string FormatSegment(Dictionary<string, string> values, SplitTimingGroup group, ref TimeSpan? previous)
    {
        if (!group.TryGetTime(values, out var split) && !TryGetTime(values, group.Id, out split))
        {
            previous = null;
            return "--";
        }
        var baseline = previous;
        var current = TimeText.ToRecordPrecision(split);
        previous = current;
        return baseline is TimeSpan start && current >= start ? TimeText.FormatRecord(current - start) : "--";
    }

    private static bool TryGetTime(Dictionary<string, string> values, string splitId, out TimeSpan split)
    {
        split = TimeSpan.Zero;
        return values.TryGetValue(splitId, out string? value) &&
            TimeText.TryParse(value, out split);
    }

    private static string GetValue(Dictionary<string, string> values, string id)
    {
        return values.TryGetValue(id, out string? value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : "--";
    }

    private static string GetConditionOrSplitValue(
        Dictionary<string, string> values,
        SplitConditionDataRow conditionRow)
    {
        string value = GetValue(values, conditionRow.Key);
        return value != "--"
            ? value
            : GetValue(values, conditionRow.SplitId);
    }
}
