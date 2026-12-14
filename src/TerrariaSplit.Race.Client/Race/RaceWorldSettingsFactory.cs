using TerrariaSplit.Configuration;
using TerrariaSplit.Race.Contracts;

namespace TerrariaSplit.Race.Client;

public static class RaceWorldSettingsFactory
{
    public static RaceWorldSettings ResolveFixedSeed(RaceWorldSettings settings, string? seed)
    {
        if (!TerrariaWorldSeedMetadata.TryParseCopied(seed, out var copied)) return settings;
        int separator = copied.SeedText.LastIndexOf('|');
        return settings with
        {
            SizeCode = copied.SizeCode,
            DifficultyCode = copied.DifficultyCode,
            HasCrimson = copied.HasCrimson,
            SpecialSeedMask = copied.SpecialSeedMask,
            SecretSeeds = separator > 0 ? copied.SeedText[..separator] : string.Empty,
            PlayerDifficultyCode = RacePlayerDifficultyCodes.ForWorldDifficulty(copied.DifficultyCode),
            Cheats = RaceCheatSettings.Disabled
        };
    }

    public static bool HasCompatibleJourneyDifficulties(RaceWorldSettings settings)
    {
        return settings.PlayerDifficultyCode ==
            RacePlayerDifficultyCodes.ForWorldDifficulty(settings.DifficultyCode);
    }

    public static bool HasActiveFilters(RaceWorldSettings settings) =>
        AutoCreateAdvancedFilterEligibility.IsEligible(settings.SizeCode) &&
        EffectiveFilters(settings.EffectiveCheats, settings.HasCrimson).HasConditions;

    public static EffectiveSeedFilters EffectiveFilters(RaceCheatSettings options, bool hasCrimson)
    {
        if (!options.Enabled) return default;
        return new EffectiveSeedFilters(options.PyramidEnabled, options.PyramidItemMask,
            options.PyramidCoinPileMinimum, options.PyramidMaximumDepth, hasCrimson && options.CrimsonEnabled,
            options.CrimsonDistance, options.JungleRouteDepth, options.DungeonEntranceMask, options.TreeScoreMinimum,
            options.HookGemMask, options.StarfuryMaximumDistance, options.FinchStaffMaximumDistance,
            options.ResourceItemMask, options.LifeCrystalMinimum, options.SpelunkerPotionMinimum, options.FeatherfallPotionMinimum);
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
            EnableSeedFiltering = cheats.Enabled,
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
