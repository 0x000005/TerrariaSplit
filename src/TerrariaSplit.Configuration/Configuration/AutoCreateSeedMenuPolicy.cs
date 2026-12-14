namespace TerrariaSplit.Configuration;

public static class AutoCreateSeedMenuPolicy
{
    public static bool ShouldSkip(AutoCreateWorldSettings settings) =>
        settings.SkipAdvancedSeedMenu && CanSkip(settings);

    public static bool CanSkip(AutoCreateWorldSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.SpecialSeeds) ||
            !string.IsNullOrWhiteSpace(settings.SecretSeeds) ||
            !string.IsNullOrWhiteSpace(settings.FixedSeed)) return false;

        return !EffectiveSeedFilters.From(settings).HasConditions;
    }
}
