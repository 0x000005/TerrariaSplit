using TerrariaSplit.Statistics;

namespace TerrariaSplit.Client;

internal sealed record StatisticsHistoryIndex(IReadOnlyList<HistoricalRun> Runs, RunStats Fallback)
{
    public static Task<StatisticsHistoryIndex> LoadAsync(AppSettings snapshot, SplitTimeSetRepository histories,
        CancellationToken token) => Task.Run(() => Load(snapshot, histories, token), token);

    public static StatisticsHistoryIndex Load(AppSettings source, SplitTimeSetRepository histories,
        CancellationToken token = default)
    {
        var result = new List<HistoricalRun>();
        var ids = histories.GetHistoryRouteIds().Concat(source.Route.Presets.Select(route => route.Id))
            .Append(source.Route.ActiveRouteId).Where(id => !string.IsNullOrEmpty(id) && id != "race")
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (string id in ids)
        {
            var route = source.Route.Presets.FirstOrDefault(route => route.Id == id);
            string? title = route?.Name ?? (id == source.Route.ActiveRouteId ? source.Route.ActiveRouteName : null);
            foreach (var entry in histories.ForRoute(id).IndexHistories(title is not null, token))
            {
                string? name = title ?? entry.RouteName;
                if (string.IsNullOrWhiteSpace(name)) name = Localizer.Get("Unavailable route", source);
                result.Add(new HistoricalRun(id, name, entry.Name, entry.Load));
            }
        }
        // Legacy imports leave their originals in place. Compare only colliding names.
        var assigned = result.ToLookup(item => item.Name, StringComparer.Ordinal);
        foreach (var entry in histories.IndexHistories(false, token))
        {
            if (assigned.Contains(entry.Name))
            {
                var old = entry.Load();
                if (old is null || assigned[entry.Name].Any(item => item.Load() is { } run &&
                    run.Splits.Count == old.Splits.Count &&
                    old.Splits.All(pair => run.Splits.TryGetValue(pair.Key, out var value) && value == pair.Value))) continue;
            }
            var title = string.IsNullOrEmpty(source.Route.ActiveRouteId)
                ? source.Route.ActiveRouteName : Localizer.Get("Unassigned route", source);
            result.Add(new HistoricalRun(string.Empty, title, entry.Name, entry.Load));
        }
        var fallback = result.Count == 0 && source.Route.ActiveRouteId != "race"
            ? new RunStatsRepository(histories).Load(source.Route.ActiveRouteId) : new RunStats();
        return new(result.OrderByDescending(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.RouteName, StringComparer.OrdinalIgnoreCase).ToList(), fallback);
    }
}
