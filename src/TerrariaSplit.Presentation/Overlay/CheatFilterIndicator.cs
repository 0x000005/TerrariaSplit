using System.Drawing;

namespace TerrariaSplit.UI.Rendering;

internal enum CheatFilterIndicatorLevel
{
    None,
    Pyramid,
    Terrain,
    Resource
}

internal static class CheatFilterIndicator
{
    private static readonly Color PyramidColor = Color.FromArgb(255, 217, 166, 46);
    private static readonly Color TerrainColor = Color.FromArgb(255, 240, 138, 50);
    private static readonly Color ResourceColor = Color.FromArgb(255, 213, 72, 72);

    public static CheatFilterIndicatorLevel Resolve(AutoCreateWorldSettings settings) =>
        Resolve(EffectiveSeedFilters.From(settings));

    public static CheatFilterIndicatorLevel Resolve(EffectiveSeedFilters filters)
    {
        if (!filters.Enabled) return CheatFilterIndicatorLevel.None;
        if (filters.HasItems) return CheatFilterIndicatorLevel.Resource;
        return filters.HasTerrain ? CheatFilterIndicatorLevel.Terrain : CheatFilterIndicatorLevel.Pyramid;
    }

    public static CheatFilterIndicatorLevel Max(
        CheatFilterIndicatorLevel left,
        CheatFilterIndicatorLevel right) =>
        left >= right ? left : right;

    public static Color GetColor(CheatFilterIndicatorLevel level) => level switch
    {
        CheatFilterIndicatorLevel.Pyramid => PyramidColor,
        CheatFilterIndicatorLevel.Terrain => TerrainColor,
        CheatFilterIndicatorLevel.Resource => ResourceColor,
        _ => Color.Transparent
    };
}
