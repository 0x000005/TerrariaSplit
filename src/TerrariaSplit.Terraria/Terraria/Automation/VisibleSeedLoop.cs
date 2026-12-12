using TerrariaSplit.Compatibility;

namespace TerrariaSplit.Terraria.Automation;

internal interface IVisibleSeedRandomizer
{
    Task<bool> RandomizeVisibleSeedAsync(int attempt, CancellationToken cancellationToken);
}

internal interface IVisibleSeedReader
{
    string? ReadCurrentSeed();

    Task<VisibleSeedReadResult> WaitForSeedAfterRandomizeAsync(
        string? previousSeedText,
        CancellationToken cancellationToken);
}

internal sealed class VisibleSeedLoop
{
    private const int MaxConsecutiveSeedReadFailures = 3;

    private readonly WorldSeedFilterEvaluator evaluator;
    private readonly Action<string> logInfo;
    private long lastProgressTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();

    private void ReportProgress(int attempts)
    {
        if (System.Diagnostics.Stopwatch.GetElapsedTime(lastProgressTimestamp) < TimeSpan.FromSeconds(5)) return;
        lastProgressTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
        AppLog.Event(LogLevel.Information, "Filter", "filter.progress", new { attempts });
    }

    public VisibleSeedLoop(
        WorldSeedFilterEvaluator evaluator,
        Action<string> logInfo)
    {
        this.evaluator = evaluator;
        this.logInfo = logInfo;
    }

    public async Task<VisibleSeedLoopResult> RunAsync(
        AutoCreateWorldSettings settings,
        TerrariaMenuProfile menuProfile,
        IVisibleSeedRandomizer randomizer,
        IVisibleSeedReader seedReader,
        CancellationToken cancellationToken)
    {
        TerrariaFeatureMatch capability = TerrariaFeatureCatalog.Resolve(TerrariaFeature.SeedFiltering, menuProfile.GameVersion);
        if (!capability.CanAttempt)
            return new VisibleSeedLoopResult(VisibleSeedLoopStatus.RequiredPredictionUnavailable, 0, null, capability.Diagnostic);
        TerrariaResourceJudgeVersion judgeVersion = TerrariaResourceJudgeBuilds.ForGameVersion(menuProfile.GameVersion).Version;
        int attempt = 0;
        int consecutiveCandidateFailures = 0;
        int consecutiveSeedReadFailures = 0;
        string? lastVisibleSeed = null;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            attempt++;
            ReportProgress(attempt);
            string? seedBeforeRandomize = seedReader.ReadCurrentSeed() ?? lastVisibleSeed;

            if (!await randomizer.RandomizeVisibleSeedAsync(attempt, cancellationToken))
            {
                return new VisibleSeedLoopResult(
                    VisibleSeedLoopStatus.RandomizeFailed,
                    attempt,
                    AcceptedSeed: null,
                    Detail: "Visible seed randomize click failed.");
            }

            VisibleSeedReadResult readResult =
                await seedReader.WaitForSeedAfterRandomizeAsync(
                    seedBeforeRandomize,
                    cancellationToken);
            if (!readResult.Success)
            {
                consecutiveSeedReadFailures++;
                string detail =
                    $"No new visible seed was observed after randomize. previousSeed={seedBeforeRandomize ?? "unknown"}, " +
                    $"lastSeed={readResult.LastSeedText}, lastStatus={readResult.LastStatus}, readAttempts={readResult.ReadAttempts}, " +
                    $"consecutiveFailures={consecutiveSeedReadFailures}.";
                if (consecutiveSeedReadFailures >= MaxConsecutiveSeedReadFailures)
                {
                    logInfo("Seed filtering stopped because the visible seed could not be verified: " + detail);
                    return new VisibleSeedLoopResult(
                        VisibleSeedLoopStatus.SeedReadFailed,
                        attempt,
                        AcceptedSeed: null,
                        detail);
                }

                logInfo("Seed filtering will retry: " + detail);
                continue;
            }

            consecutiveSeedReadFailures = 0;
            lastVisibleSeed = readResult.SeedText;
            WorldSeedFilterPrediction prediction = await evaluator.EvaluateAsync(
                settings,
                readResult.SeedText,
                judgeVersion,
                cancellationToken);
            consecutiveCandidateFailures =
                WorldSeedFilterFailurePolicy.Advance(
                    consecutiveCandidateFailures,
                    prediction);
            if (prediction.IsCandidateFailure)
            {
                logInfo(
                    $"World seed filter skipped seed {readResult.SeedText} " +
                    $"after a generation failure: {prediction.Detail}");
                if (WorldSeedFilterFailurePolicy.ShouldStop(
                        consecutiveCandidateFailures))
                {
                    return new VisibleSeedLoopResult(
                        VisibleSeedLoopStatus.CandidateFailuresExceeded,
                        attempt,
                        AcceptedSeed: null,
                        WorldSeedFilterFailurePolicy.FormatLimitReached(
                            consecutiveCandidateFailures,
                            prediction));
                }

                continue;
            }

            if (!prediction.CanUsePrediction)
            {
                string detail =
                    $"Seed {readResult.SeedText} could not be predicted: {prediction.Detail}.";
                logInfo("World seed filter unavailable: " + detail);
                return new VisibleSeedLoopResult(
                    VisibleSeedLoopStatus.RequiredPredictionUnavailable,
                    attempt,
                    AcceptedSeed: null,
                    detail);
            }

            if (prediction.AcceptSeed)
            {
                logInfo(
                    $"World seed filter accepted seed {readResult.SeedText}: " +
                    $"attempts={attempt}, readAttempts={readResult.ReadAttempts}, " +
                    $"detail={prediction.Detail}.");
                return new VisibleSeedLoopResult(
                    VisibleSeedLoopStatus.Accepted,
                    attempt,
                    readResult.SeedText,
                    "accepted");
            }

            logInfo(
                $"World seed filter rejected seed {readResult.SeedText}: " +
                $"attempt={attempt}, readAttempts={readResult.ReadAttempts}, " +
                $"detail={prediction.Detail}.");
        }
    }

}

internal enum VisibleSeedLoopStatus
{
    Accepted,
    RandomizeFailed,
    SeedReadFailed,
    RequiredPredictionUnavailable,
    CandidateFailuresExceeded,
}

internal readonly record struct VisibleSeedLoopResult(
    VisibleSeedLoopStatus Status,
    int Attempts,
    string? AcceptedSeed,
    string Detail)
{
    public bool Accepted => Status == VisibleSeedLoopStatus.Accepted;
}

internal readonly record struct VisibleSeedReadResult(
    bool Success,
    string SeedText,
    TerrariaWorldCreationSeedStatus LastStatus,
    int ReadAttempts,
    string LastSeedText)
{
    public static VisibleSeedReadResult FromSeed(string seedText, int readAttempts) =>
        new(true, seedText, TerrariaWorldCreationSeedStatus.Seed, readAttempts, seedText);

    public static VisibleSeedReadResult Failed(
        TerrariaWorldCreationSeedStatus lastStatus,
        int readAttempts,
        string lastSeedText) =>
        new(false, string.Empty, lastStatus, readAttempts, lastSeedText);
}
