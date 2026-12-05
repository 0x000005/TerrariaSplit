using TerrariaSplit.Configuration;
using TerrariaSplit.Race.Contracts;

namespace TerrariaSplit.Race.Client;

public static class RaceWorldSettingsFactory
{
    public static bool HasCompatibleJourneyDifficulties(RaceWorldSettings settings)
    {
        return settings.PlayerDifficultyCode ==
            RacePlayerDifficultyCodes.ForWorldDifficulty(settings.DifficultyCode);
    }

    public static bool HasActiveFilters(RaceWorldSettings settings)
    {
        RaceCheatSettings cheats = settings.EffectiveCheats;
        if (!cheats.Enabled)
        {
            return false;
        }

        bool advancedFiltersEligible = AutoCreateAdvancedFilterEligibility.IsEligible(
            settings.SizeCode,
            settings.HasCrimson,
            settings.SpecialSeedMask,
            settings.SecretSeeds);
        return advancedFiltersEligible &&
            (cheats.PyramidEnabled || (settings.HasCrimson && cheats.CrimsonEnabled) ||
             AutoCreateItemDistance.NormalizeStarfury(cheats.StarfuryMaximumDistance) > 0 ||
             AutoCreateItemDistance.NormalizeFinchStaff(cheats.FinchStaffMaximumDistance) > 0 ||
             AutoCreateDungeonEntrance.EffectiveMask(cheats.DungeonEntranceMask) != 0 ||
             AutoCreateSpawnTree.NormalizeMinimum(cheats.TreeScoreMinimum) > 0 ||
             AutoCreateHookGem.NormalizeMask(cheats.HookGemMask) != 0 ||
             AutoCreateJungleRouteDepth.Normalize(cheats.JungleRouteDepth) != AutoCreateJungleRouteDepth.None ||
             AutoCreateResourceFilterItem.NormalizeMask(cheats.ResourceItemMask) != 0 ||
             AutoCreateResourceMinimum.NormalizeLifeCrystals(cheats.LifeCrystalMinimum) > 0 ||
             AutoCreateResourceMinimum.NormalizePotions(cheats.SpelunkerPotionMinimum) > 0 ||
             AutoCreateResourceMinimum.NormalizePotions(cheats.FeatherfallPotionMinimum) > 0);
    }

    public static string ToPlayerDifficulty(int difficultyCode)
    {
        return RacePlayerDifficultyCodes.Normalize(difficultyCode) switch
        {
            RacePlayerDifficultyCodes.Mediumcore => AutoCreatePlayerDifficulty.Mediumcore,
            RacePlayerDifficultyCodes.Hardcore => AutoCreatePlayerDifficulty.Hardcore,
            RacePlayerDifficultyCodes.Journey => AutoCreatePlayerDifficulty.Journey,
            _ => AutoCreatePlayerDifficulty.Softcore
        };
    }

    public static string ToPlayerDifficultyForWorld(RaceWorldSettings settings) =>
        ToPlayerDifficulty(RacePlayerDifficultyCodes.ForWorldDifficulty(settings.DifficultyCode));

    public static AutoCreateWorldSettings ToAutoCreateWorldSettings(RaceWorldSettings settings)
    {
        RaceCheatSettings cheats = settings.EffectiveCheats;
        var result = new AutoCreateWorldSettings
        {
            WorldSize = settings.SizeCode switch
            {
                1 => AutoCreateWorldSize.Small,
                3 => AutoCreateWorldSize.Large,
                _ => AutoCreateWorldSize.Medium
            },
            WorldDifficulty = settings.DifficultyCode switch
            {
                2 => AutoCreateWorldDifficulty.Expert,
                3 => AutoCreateWorldDifficulty.Master,
                4 => AutoCreateWorldDifficulty.Journey,
                _ => AutoCreateWorldDifficulty.Classic
            },
            WorldEvil = settings.HasCrimson ? AutoCreateWorldEvil.Crimson : AutoCreateWorldEvil.Corruption,
            SpecialSeeds = SpecialSeedsFromMask(settings.SpecialSeedMask),
            SecretSeeds = settings.SecretSeeds?.Trim() ?? string.Empty,
            EnableCheats = cheats.Enabled,
            EnablePyramidFilter = cheats.PyramidEnabled,
            PyramidFilterItemMask = AutoCreatePyramidFilterItem.NormalizeMask(cheats.PyramidItemMask),
            PyramidFilterCoinPileMinimum = AutoCreatePyramidCoinPileMinimum.Normalize(cheats.PyramidCoinPileMinimum),
            PyramidMaximumDepth = AutoCreatePyramidFilterDepth.Normalize(cheats.PyramidMaximumDepth),
            RequireCrimsonBetweenDungeonAndSpawn = settings.HasCrimson && cheats.CrimsonEnabled,
            CrimsonDistance = AutoCreateCrimsonDistance.Normalize(cheats.CrimsonDistance),
            JungleRouteDepth = AutoCreateJungleRouteDepth.Normalize(cheats.JungleRouteDepth),
            StarfuryMaximumDistance = AutoCreateItemDistance.NormalizeStarfury(cheats.StarfuryMaximumDistance),
            FinchStaffMaximumDistance = AutoCreateItemDistance.NormalizeFinchStaff(cheats.FinchStaffMaximumDistance),
            DungeonEntranceMask = AutoCreateDungeonEntrance.NormalizeMask(cheats.DungeonEntranceMask),
            TreeScoreMinimum = AutoCreateSpawnTree.NormalizeMinimum(cheats.TreeScoreMinimum),
            HookGemMask = AutoCreateHookGem.NormalizeMask(cheats.HookGemMask),
            ResourceFilterItemMask = AutoCreateResourceFilterItem.NormalizeMask(cheats.ResourceItemMask),
            ResourceFilterLifeCrystalMinimum = AutoCreateResourceMinimum.NormalizeLifeCrystals(cheats.LifeCrystalMinimum),
            ResourceFilterSpelunkerPotionMinimum = AutoCreateResourceMinimum.NormalizePotions(cheats.SpelunkerPotionMinimum),
            ResourceFilterFeatherfallPotionMinimum = AutoCreateResourceMinimum.NormalizePotions(cheats.FeatherfallPotionMinimum),
            PreserveExistingSaves = true
        };
        SettingsSectionNormalizer.NormalizeAutoCreate(result);
        return result;
    }

    private static string SpecialSeedsFromMask(int mask)
    {
        List<string> seeds = new();
        AddIfSet(mask, 1, AutoCreateSpecialWorldSeed.Drunk, seeds);
        AddIfSet(mask, 2, AutoCreateSpecialWorldSeed.NotTheBees, seeds);
        AddIfSet(mask, 4, AutoCreateSpecialWorldSeed.ForTheWorthy, seeds);
        AddIfSet(mask, 8, AutoCreateSpecialWorldSeed.Celebration, seeds);
        AddIfSet(mask, 16, AutoCreateSpecialWorldSeed.TheConstant, seeds);
        AddIfSet(mask, 32, AutoCreateSpecialWorldSeed.Remix, seeds);
        AddIfSet(mask, 64, AutoCreateSpecialWorldSeed.NoTraps, seeds);
        AddIfSet(mask, 128, AutoCreateSpecialWorldSeed.Zenith, seeds);
        AddIfSet(mask, 256, AutoCreateSpecialWorldSeed.Skyblock, seeds);
        return string.Join(", ", seeds.Distinct(StringComparer.OrdinalIgnoreCase));
    }

    private static void AddIfSet(int mask, int bit, string seed, List<string> seeds)
    {
        if ((mask & bit) != 0)
        {
            seeds.Add(seed);
        }
    }
}
