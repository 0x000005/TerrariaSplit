using TerrariaSplit.UI.Rendering;

namespace TerrariaSplit.UI;

internal static class BossIconAssetLoader
{

    public static void LoadInitialAssets(
        BossIconAssetRegistry registry,
        IReadOnlyList<SplitStatusSnapshot> statuses,
        ILogger logger)
    {
        StartupDiagnostics.RecordTrace("IconPreloadStarted");
        LoadDefinitions(registry, statuses.Select(status => status.Definition), logger);
        StartupDiagnostics.RecordTrace("IconPreloadCompleted");
    }

    public static void LoadDefinitions(
        BossIconAssetRegistry registry,
        IEnumerable<SplitDefinition> definitions,
        ILogger logger)
    {
        foreach (SplitDefinition definition in definitions)
        {
            for (int iconIndex = 0; iconIndex < definition.IconFileNames.Count; iconIndex++)
            {
                string fileName = definition.IconFileNames[iconIndex];
                try
                {
                    string iconKey = OverlayIconSelection.Key(definition, iconIndex);
                    string? path = Client.OverlayIconFiles.Resolve(fileName, iconKey, out var packagedCategory);
                    if (path is null) continue;
                    byte[] data = File.ReadAllBytes(path);
                    registry.RegisterOverride(
                        definition,
                        iconIndex,
                        path,
                        data);
                    if (packagedCategory is not null)
                    {
                        registry.RegisterPackaged(
                            packagedCategory,
                            Path.GetFileName(path),
                            path,
                            data);
                    }
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, $"Failed to load overlay icon: {fileName}");
                }
            }
        }
    }

}
