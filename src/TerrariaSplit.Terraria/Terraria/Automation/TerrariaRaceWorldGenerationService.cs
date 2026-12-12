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

        AutoCreateWorldSettings generationSettings = CloneRaceSettings(settings);
        using HeadlessWorldGenResult result = await generator.GenerateAsync(
            serverTarget.Value,
            appLanguage,
            generationSettings,
            seedText,
            worldName,
            cancellationToken,
            CreateRaceProgressMapper(progress, progressMaximum),
            skipSeedFilter: seedFilterAlreadyAccepted);
        if (!string.IsNullOrWhiteSpace(result.FailureDetail))
            return TerrariaRaceWorldGenerationResult.Failure(result.FailureDetail, result.Retryable);
        if (!result.Keep || string.IsNullOrWhiteSpace(result.WorldPath) || !File.Exists(result.WorldPath))
            return TerrariaRaceWorldGenerationResult.Failure("TerrariaServer.exe did not produce a matching world file.", retryable: true);
        string installedPath = InstallWorld(result.WorldPath, worldName);
        return TerrariaRaceWorldGenerationResult.Success(installedPath);
    }

    public static int CalculateSeedFilterConcurrency(int logicalProcessorCount)
    {
        return WorldSeedFilterEvaluator.CalculateParallelism(logicalProcessorCount);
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
        AutoCreateWorldSettings filterSettings = CloneRaceSettings(settings);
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

    private static AutoCreateWorldSettings CloneRaceSettings(AutoCreateWorldSettings settings)
    {
        return new AutoCreateWorldSettings
        {
            WorldSize = settings.WorldSize,
            WorldDifficulty = settings.WorldDifficulty,
            WorldEvil = settings.WorldEvil,
            SpecialSeeds = settings.SpecialSeeds,
            SecretSeeds = settings.SecretSeeds,
            EnableSeedFiltering = settings.EnableSeedFiltering,
            EnablePyramidFilter = settings.EnablePyramidFilter,
            PyramidFilterItemMask = settings.PyramidFilterItemMask,
            PyramidFilterCoinPileMinimum = settings.PyramidFilterCoinPileMinimum,
            PyramidMaximumDepth = settings.PyramidMaximumDepth,
            RequireCrimsonBetweenDungeonAndSpawn = settings.RequireCrimsonBetweenDungeonAndSpawn,
            CrimsonDistance = settings.CrimsonDistance,
            JungleRouteDepth = settings.JungleRouteDepth,
            StarfuryMaximumDistance = settings.StarfuryMaximumDistance,
            FinchStaffMaximumDistance = settings.FinchStaffMaximumDistance,
            DungeonEntranceMask = settings.DungeonEntranceMask,
            TreeScoreMinimum = settings.TreeScoreMinimum,
            HookGemMask = settings.HookGemMask,
            ResourceFilterItemMask = settings.ResourceFilterItemMask,
            ResourceFilterLifeCrystalMinimum = settings.ResourceFilterLifeCrystalMinimum,
            ResourceFilterSpelunkerPotionMinimum = settings.ResourceFilterSpelunkerPotionMinimum,
            ResourceFilterFeatherfallPotionMinimum = settings.ResourceFilterFeatherfallPotionMinimum,
            PreserveExistingSaves = true
        };
    }

    private static IProgress<int>? CreateRaceProgressMapper(IProgress<int>? progress, int progressMaximum)
    {
        int maximum = Math.Clamp(progressMaximum, 0, 100);
        return progress is null
            ? null
            : new Progress<int>(percent =>
            {
                int clamped = Math.Clamp(percent, 0, 100);
                progress.Report(Math.Clamp((int)Math.Round(clamped * maximum / 100d), 0, maximum));
            });
    }

    private static string InstallWorld(string sourcePath, string worldName)
    {
        string worldsDirectory = Path.Combine(TerrariaSavePaths.SaveRoot(), "Worlds");
        Directory.CreateDirectory(worldsDirectory);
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
