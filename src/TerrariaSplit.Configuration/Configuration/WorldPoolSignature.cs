using System.Globalization;
using System.Text;
using TerrariaSplit.Compatibility;

namespace TerrariaSplit.Configuration;

// A stable fingerprint of the world-generation inputs and filters that affect whether
// a pooled world file is valid for the current auto-create settings.
public static class WorldPoolSignature
{
    // Terraria's world generator is version-sensitive. Keep this as a visible pool
    // signature component instead of an opaque "v1" format marker.
    private const string DefaultTerrariaVersion = "1.4.6.1";

    public static string From(AppSettings settings)
    {
        return From(settings, DefaultTerrariaVersion);
    }

    public static string From(AppSettings settings, string? terrariaVersion)
    {
        return From(settings.Automation.AutoCreate, settings.General.Language, terrariaVersion);
    }

    public static string From(AutoCreateWorldSettings autoCreate)
    {
        return From(autoCreate, LanguageNames.English, DefaultTerrariaVersion);
    }

    public static string From(AutoCreateWorldSettings autoCreate, string? appLanguage)
    {
        return From(autoCreate, appLanguage, DefaultTerrariaVersion);
    }

    public static string From(AutoCreateWorldSettings autoCreate, string? appLanguage, string? terrariaVersion)
    {
        string normalizedVersion = NormalizeTerrariaVersion(terrariaVersion);
        if (TerrariaFeatureCatalog.Resolve(TerrariaFeature.BackgroundWorldCreation, normalizedVersion).Implementation
            != TerrariaImplementation.LegacyServer && TerrariaWorldSeedMetadata.TryParseCopied(autoCreate.FixedSeed, out var copied))
        {
            return string.Join("|", normalizedVersion, "copiedSeed=" +
                Convert.ToBase64String(Encoding.UTF8.GetBytes(copied.ToCopiedText())),
                "name=" + TerrariaLanguageCodes.FromAppLanguage(appLanguage));
        }
        string size = AutoCreateWorldSize.Normalize(autoCreate.WorldSize);
        string difficulty = AutoCreateWorldDifficulty.Normalize(autoCreate.WorldDifficulty);
        string evil = AutoCreateWorldEvil.Normalize(autoCreate.WorldEvil);
        string specialSeeds = string.Join(",", AutoCreateSpecialWorldSeed.ParseList(autoCreate.SpecialSeeds));
        string secretSeeds = string.Join(",", AutoCreateSeedList.Parse(autoCreate.SecretSeeds));
        string fixedSeed = "fixedSeed=" + Convert.ToBase64String(
            Encoding.UTF8.GetBytes(autoCreate.FixedSeed?.Trim() ?? string.Empty));
        var filters = EffectiveSeedFilters.From(autoCreate);
        string cheats = autoCreate.EnableSeedFiltering ? "cheats=1" : "cheats=0";
        string pyramid = filters.PyramidItemMask != 0 ? "pyramid=1" : "pyramid=0";
        string pyramidItems = "pyramidItems=" + filters.PyramidItemMask.ToString(CultureInfo.InvariantCulture);
        bool filteringAvailable = TerrariaFeatureCatalog.Resolve(TerrariaFeature.SeedFiltering, normalizedVersion).CanAttempt;
        string generationId = filteringAvailable
            ? TerrariaResourceJudgeBuilds.ForGameVersion(normalizedVersion).GenerationCompatibilityId : "unavailable";
        string pyramidDepth = "resourceFilterV8;resourceCountModel=jungle-shaft-v1;generation=" + generationId + ";pyramidMaxDepth=" +
            filters.PyramidMaximumDepth.ToString(CultureInfo.InvariantCulture) +
            (filters.PyramidMaximumDepth != 0 ? ";pyramidDepthModel=sky2x3-up-floor-v2" : string.Empty);
        string pyramidCoinPiles = "pyramidGoldCoinPiles=" + filters.PyramidGoldMinimum.ToString(CultureInfo.InvariantCulture);
        string crimsonCorridor = filters.CrimsonDistance is not null
            ? "crimsonCorridor=" + filters.CrimsonDistance +
                ";maximumDistance=" + filters.CrimsonMaximum(AutoCreateWorldSize.Width(size)).ToString(CultureInfo.InvariantCulture)
            : "crimsonCorridor=0";
        string resourceFilter = filters.HasResourceGroup
            ? string.Join(
                ",",
                "resource=1",
                "dungeonEntrance=" + filters.DungeonEntranceMask.ToString(CultureInfo.InvariantCulture),
                "treeScoreMinimum=" + filters.TreeScoreMinimum.ToString(CultureInfo.InvariantCulture),
                "hookGemMask=" + filters.HookGemMask.ToString(CultureInfo.InvariantCulture),
                "jungleDepth=" + (filters.JungleDepth ?? AutoCreateJungleRouteDepth.None),
                "starfuryDistance=" + filters.StarfuryDistance.ToString(CultureInfo.InvariantCulture),
                "finchStaffDistance=" + filters.FinchStaffDistance.ToString(CultureInfo.InvariantCulture),
                "items=" + filters.JungleItemMask.ToString(CultureInfo.InvariantCulture),
                "life=" + filters.LifeCrystalMinimum.ToString(CultureInfo.InvariantCulture),
                "spelunker=" + filters.SpelunkerMinimum.ToString(CultureInfo.InvariantCulture),
                "featherfall=" + filters.FeatherfallMinimum.ToString(CultureInfo.InvariantCulture))
            : "resource=0";
        string nameLanguage = "name=" + TerrariaLanguageCodes.FromAppLanguage(appLanguage);
        return string.Join("|", normalizedVersion, size, difficulty, evil, specialSeeds, secretSeeds, fixedSeed, cheats, pyramid, pyramidItems, pyramidDepth, pyramidCoinPiles, crimsonCorridor, resourceFilter, nameLanguage);
    }

    public static string NormalizeTerrariaVersion(string? terrariaVersion)
    {
        if (string.IsNullOrWhiteSpace(terrariaVersion))
        {
            return DefaultTerrariaVersion;
        }

        string normalized = terrariaVersion.Trim();
        return normalized.StartsWith("v", StringComparison.OrdinalIgnoreCase) && normalized.Length > 1
            ? normalized[1..]
            : normalized;
    }
}
