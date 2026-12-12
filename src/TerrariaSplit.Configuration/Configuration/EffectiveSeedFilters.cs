namespace TerrariaSplit.Configuration;

/// <summary>Only enabled, applicable conditions. Stored slider preferences never participate in a decision.</summary>
public readonly record struct EffectiveSeedFilters
{
    public bool Enabled { get; }
    public int PyramidItemMask { get; }
    public int PyramidGoldMinimum { get; }
    public int PyramidMaximumDepth { get; }
    public string? CrimsonDistance { get; }
    public string? JungleDepth { get; }
    public int DungeonEntranceMask { get; }
    public int TreeScoreMinimum { get; }
    public int HookGemMask { get; }
    public int StarfuryDistance { get; }
    public int FinchStaffDistance { get; }
    public int JungleItemMask { get; }
    public int LifeCrystalMinimum { get; }
    public int SpelunkerMinimum { get; }
    public int FeatherfallMinimum { get; }

    public bool HasItems => JungleItemMask != 0 || LifeCrystalMinimum > 0 || SpelunkerMinimum > 0 ||
        FeatherfallMinimum > 0 || StarfuryDistance > 0 || FinchStaffDistance > 0;
    private bool HasOtherTerrain => DungeonEntranceMask != 0 || TreeScoreMinimum > 0 || HookGemMask != 0 ||
        JungleDepth is not null;
    public bool HasTerrain => HasOtherTerrain || CrimsonDistance is not null ||
        PyramidGoldMinimum > 0 || PyramidMaximumDepth != 0;
    public bool HasConditions => PyramidItemMask != 0 || HasTerrain || HasItems;
    internal bool HasResourceGroup => HasOtherTerrain || HasItems;

    public static EffectiveSeedFilters From(AutoCreateWorldSettings settings)
    {
        if (!settings.EnableSeedFiltering || !AutoCreateAdvancedFilterEligibility.IsEligible(settings))
            return default;
        return new EffectiveSeedFilters(settings.EnablePyramidFilter, settings.PyramidFilterItemMask,
            settings.PyramidFilterCoinPileMinimum, settings.PyramidMaximumDepth,
            settings.RequireCrimsonBetweenDungeonAndSpawn && AutoCreateAdvancedFilterEligibility.IsCrimsonEligible(settings.WorldEvil),
            settings.CrimsonDistance, settings.JungleRouteDepth, settings.DungeonEntranceMask, settings.TreeScoreMinimum,
            settings.HookGemMask, settings.StarfuryMaximumDistance, settings.FinchStaffMaximumDistance,
            settings.ResourceFilterItemMask, settings.ResourceFilterLifeCrystalMinimum,
            settings.ResourceFilterSpelunkerPotionMinimum, settings.ResourceFilterFeatherfallPotionMinimum);
    }

    public EffectiveSeedFilters(bool pyramidEnabled, int pyramidMask, int gold, int depth,
        bool crimsonEnabled, string? crimsonDistance, string? jungleDepth, int dungeonMask, int trees,
        int gems, int starfury, int finchStaff, int itemMask, int life, int spelunker, int featherfall)
    {
        Enabled = true;
        if (pyramidEnabled)
        {
            PyramidItemMask = AutoCreatePyramidFilterItem.NormalizeMaskOrAll(pyramidMask);
            PyramidGoldMinimum = AutoCreatePyramidCoinPileMinimum.Normalize(gold);
            PyramidMaximumDepth = AutoCreatePyramidFilterDepth.NativeMaximum(depth);
        }
        if (crimsonEnabled) CrimsonDistance = AutoCreateCrimsonDistance.Normalize(crimsonDistance);
        var jungle = AutoCreateJungleRouteDepth.Normalize(jungleDepth);
        if (jungle != AutoCreateJungleRouteDepth.None) JungleDepth = jungle;
        DungeonEntranceMask = AutoCreateDungeonEntrance.EffectiveMask(dungeonMask);
        TreeScoreMinimum = AutoCreateSpawnTree.NormalizeMinimum(trees);
        HookGemMask = AutoCreateHookGem.NormalizeMask(gems);
        StarfuryDistance = AutoCreateItemDistance.NormalizeStarfury(starfury);
        FinchStaffDistance = AutoCreateItemDistance.NormalizeFinchStaff(finchStaff);
        JungleItemMask = AutoCreateResourceFilterItem.NormalizeMask(itemMask);
        LifeCrystalMinimum = AutoCreateResourceMinimum.NormalizeLifeCrystals(life);
        SpelunkerMinimum = AutoCreateResourceMinimum.NormalizePotions(spelunker);
        FeatherfallMinimum = AutoCreateResourceMinimum.NormalizePotions(featherfall);
    }

    public int CrimsonMaximum(int width) => CrimsonDistance is null
        ? 0 : AutoCreateCrimsonDistance.MaximumDistanceTiles(width, CrimsonDistance);
}
