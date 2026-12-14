using System.Diagnostics;
using Microsoft.Extensions.Logging;
using TerrariaSplit.Compatibility;
using TerrariaSplit.Configuration;
using TerrariaSplit.Infrastructure;
using TerrariaSplit.Terraria.WorldGeneration;

namespace TerrariaSplit.Terraria.Automation;

internal class WorldSeedFilterEngine : IDisposable
{
    private readonly Lazy<WorldFilterNativeClient> nativeClient;
    private readonly bool parallelCandidates;
    private bool disposed;

    public WorldSeedFilterEngine(
        Func<WorldFilterNativeClient> createNativeClient,
        bool parallelCandidates = false)
    {
        this.parallelCandidates = parallelCandidates;
        nativeClient = new Lazy<WorldFilterNativeClient>(createNativeClient);
    }

    public static bool IsEnabledFor(AutoCreateWorldSettings settings)
    {
        return IsJudgeFilterEnabled(settings);
    }

    public static bool IsJudgeFilterEnabled(AutoCreateWorldSettings settings) => WorldFilterRequest.IsEnabled(settings);

    public async Task<IReadOnlyList<WorldSeedFilterPrediction>> EvaluateBatchAsync(
        AutoCreateWorldSettings settings,
        IReadOnlyList<string> seedTexts,
        TerrariaResourceJudgeVersion judgeVersion,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(seedTexts);

        if (!parallelCandidates)
        {
            var results = new List<WorldSeedFilterPrediction>(seedTexts.Count);
            foreach (string seed in seedTexts)
                results.Add(await EvaluateAsync(settings, seed, judgeVersion, cancellationToken).ConfigureAwait(false));
            return results;
        }

        var tasks = new Task<WorldSeedFilterPrediction>[seedTexts.Count];
        for (int index = 0; index < seedTexts.Count; index++)
        {
            string seedText = seedTexts[index];
            tasks[index] = EvaluateAsync(settings, seedText, judgeVersion, cancellationToken);
        }

        return await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    public async Task<WorldSeedFilterPrediction> EvaluateAsync(
        AutoCreateWorldSettings settings, string seedText,
        TerrariaResourceJudgeVersion judgeVersion, CancellationToken cancellationToken)
    {
        // Copied seeds prepend secret tokens; only the visible seed reaches diagnostics and the judge.
        seedText = seedText[(seedText.LastIndexOf('|') + 1)..].Trim();
        if (!AppLog.For("Filter").IsEnabled(LogLevel.Debug))
            return await EvaluateCoreAsync(settings, seedText, judgeVersion, cancellationToken).ConfigureAwait(false);
        using var candidate = AppLog.For("Filter").BeginScope(new Dictionary<string, object?>
        {
            ["candidateId"] = Guid.NewGuid().ToString("N"), ["seed"] = seedText
        });
        string? traceId = AppLog.OperationId;
        var clock = Stopwatch.StartNew();
        AppLog.Debug("candidate.start", new { traceId, seedText, judgeVersion,
            settings.WorldDifficulty, settings.WorldSize, settings.EnableSeedFiltering, parallelCandidates,
            requestedThreads = parallelCandidates ? 1 : 0 });
        try
        {
            var result = await EvaluateCoreAsync(settings, seedText, judgeVersion, cancellationToken).ConfigureAwait(false);
            AppLog.Debug("candidate.end", new { traceId, seedText, elapsedMs = clock.Elapsed.TotalMilliseconds,
                result.Kind, result.Detail });
            return result;
        }
        catch (Exception ex)
        {
            AppLog.Debug("candidate.error", new { traceId, seedText,
                elapsedMs = clock.Elapsed.TotalMilliseconds, cancelled = cancellationToken.IsCancellationRequested,
                error = ex.ToString() });
            throw;
        }
    }

    private async Task<WorldSeedFilterPrediction> EvaluateCoreAsync(
        AutoCreateWorldSettings settings,
        string seedText,
        TerrariaResourceJudgeVersion judgeVersion,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        bool judgeEnabled = IsJudgeFilterEnabled(settings);
        cancellationToken.ThrowIfCancellationRequested();
        if (!judgeEnabled)
        {
            return WorldSeedFilterPrediction.Accepted(
                "filters disabled",
                judge: null);
        }

        string? unsupported = UnsupportedJudgeScope(settings);
        if (unsupported is not null)
        {
            return WorldSeedFilterPrediction.Unavailable(
                unsupported);
        }

        ResourceJudgeGameMode gameMode = WorldFilterRequest.ResolveGameMode(settings.WorldDifficulty);
        ResourceJudgeResult judge;
        try
        {
            judge = await nativeClient.Value.AnalyzeAsync(
                seedText,
                gameMode,
                cancellationToken,
                RequestedRequirements(settings, judgeVersion),
                threads: parallelCandidates ? 1 : 0).ConfigureAwait(false);
        }
        catch (Exception ex)
            when (ex is TimeoutException ||
                ex is IOException and not FileNotFoundException)
        {
            AppLog.ForSource().LogWarning(ex, "A candidate was skipped after a transient resource judge failure. Seed={Seed}", seedText);
            return WorldSeedFilterPrediction.CandidateFailure(
                $"seed judge transient failure; skip seed; seed={seedText}, " +
                $"mode={gameMode}: {ex.Message}",
                judge: null);
        }
        catch (Exception ex)
            when (ex is FileNotFoundException or InvalidDataException or InvalidOperationException or
                ArgumentException or DllNotFoundException or EntryPointNotFoundException or
                BadImageFormatException or PlatformNotSupportedException)
        {
            return WorldSeedFilterPrediction.Unavailable(
                $"seed judge unavailable; seed={seedText}, mode={gameMode}: " +
                ex.Message);
        }

        if (!judge.Complete)
        {
            string detail =
                $"seed judge status {judge.Status}; seed={seedText}, mode={gameMode}: " +
                judge.Detail;
            if (IsCandidateFailure(judge.Status))
            {
                AppLog.Event(LogLevel.Warning, "Filter", "candidate.skipped", new { seedText, judge.Status, judge.Detail });
                return WorldSeedFilterPrediction.CandidateFailure(
                    detail,
                    judge);
            }

            return IsCandidateRejection(judge.Status)
                ? WorldSeedFilterPrediction.Rejected(
                    "seed judge skipped candidate; " + detail,
                    judge)
                : WorldSeedFilterPrediction.Unavailable(
                    detail,
                    judge);
        }

        return judge.Decision == ResourceJudgeDecision.Accepted
            ? WorldSeedFilterPrediction.Accepted(judge.Reason!, judge)
            : WorldSeedFilterPrediction.Rejected(judge.Reason!, judge);
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
    }

    internal static ResourceJudgeRequirements RequestedRequirements(AutoCreateWorldSettings settings,
        TerrariaResourceJudgeVersion judgeVersion = TerrariaResourceJudgeVersion.Version1461) =>
        WorldFilterRequest.FromSettings(settings, judgeVersion);

    private static string? UnsupportedJudgeScope(AutoCreateWorldSettings settings)
    {
        if (AutoCreateWorldEvil.Normalize(settings.WorldEvil) == AutoCreateWorldEvil.Random)
        {
            return "Random world evil must be resolved before seed evaluation.";
        }
        return null;
    }

    private static bool IsCandidateRejection(ResourceJudgeStatus status)
    {
        return status is ResourceJudgeStatus.InvalidSeed or
            ResourceJudgeStatus.SpecialSeedUnsupported;
    }

    private static bool IsCandidateFailure(ResourceJudgeStatus status)
    {
        return status == ResourceJudgeStatus.GenerationFailed;
    }

}

internal enum WorldSeedFilterPredictionKind
{
    Accepted,
    Rejected,
    CandidateFailure,
    Unavailable
}

internal readonly record struct WorldSeedFilterPrediction(
    WorldSeedFilterPredictionKind Kind,
    string Detail,
    ResourceJudgeResult? Judge)
{
    public bool CanUsePrediction =>
        Kind != WorldSeedFilterPredictionKind.Unavailable;

    public bool AcceptSeed => Kind == WorldSeedFilterPredictionKind.Accepted;

    public bool IsCandidateFailure =>
        Kind == WorldSeedFilterPredictionKind.CandidateFailure;

    public bool IsFatal => Kind == WorldSeedFilterPredictionKind.Unavailable;

    public static WorldSeedFilterPrediction Accepted(
        string detail,
        ResourceJudgeResult? judge) =>
        new(
            WorldSeedFilterPredictionKind.Accepted,
            detail,
            judge);

    public static WorldSeedFilterPrediction Rejected(
        string detail,
        ResourceJudgeResult? judge) =>
        new(
            WorldSeedFilterPredictionKind.Rejected,
            detail,
            judge);

    public static WorldSeedFilterPrediction CandidateFailure(
        string detail,
        ResourceJudgeResult? judge) =>
        new(
            WorldSeedFilterPredictionKind.CandidateFailure,
            detail,
            judge);

    public static WorldSeedFilterPrediction Unavailable(
        string detail,
        ResourceJudgeResult? judge = null) =>
        new(
            WorldSeedFilterPredictionKind.Unavailable,
            detail,
            judge);
}

internal sealed record SeedBatch<T>(bool Available, IReadOnlyList<T> Accepted, string Diagnostic,
    int ConsecutiveCandidateFailures = 0);

internal static class WorldSeedFilterFailurePolicy
{
    public const int MaximumConsecutiveCandidateFailures = 3;

    // Always count failures in candidate order, regardless of worker completion order.
    public static SeedBatch<T> Classify<T>(int count, int initialFailures,
        Func<int, WorldSeedFilterPrediction> resultAt, Func<int, T> accept)
    {
        int failures = Math.Max(0, initialFailures);
        var accepted = new List<T>();
        string detail = "No seeds were supplied.";
        for (int i = 0; i < count; i++)
        {
            var result = resultAt(i);
            detail = result.Detail;
            failures = Advance(failures, result);
            if (result.IsFatal || ShouldStop(failures))
                return new(false, [], result.IsFatal ? detail : FormatLimitReached(failures, result), failures);
            if (result.AcceptSeed) accepted.Add(accept(i));
        }
        return new(true, accepted, detail, failures);
    }

    public static int Advance(
        int consecutiveCandidateFailures,
        WorldSeedFilterPrediction prediction)
    {
        return Advance(consecutiveCandidateFailures, prediction.IsCandidateFailure);
    }

    public static int Advance(int consecutiveCandidateFailures, bool candidateFailure) =>
        candidateFailure ? consecutiveCandidateFailures + 1 : 0;

    public static bool ShouldStop(int consecutiveCandidateFailures)
    {
        return consecutiveCandidateFailures >=
            MaximumConsecutiveCandidateFailures;
    }

    public static string FormatLimitReached(
        int consecutiveCandidateFailures,
        WorldSeedFilterPrediction prediction)
    {
        return FormatLimitReached(consecutiveCandidateFailures, prediction.Detail);
    }

    public static string FormatLimitReached(int consecutiveCandidateFailures, string detail) =>
        $"World seed filtering stopped after {consecutiveCandidateFailures} " +
        $"consecutive candidate generation failures. Last failure: {detail}";
}
