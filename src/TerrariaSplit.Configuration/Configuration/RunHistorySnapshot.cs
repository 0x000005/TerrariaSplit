namespace TerrariaSplit.Configuration;

public static class RunHistorySnapshot
{
    public static RunHistoryRoute Capture(AppSettings settings)
    {
        ReferenceSplitSet source = ReferenceSplitSetService.GetActiveReferenceSet(settings);
        return new RunHistoryRoute(settings.Route.ActiveRouteId, settings.Route.ActiveRouteName,
            AppSettingsCloner.CloneRouteEntries(settings.Route.SplitRoute),
            new ReferenceSplitSet { Name = source.Name, Splits = new(source.Splits, StringComparer.OrdinalIgnoreCase) });
    }
}
