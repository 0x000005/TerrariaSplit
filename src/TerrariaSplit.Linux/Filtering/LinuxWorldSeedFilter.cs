using System.Runtime.InteropServices;
using TerrariaSplit.Compatibility;
using TerrariaSplit.Configuration;
using TerrariaSplit.Linux.Automation;
using TerrariaSplit.Terraria.Automation;
using TerrariaSplit.Terraria.WorldGeneration;

namespace TerrariaSplit.Linux.Filtering;

public sealed class LinuxWorldSeedFilter : ILinuxWorldSeedBatchFilter
{
    private readonly WorldSeedFilterEngine singleWorld;
    private readonly WorldSeedFilterEngine race;
    private readonly WorldSeedFilterEngine background;

    public LinuxWorldSeedFilter(string? libraryPath = null)
    {
        var client = new Lazy<WorldFilterNativeClient>(() => CreateClient(libraryPath));
        singleWorld = new(() => client.Value);
        race = new(() => client.Value, parallelCandidates: true);
        background = new(() => CreateClient(libraryPath, backgroundPool: true), parallelCandidates: true);
    }

    private static WorldFilterNativeClient CreateClient(string? libraryPath, bool backgroundPool = false)
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new PlatformNotSupportedException("The Linux world filter requires a Linux x64 process.");
        string? configured = libraryPath ?? Environment.GetEnvironmentVariable("TERRARIA_WORLD_FILTER");
        string path = string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(AppContext.BaseDirectory, "TerrariaSplit.WorldFilter.so") : configured;
        return new WorldFilterNativeClient(path, LinuxFilterCpuTopology.AvailablePhysicalCoreCount(),
            backgroundPool: backgroundPool);
    }

    public async Task<LinuxSeedFilterResult> EvaluateAsync(AutoCreateWorldSettings settings,
        TerrariaWorldSeedMetadata metadata, string serverVersion, CancellationToken cancellationToken)
    {
        var prediction = await EvaluateCoreAsync(singleWorld, settings, metadata,
            serverVersion, cancellationToken).ConfigureAwait(false);
        return ToResult(prediction);
    }

    public async Task<IReadOnlyList<LinuxSeedFilterResult>> EvaluateBatchAsync(
        IReadOnlyList<LinuxWorldSeedCandidate> candidates, string serverVersion,
        CancellationToken cancellationToken)
    {
        var predictions = await EvaluateCandidatesAsync(background, candidates, serverVersion,
            WorldFilterThreadPolicy.BackgroundCandidates(Environment.ProcessorCount), cancellationToken).ConfigureAwait(false);
        return Array.ConvertAll(predictions, ToResult);
    }

    internal Task<WorldSeedFilterPrediction[]> EvaluateRaceBatchAsync(
        IReadOnlyList<LinuxWorldSeedCandidate> candidates, string serverVersion, CancellationToken cancellationToken) =>
        EvaluateCandidatesAsync(race, candidates, serverVersion,
            WorldFilterThreadPolicy.RaceCandidates(Environment.ProcessorCount), cancellationToken);

    private static async Task<WorldSeedFilterPrediction[]> EvaluateCandidatesAsync(
        WorldSeedFilterEngine engine,
        IReadOnlyList<LinuxWorldSeedCandidate> candidates, string serverVersion,
        int parallelism, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        cancellationToken.ThrowIfCancellationRequested();
        var results = new WorldSeedFilterPrediction[candidates.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, candidates.Count),
            new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = cancellationToken },
            async (index, token) =>
            {
                LinuxWorldSeedCandidate candidate = candidates[index];
                results[index] = await EvaluateCoreAsync(engine, candidate.Settings,
                    candidate.Metadata, serverVersion, token).ConfigureAwait(false);
            }).ConfigureAwait(false);
        return results;
    }

    private static Task<WorldSeedFilterPrediction> EvaluateCoreAsync(WorldSeedFilterEngine engine,
        AutoCreateWorldSettings settings, TerrariaWorldSeedMetadata metadata, string serverVersion,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        cancellationToken.ThrowIfCancellationRequested();
        if (!LinuxGameSupport.CanAttempt(TerrariaFeature.SeedFiltering, serverVersion))
            return Task.FromResult(WorldSeedFilterPrediction.Unavailable(
                $"The Linux client requires Terraria {LinuxGameSupport.Family} for seed filtering."));
        if (WorldFilterRequest.IsEnabled(settings) &&
            (string.IsNullOrWhiteSpace(metadata.SeedText) || !metadata.MatchesWorldOptions(settings)))
            return Task.FromResult(WorldSeedFilterPrediction.Unavailable(
                "Candidate metadata does not match the supported resource-filter scope."));
        return engine.EvaluateAsync(settings, metadata.SeedText ?? string.Empty,
            TerrariaResourceJudgeBuilds.ForGameVersion(serverVersion).Version, cancellationToken);
    }

    private static LinuxSeedFilterResult ToResult(WorldSeedFilterPrediction prediction) =>
        new(prediction.CanUsePrediction, prediction.AcceptSeed, prediction.Detail, prediction.IsCandidateFailure);
}
