namespace TerrariaSplit.Configuration;

public static class AutoCreateAdvancedFilterEligibility
{
    public static bool IsEligible(int worldSizeCode) => worldSizeCode is >= 1 and <= 3;

    public static bool IsCrimsonEligible(string? worldEvil) =>
        AutoCreateWorldEvil.Normalize(worldEvil) == AutoCreateWorldEvil.Crimson;

    public static bool IsEligible(AutoCreateWorldSettings settings) => string.IsNullOrWhiteSpace(settings.FixedSeed);

    public static bool IsEligible(RaceWorldSetupSettings settings) =>
        !string.Equals(settings.Source, RacePreferredWorldSource.CustomSeed, StringComparison.OrdinalIgnoreCase);
}
