using TerrariaSplit.UI.Rendering;

namespace TerrariaSplit.Client;

internal static class OverlayIconFiles
{
    public static string? Resolve(string fileName, string key, out string? category)
    {
        category = null;
        if (!string.IsNullOrWhiteSpace(fileName))
        {
            if (File.Exists(fileName)) return Path.GetFullPath(fileName);
            var direct = Path.Combine(AppContext.BaseDirectory, fileName);
            if (File.Exists(direct)) return direct;
        }
        foreach (var candidate in OverlayIconSelection.Packaged(fileName, key))
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Assets", "Icons", candidate.Category, candidate.Name);
            if (!File.Exists(path)) continue;
            category = candidate.Category;
            return path;
        }
        return null;
    }
}
