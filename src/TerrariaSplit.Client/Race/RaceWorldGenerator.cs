using Microsoft.Extensions.Logging;
using TerrariaSplit.Race.Client;
using TerrariaSplit.Race.Contracts;
using TerrariaSplit.Terraria.Automation;
using TerrariaSplit.Terraria.WorldGeneration;

namespace TerrariaSplit.UI;

/// <summary>Runs the same candidate policy for both desktop hosts and the in-game menu.</summary>
internal sealed class RaceWorldGenerator(
    ITerrariaRaceWorldGenerationService service, RaceWorldFileWorkspace files, ILogger logger) : IDisposable
{
    private const int MaxCandidates = 250_000;

    public async Task<RacePanelWorldGenerationResult> GenerateAsync(
        RaceWorldSettings options, string? fixedSeed, string language, IProgress<int> progress, CancellationToken token)
    {
        options = RaceWorldSettingsFactory.ResolveFixedSeed(options, fixedSeed);
        var settings = RaceWorldSettingsFactory.ToAutoCreateWorldSettings(options);
        using var operation = AppLog.BeginOperation(fixedSeed is null ? "Generate random race world" :
            "Generate fixed-seed race world", AutomationDiagnostics.WorldOptions(settings));

        RacePanelWorldGenerationResult Complete(TerrariaRaceWorldGenerationResult world, string seed) =>
            world.Succeeded
                ? RacePanelWorldGenerationResult.Success(world.WorldPath,
                    TerrariaWorldSeedMetadata.TryParseCopied(seed, out var copied) ? copied.SeedText : seed, random: fixedSeed is null)
                : RacePanelWorldGenerationResult.Failure(world.Message);

        async Task<TerrariaRaceWorldGenerationResult> Install(string seed, bool accepted)
        {
            token.ThrowIfCancellationRequested();
            var result = await service.GenerateAndInstallAsync(settings, seed, files.CreateWorldStem(DateTimeOffset.Now),
                language, token, progress, accepted ? 80 : 90, accepted).ConfigureAwait(false);
            if (result.Succeeded) progress.Report(90);
            return result;
        }

        progress.Report(0);
        if (fixedSeed is not null || !RaceWorldSettingsFactory.HasActiveFilters(options))
        {
            string seed = fixedSeed ?? CreateRandomSeedText();
            return Complete(await Install(seed, false).ConfigureAwait(false), seed);
        }

        int concurrency = WorldFilterThreadPolicy.RaceCandidates(Environment.ProcessorCount);
        logger.LogInformation("Race seed filtering started. Workers={Workers}", concurrency);
        int evaluated = 0, failures = 0;
        string lastFailure = string.Empty;
        while (evaluated < MaxCandidates)
        {
            token.ThrowIfCancellationRequested();
            var seeds = Enumerable.Range(0, Math.Min(concurrency, MaxCandidates - evaluated))
                .Select(_ => CreateRandomSeedText()).ToArray();
            var batch = await service.FilterSeedBatchAsync(settings, seeds, token, failures).ConfigureAwait(false);
            if (batch.HasFatalError)
                return RacePanelWorldGenerationResult.Failure(batch.FatalError);
            if (batch.EvaluatedCount < 1 || batch.EvaluatedCount > seeds.Length)
                throw new InvalidDataException("The Race filter returned an invalid number of evaluations.");

            failures = batch.ConsecutiveCandidateFailures;
            evaluated += batch.EvaluatedCount;
            lastFailure = batch.Detail;
            foreach (var candidate in batch.AcceptedCandidates)
            {
                var world = await Install(candidate.SeedText, true).ConfigureAwait(false);
                if (world.Succeeded || !world.Retryable)
                    return Complete(world, candidate.SeedText);
                lastFailure = world.Message;
                progress.Report(0);
            }
        }
        return RacePanelWorldGenerationResult.Failure(
            $"No acceptable Race world after {MaxCandidates} candidates. {lastFailure}".TrimEnd());
    }

    private static string CreateRandomSeedText()
    {
        return Random.Shared.Next(0, int.MaxValue).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    public void Dispose() => service.Dispose();
}
