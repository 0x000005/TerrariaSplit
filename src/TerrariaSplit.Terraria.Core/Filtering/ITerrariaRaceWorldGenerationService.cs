using TerrariaSplit.Configuration;

namespace TerrariaSplit.Terraria.Automation;

public interface ITerrariaRaceWorldGenerationService : IDisposable
{
    Task<TerrariaRaceWorldGenerationResult> GenerateAndInstallAsync(
        AutoCreateWorldSettings settings, string seedText, string worldName, string? appLanguage,
        CancellationToken cancellationToken, IProgress<int>? progress = null,
        int progressMaximum = 80, bool seedFilterAlreadyAccepted = false);

    Task<TerrariaRaceSeedFilterBatchResult> FilterSeedBatchAsync(
        AutoCreateWorldSettings settings, IReadOnlyList<string> seedTexts,
        CancellationToken cancellationToken, int initialConsecutiveCandidateFailures = 0);
}
