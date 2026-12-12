namespace TerrariaSplit.Terraria.Automation;

internal static class AutomationDiagnostics
{
    public static object WorldOptions(AutoCreateWorldSettings settings) => new
    {
        settings.WorldSize,
        settings.WorldDifficulty,
        settings.WorldEvil,
        settings.PlayerDifficulty,
        settings.PreserveExistingSaves,
        settings.EnableWorldPool,
        settings.SkipAdvancedSeedMenu,
        settings.EnableZenithStarCatch,
        filters = EffectiveSeedFilters.From(settings),
        fixedSeed = !string.IsNullOrWhiteSpace(settings.FixedSeed),
        specialSeeds = AutoCreateSpecialWorldSeed.ParseList(settings.SpecialSeeds).Count(),
        secretSeeds = AutoCreateSeedList.Parse(settings.SecretSeeds).Count(),
        template = !string.IsNullOrWhiteSpace(settings.PlayerTemplateCode)
    };
}
