namespace TerrariaSplit.Configuration;

public static class SplitRouteGroups
{
    public static List<RouteGroup> Build(AppSettings settings) =>
        settings.Route.SplitRoute
            .Where(entry => entry.Enabled && !entry.IsAttached && !string.IsNullOrWhiteSpace(entry.Id))
            .Select(entry => new RouteGroup(entry.Id.Trim(),
                string.IsNullOrWhiteSpace(entry.DisplayName) ? entry.Id.Trim() : entry.DisplayName.Trim()))
            .ToList();
}

public sealed record RouteGroup(string Key, string DisplayName);
