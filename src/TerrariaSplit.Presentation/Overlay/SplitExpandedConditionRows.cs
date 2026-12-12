namespace TerrariaSplit.UI.Rendering;

internal readonly record struct SplitExpandedConditionRow(
    int ConditionIndex,
    SplitCondition Condition,
    TimeSpan? ReferenceTime,
    TimeSpan? CompletionTime);

internal static class SplitExpandedConditionRows
{
    public static IReadOnlyList<SplitExpandedConditionRow> Build(
        AppSettings? settings,
        IReadOnlyList<SplitStatusSnapshot> statuses,
        int statusIndex)
    {
        if (settings?.Route.ExpandSplitDetails != true || statusIndex < 0 || statusIndex >= statuses.Count)
            return [];

        SplitStatusSnapshot status = statuses[statusIndex];
        if (status.Definition.IsAttached || status.IsSkipped || status.IsManuallyCompleted ||
            status.IsCompleted && ShouldCollapseCompletedRows(settings, statuses))
            return [];

        var condition = status.Definition.Condition;
        if (condition.Children is not { Count: > 0 }) return [];
        var facts = SplitConditionDataRows.TimingRows(status.Definition.Id, condition, attached: false);
        if (facts.Count <= 1) return [];
        int required = Math.Clamp(condition.GetRequiredCount(), 1, facts.Count);
        if (required <= 1) return [];

        if (!status.IsCompleted)
        {
            for (int i = 0; i < statusIndex; i++)
            {
                SplitStatusSnapshot previous = statuses[i];
                if (!previous.Definition.IsAttached && !previous.IsCompleted && !previous.IsSkipped) return [];
            }
        }

        var references = ReferenceSplitSetService.GetActiveValues(settings);
        var rows = new List<SplitExpandedConditionRow>(facts.Count);
        int completed = 0;
        for (int i = 0; i < facts.Count; i++)
        {
            var (key, fact) = facts[i];
            TimeSpan? reference = references.TryGetValue(key, out string? value) && TimeText.TryParse(value, out var parsed)
                ? parsed : null;
            TimeSpan? completion = GetCompletionSortTime(status, fact.FactKey);
            if (completion.HasValue) completed++;
            rows.Add(new(i, fact, reference, completion));
        }
        return rows.OrderByDescending(row => row.CompletionTime.HasValue)
            .ThenBy(row => row.CompletionTime)
            .ThenBy(row => row.ReferenceTime ?? TimeSpan.MaxValue)
            .ThenBy(row => row.ConditionIndex)
            .Take(Math.Min(completed + 1, required))
            .ToArray();
    }

    private static bool ShouldCollapseCompletedRows(AppSettings settings, IReadOnlyList<SplitStatusSnapshot> statuses) =>
        settings.Route.CollapseSplitDetailsOnCompletion &&
        (!settings.Route.ShowAllMultiConditionMainGroupsAfterFinalGroup || !SplitDisplayRows.IsFinalGroupComplete(statuses));

    private static TimeSpan? GetCompletionSortTime(SplitStatusSnapshot status, string factKey)
    {
        if (status.TryGetFactCompletionTime(factKey, out TimeSpan time)) return time;
        return status.CompletedFactKeys.Contains(factKey, StringComparer.OrdinalIgnoreCase) ? TimeSpan.Zero : null;
    }
}
