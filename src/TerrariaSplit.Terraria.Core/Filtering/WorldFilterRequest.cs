using TerrariaSplit.Compatibility;
using TerrariaSplit.Configuration;
using TerrariaSplit.Terraria.WorldGeneration;

namespace TerrariaSplit.Terraria.Automation;

// The same effective conditions and world-size scaling are used by both native libraries.
internal static class WorldFilterRequest
{
    internal static bool IsEnabled(AutoCreateWorldSettings settings) =>
        EffectiveSeedFilters.From(settings).HasConditions;

    internal static ResourceJudgeGameMode ResolveGameMode(string? difficulty) =>
        AutoCreateWorldDifficulty.Normalize(difficulty) switch
        {
            AutoCreateWorldDifficulty.Expert => ResourceJudgeGameMode.Expert,
            AutoCreateWorldDifficulty.Master => ResourceJudgeGameMode.Master,
            AutoCreateWorldDifficulty.Journey => ResourceJudgeGameMode.Journey,
            _ => ResourceJudgeGameMode.Classic
        };

    internal static int PoolConcurrency(int logicalProcessorCount) =>
        WorldFilterThreadPolicy.BackgroundCandidates(logicalProcessorCount);

    internal static ResourceJudgeRequirements FromSettings(AutoCreateWorldSettings settings,
        TerrariaResourceJudgeVersion judgeVersion)
    {
        int worldWidth = AutoCreateWorldSize.Width(settings.WorldSize);
        int worldHeight = AutoCreateWorldSize.Height(settings.WorldSize);
        var filters = EffectiveSeedFilters.From(settings);
        return new ResourceJudgeRequirements(
            PyramidItemMask: filters.PyramidItemMask,
            PyramidGoldMinimum: filters.PyramidGoldMinimum,
            PyramidMaximumDepth: filters.PyramidMaximumDepth,
            CrimsonMaximumDistance: filters.CrimsonMaximum(worldWidth),
            JungleMinimumY: AutoCreateJungleRouteDepth.MinimumY(filters.JungleDepth, worldHeight),
            JungleItemMask: filters.JungleItemMask,
            LifeCrystalMinimum: filters.LifeCrystalMinimum,
            SpelunkerPotionMinimum: filters.SpelunkerMinimum,
            FeatherfallPotionMinimum: filters.FeatherfallMinimum,
            StarfuryMaximumDistance: AutoCreateItemDistance.StarfuryMaximum(filters.StarfuryDistance, worldWidth),
            FinchStaffMaximumDistance: AutoCreateItemDistance.FinchStaffMaximum(filters.FinchStaffDistance, worldWidth),
            WorldSize: TerrariaWorldSeedOptions.SizeCode(settings.WorldSize),
            Evil: AutoCreateWorldEvil.Normalize(settings.WorldEvil) switch
            {
                AutoCreateWorldEvil.Crimson => TerrariaWorldSeedOptions.CrimsonEvilCode,
                AutoCreateWorldEvil.Corruption => TerrariaWorldSeedOptions.CorruptionEvilCode,
                _ => throw new InvalidOperationException("Random world evil must be resolved before seed evaluation.")
            },
            TerrariaVersion: TerrariaResourceJudgeBuilds.ForVersion(judgeVersion).Version,
            DungeonEntranceMask: filters.DungeonEntranceMask,
            TreeScoreMinimum: filters.TreeScoreMinimum,
            HookGemMask: filters.HookGemMask);
    }
}
