namespace TerrariaSplit.Storage;

public sealed class RunStatsRepository
{
    private readonly SplitTimeSetRepository splitTimeSets;

    public RunStatsRepository(SplitTimeSetRepository? splitTimeSets = null)
    {
        this.splitTimeSets = splitTimeSets ?? new SplitTimeSetRepository();
    }

    public RunStats Load(string routeId = "")
    {
        return new RunStats
        {
            LastRunSplits = (string.IsNullOrEmpty(routeId) ? splitTimeSets : splitTimeSets.ForRoute(routeId)).LoadLatestLastRun()
        };
    }

    public void RecordRun(IReadOnlyList<SplitStatusSnapshot> statuses, string routeId = "", RunHistoryRoute? route = null)
    {
        if (routeId == "race" || route?.Id == "race")
        {
            return;
        }

        var lastRunSplits = SplitConditionDataRows.RecordedTimes(statuses, includeSplitTotals: true);
        if (lastRunSplits.Count == 0) return;
        var lastCompleted = statuses.LastOrDefault(status => status.Time.HasValue && !status.IsSkipped);
        string? name = lastCompleted?.Definition.DisplayName;
        TimeSpan? elapsed = lastCompleted?.Time;
        if (lastCompleted is null)
        {
            foreach (var status in statuses.Where(status => !status.IsSkipped))
            foreach (var condition in status.Definition.Condition.GetFactConditions())
            {
                if (!status.TryGetConditionTime(condition, out var observed) || observed < elapsed) continue;
                name = SplitTargetDisplayNames.FormatFact(condition, null);
                elapsed = observed;
            }
        }

        (string.IsNullOrEmpty(routeId) ? splitTimeSets : splitTimeSets.ForRoute(routeId))
            .SaveLastRun(lastRunSplits, name, elapsed, route);
    }
}
