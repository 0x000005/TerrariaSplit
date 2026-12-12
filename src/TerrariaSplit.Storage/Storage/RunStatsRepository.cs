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
        if (routeId == "race" || route?.Id == "race" || !statuses.Any(status => status.Time is not null))
        {
            return;
        }

        var lastRunSplits = SplitConditionDataRows.RecordedTimes(statuses, includeSplitTotals: true);
        if (lastRunSplits.Count == 0) return;
        var lastCompleted = statuses.Last(status => status.Time.HasValue && !status.IsSkipped);

        (string.IsNullOrEmpty(routeId) ? splitTimeSets : splitTimeSets.ForRoute(routeId))
            .SaveLastRun(lastRunSplits, lastCompleted?.Definition.DisplayName, lastCompleted?.Time, route);
    }
}
