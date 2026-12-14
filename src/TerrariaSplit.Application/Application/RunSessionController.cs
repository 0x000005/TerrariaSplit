namespace TerrariaSplit.Application;

internal sealed class RunLifecycleController
{
    private readonly RunFinalizer runFinalizer = new();
    private bool runStatsRecorded;
    private RecordRunStatisticsEffect? pendingArchive;
    private readonly HashSet<RecordRunStatisticsEffect> failedArchives = new(ReferenceEqualityComparer.Instance);
    private long nextPersonalBestPlanId;
    private AppSettings? runBaseline;
    private bool raceRun;

    public void MarkRunStarted(AppSettings settings, bool isRace = false)
    {
        pendingArchive = null;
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
        bool shouldRecordStatistics = !runStatsRecorded && pendingArchive is null;
        pendingArchive = null;
        if (!recordStats || (runBaseline is null ? isRace : raceRun) || routeSettings.Route.ActiveRouteId == "race")
        {
            runStatsRecorded = false;
            runBaseline = null;
            raceRun = false;
            return RunFinalizationRequest.None;
        }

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

    public RecordRunStatisticsEffect? CaptureRunStatisticsOnce(
        AppSettings settings, IReadOnlyList<SplitStatusSnapshot> statuses, bool isRace = false)
    {
        if (pendingArchive is not null || runStatsRecorded || (runBaseline is null ? isRace : raceRun))
        {
            return null;
        }

        return pendingArchive = new([.. statuses], settings.Route.ActiveRouteId, RunHistorySnapshot.Capture(settings));
    }

    public ApplicationUpdate ArchiveResult(RunStatisticsResultSystemEvent result)
    {
        if (!result.Saved) failedArchives.Add(result.Request);
        else
        {
            failedArchives.Remove(result.Request);
            if (ReferenceEquals(pendingArchive, result.Request))
            {
                pendingArchive = null;
                runStatsRecorded = true;
            }
        }
        return ApplicationUpdate.Empty;
    }

    public IEnumerable<RecordRunStatisticsEffect> FailedArchives => failedArchives;
}

internal sealed record RunFinalizationRequest(
    IReadOnlyList<SplitStatusSnapshot> Statistics,
    PersonalBestFinalizationPlan? PersonalBestPlan,
    string RouteId = "",
    RunHistoryRoute? HistoryRoute = null)
{
    public static RunFinalizationRequest None { get; } = new([], null);
}
