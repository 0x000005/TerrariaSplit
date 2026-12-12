using TerrariaSplit.Compatibility;

namespace TerrariaSplit.Linux;

/// <summary>Use the shared forward-compatible group. Each feature still checks its runtime contract.</summary>
public static class LinuxGameSupport
{
    public const string Family = "1.4.6+";

    public static bool CanAttempt(TerrariaFeature feature, string? version)
    {
        if (feature == TerrariaFeature.UiScale) return false;
        var match = TerrariaFeatureCatalog.Resolve(feature, version);
        return match.VersionGroup == TerrariaVersionGroup.Version146Plus && match.CanAttempt;
    }
}
