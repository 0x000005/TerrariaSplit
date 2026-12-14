using TerrariaSplit.Compatibility;
using TerrariaSplit.Terraria.Processes;

namespace TerrariaSplit.Terraria.Automation;

public sealed class TerrariaRaceWorldGenerationService : ITerrariaRaceWorldGenerationService
{
    private readonly HeadlessWorldGenerator generator;
    private readonly WorldSeedFilterEvaluator evaluator = new(parallelCandidates: true);

    public TerrariaRaceWorldGenerationService(IRuntimeDataPaths? paths = null)
    {
        generator = new HeadlessWorldGenerator(paths, parallelCandidates: true);
    }

    public async Task<TerrariaRaceWorldGenerationResult> GenerateAndInstallAsync(
        AutoCreateWorldSettings settings,
        string seedText,
        string worldName,
        string? appLanguage,
        CancellationToken cancellationToken,
        IProgress<int>? progress = null,
        int progressMaximum = 80,
        bool seedFilterAlreadyAccepted = false)
    {
        TerrariaServerTarget? serverTarget = TerrariaServerLocator.TryResolveTarget();
        if (serverTarget is null)
        {
            return TerrariaRaceWorldGenerationResult.Failure("TerrariaServer.exe was not found.");
        }

        TerrariaFeatureMatch capability = TerrariaFeatureCatalog.Resolve(TerrariaFeature.RacePreparation, serverTarget.Value.FileVersion);
        if (!capability.CanAttempt)
            return TerrariaRaceWorldGenerationResult.Failure("The TerrariaServer build cannot generate a Race world: " + capability.Diagnostic);

        AutoCreateWorldSettings generationSettings = RaceGenerationOptions.Snapshot(settings);
        using HeadlessWorldGenResult result = await generator.GenerateAsync(
            serverTarget.Value,
            appLanguage,
            generationSettings,
            seedText,
            worldName,
            cancellationToken,
            RaceGenerationOptions.MapProgress(progress, progressMaximum),
            skipSeedFilter: seedFilterAlreadyAccepted);
        if (!string.IsNullOrWhiteSpace(result.FailureDetail))
            return TerrariaRaceWorldGenerationResult.Failure(result.FailureDetail, result.Retryable);
        if (!result.Keep || string.IsNullOrWhiteSpace(result.WorldPath) || !File.Exists(result.WorldPath))
            return TerrariaRaceWorldGenerationResult.Failure("TerrariaServer.exe did not produce a matching world file.", retryable: true);
        string directory = await TerrariaSavePaths.GetRaceWorldDirectoryAsync(cancellationToken).ConfigureAwait(false);
        string installedPath = InstallWorld(result.WorldPath, worldName, directory);
        return TerrariaRaceWorldGenerationResult.Success(installedPath);
    }

    public async Task<TerrariaRaceSeedFilterBatchResult> FilterSeedBatchAsync(
        AutoCreateWorldSettings settings,
        IReadOnlyList<string> seedTexts,
        CancellationToken cancellationToken,
        int initialConsecutiveCandidateFailures = 0)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(seedTexts);
        if (seedTexts.Count == 0)
        {
            return TerrariaRaceSeedFilterBatchResult.Complete(
                Array.Empty<TerrariaRaceSeedFilterCandidate>(),
                0,
                "No seeds were supplied.",
                Math.Max(0, initialConsecutiveCandidateFailures));
        }

        TerrariaServerTarget? serverTarget = TerrariaServerLocator.TryResolveTarget();
        if (serverTarget is null)
        {
            return TerrariaRaceSeedFilterBatchResult.Fatal(
                seedTexts.Count,
                "TerrariaServer.exe was not found.");
        }

        if (!serverTarget.Value.FilteringCapability.CanAttempt)
            return TerrariaRaceSeedFilterBatchResult.Fatal(seedTexts.Count, serverTarget.Value.FilteringCapability.Diagnostic);
        AutoCreateWorldSettings filterSettings = RaceGenerationOptions.Snapshot(settings);
        TerrariaResourceJudgeVersion judgeVersion = serverTarget.Value.FilteringBuild.Version;
        var predictions = await evaluator.EvaluateBatchAsync(
            filterSettings, seedTexts, judgeVersion, cancellationToken).ConfigureAwait(false);
        return TerrariaRaceSeedFilterBatchResult.Classify(
            seedTexts, predictions, initialConsecutiveCandidateFailures);
    }

    public void Dispose()
    {
        evaluator.Dispose();
        generator.Dispose();
    }

    private static string InstallWorld(string sourcePath, string worldName, string worldsDirectory)
    {
        using var pin = WindowsSaveSession.PinDirectory(worldsDirectory);
        string stem = SanitizeFileStem(string.IsNullOrWhiteSpace(worldName)
            ? "TerrariaRace"
            : worldName);
        string targetPath = GetUniquePath(worldsDirectory, stem);
        File.Copy(sourcePath, targetPath, overwrite: false);
        CopyBackupIfPresent(sourcePath, targetPath);
        return targetPath;
    }

    private static string GetUniquePath(string directory, string stem)
    {
        string candidate = Path.Combine(directory, stem + ".wld");
        if (!File.Exists(candidate))
        {
            return candidate;
        }

        for (int i = 1; i < 10_000; i++)
        {
            candidate = Path.Combine(directory, $"{stem}-{i}.wld");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }

        return Path.Combine(directory, $"{stem}-{DateTime.UtcNow:yyyyMMddHHmmssfff}.wld");
    }

    private static string SanitizeFileStem(string value)
    {
        string stem = new(value
            .Trim()
            .Select(static ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)
            .ToArray());
        return string.IsNullOrWhiteSpace(stem) ? "TerrariaRace" : stem;
    }

    private static void CopyBackupIfPresent(string sourcePath, string targetPath)
    {
        string backup = sourcePath + ".bak";
        if (File.Exists(backup))
        {
            File.Copy(backup, targetPath + ".bak", overwrite: false);
        }
    }

}
