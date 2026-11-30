namespace TerrariaSplit.Application;

internal sealed class RunLifecycleController
{
    private readonly RunFinalizer runFinalizer = new();
    private bool runStatsRecorded;
    private long nextPersonalBestPlanId;
    private AppSettings? runBaseline;
    private bool raceRun;

    public void MarkRunStarted(AppSettings settings, bool isRace = false)
    {
        runStatsRecorded = false;
        runBaseline = AppSettingsCloner.Clone(settings);
        raceRun = isRace || settings.Route.ActiveRouteId == "race";
    }

    public RunFinalizationRequest Reset(
        AppSettings settings,
        IReadOnlyList<SplitStatusSnapshot> statuses,
        bool recordStats, bool isRace = false)
    {
        return Reset(settings, settings, statuses, recordStats, isRace);
    }

    public RunFinalizationRequest Reset(
        AppSettings routeSettings,
        AppSettings updateTargetSettings,
        IReadOnlyList<SplitStatusSnapshot> statuses,
        bool recordStats, bool isRace = false)
    {
        if (!recordStats || isRace || raceRun || routeSettings.Route.ActiveRouteId == "race")
        {
            runStatsRecorded = false;
            runBaseline = null;
            raceRun = false;
            return RunFinalizationRequest.None;
        }

        bool shouldRecordStatistics = !runStatsRecorded;
        runStatsRecorded = true;
        AppSettings baseline = runBaseline ?? updateTargetSettings;
        baseline.Comparison.AutoUpdatePersonalBestData = updateTargetSettings.Comparison.AutoUpdatePersonalBestData;
        baseline.Comparison.AskBeforeUpdatingPersonalBestData = updateTargetSettings.Comparison.AskBeforeUpdatingPersonalBestData;
        PersonalBestFinalizationPlan? personalBestPlan = runFinalizer.CreatePersonalBestPlan(
            ++nextPersonalBestPlanId,
            routeSettings,
            baseline,
            statuses);

        runStatsRecorded = false;
        runBaseline = null;
        return new RunFinalizationRequest(
            shouldRecordStatistics ? [.. statuses] : [],
            personalBestPlan,
            routeSettings.Route.ActiveRouteId,
            RunHistorySnapshot.Capture(routeSettings));
    }

    public IReadOnlyList<SplitStatusSnapshot>? CaptureRunStatisticsOnce(
        IReadOnlyList<SplitStatusSnapshot> statuses, bool isRace = false)
    {
        if (runStatsRecorded || isRace || raceRun)
        {
            return null;
        }

        runStatsRecorded = true;
        return [.. statuses];
    }
}

internal sealed record RunFinalizationRequest(
    IReadOnlyList<SplitStatusSnapshot> Statistics,
    PersonalBestFinalizationPlan? PersonalBestPlan,
    string RouteId = "",
    RunHistoryRoute? HistoryRoute = null)
{
    public static RunFinalizationRequest None { get; } = new([], null);
}
