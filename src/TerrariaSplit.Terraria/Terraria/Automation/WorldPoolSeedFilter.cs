using System.Globalization;
using TerrariaSplit.Compatibility;
using TerrariaSplit.Terraria.WorldGeneration;

namespace TerrariaSplit.Terraria.Automation;

// Only seed evaluation is parallel. Accepted seeds are generated into world files serially.
internal sealed class WorldPoolSeedFilter : IDisposable
{
    private readonly WorldSeedFilterEngine evaluator;
    private readonly Func<string> nextSeed;
    private readonly Func<int> nextEvilCode;

    public WorldPoolSeedFilter(int logicalProcessorCount, ResourceJudgeNativeClient? nativeClient = null,
        Func<string>? nextSeed = null, Func<int>? nextEvilCode = null)
    {
        Concurrency = CalculateConcurrency(logicalProcessorCount);
        evaluator = new WorldSeedFilterEngine(
            () => nativeClient ?? new ResourceJudgeNativeClient(
                ResourceJudgeNativeLibraryLocator.ResolvePath(), backgroundPool: true),
            parallelCandidates: true);
        this.nextSeed = nextSeed ?? (() => TerrariaSeedRandom.NextShared().ToString(CultureInfo.InvariantCulture));
        this.nextEvilCode = nextEvilCode ?? (() => TerrariaSeedRandom.NextShared(2) + 1);
    }

    public int Concurrency { get; }

    public static int CalculateConcurrency(int logicalProcessorCount) =>
        WorldFilterRequest.PoolConcurrency(logicalProcessorCount);

    public async Task<SeedBatch<WorldPoolSeedCandidate>> FilterBatchAsync(AutoCreateWorldSettings settings,
        TerrariaResourceJudgeVersion version, CancellationToken cancellationToken, int priorFailures = 0)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var candidates = Enumerable.Range(0, Concurrency).Select(_ =>
            (Seed: nextSeed(), Settings: TerrariaWorldSeedOptions.ResolveRandomEvil(settings, nextEvilCode))).ToArray();
        WorldSeedFilterPrediction[] predictions = await Task.WhenAll(candidates.Select(candidate =>
            evaluator.EvaluateAsync(candidate.Settings, candidate.Seed, version, cancellationToken))).ConfigureAwait(false);
        return WorldSeedFilterFailurePolicy.Classify(predictions.Length, priorFailures, i => predictions[i],
            i => new WorldPoolSeedCandidate(candidates[i].Seed,
                AutoCreateAdvancedFilterEligibility.IsCrimsonEligible(candidates[i].Settings.WorldEvil)));
    }

    public void Dispose() => evaluator.Dispose();
}

internal readonly record struct WorldPoolSeedCandidate(string SeedText, bool HasCrimson)
{
    public AutoCreateWorldSettings GenerationSettings(AutoCreateWorldSettings settings)
    {
        int evilCode = HasCrimson ? TerrariaWorldSeedOptions.CrimsonEvilCode : TerrariaWorldSeedOptions.CorruptionEvilCode;
        return TerrariaWorldSeedOptions.ResolveRandomEvil(settings, () => evilCode);
    }
}
