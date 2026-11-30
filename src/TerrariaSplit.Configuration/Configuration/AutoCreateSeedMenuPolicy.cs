namespace TerrariaSplit.Configuration;

public static class AutoCreateSeedMenuPolicy
{
    public static bool CanSkip(AutoCreateWorldSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.SpecialSeeds) ||
            !string.IsNullOrWhiteSpace(settings.SecretSeeds) ||
            !string.IsNullOrWhiteSpace(settings.FixedSeed)) return false;

        bool filtering = settings.EnableCheats && AutoCreateAdvancedFilterEligibility.IsEligible(settings) &&
            (settings.EnablePyramidFilter ||
             settings.RequireCrimsonBetweenDungeonAndSpawn && AutoCreateAdvancedFilterEligibility.IsCrimsonEligible(settings.WorldEvil) ||
             AutoCreateResourceFilter.HasRequirements(settings));
        return !filtering;
    }
}
