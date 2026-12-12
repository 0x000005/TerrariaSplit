namespace TerrariaSplit.UI.Rendering;

internal static class OverlayIconSelection
{
    private static readonly string[] Categories = ["Bosses", "Items", "NPCs", "Biomes"];

    public static string Key(SplitDefinition definition, int index) =>
        index < definition.IconKeys.Count ? definition.IconKeys[index] : definition.Id;

    public static IEnumerable<(string Category, string Name)> Packaged(string fileName, string key)
    {
        string preferred = SplitCatalog.TryGetBossFact(key, out _) ? "Bosses"
            : SplitCatalog.TryParseItemTargetId(key, out _) ? "Items"
            : SplitCatalog.TryParseNpcTargetId(key, out _) ? "NPCs"
            : SplitCatalog.TryParseBiomeTargetId(key, out _) ? "Biomes"
            : "Bosses";
        if (SplitCatalog.TryGetReferenceIconFileName(key, out string reference))
        {
            yield return (preferred, reference);
            foreach (var category in Categories)
                if (category != preferred) yield return (category, reference);
            if (fileName == reference) yield break;
        }
        if (string.IsNullOrWhiteSpace(fileName)) yield break;
        yield return (preferred, fileName);
        foreach (var category in Categories)
            if (category != preferred) yield return (category, fileName);
    }
}
