namespace TerrariaSplit.Statistics;

internal sealed record HistoricalRun(string RouteId, string RouteName, string Name, Func<RunHistoryRecord?> Load)
{
    public override string ToString() =>
        string.IsNullOrWhiteSpace(RouteName) ? Name : $"{RouteName} — {Name}";
}

internal sealed class StatisticsSelection
{
    private readonly AppSettings source;
    private readonly Dictionary<string, string> choices = new(StringComparer.OrdinalIgnoreCase);
    private RunHistoryRecord? run;

    public StatisticsSelection(AppSettings source)
    {
        this.source = source;
        Settings = source;
    }

    public AppSettings Settings { get; private set; }
    public List<ReferenceSplitSet> References { get; private set; } = [];
    public string ReferenceName { get; private set; } = string.Empty;
    public bool CanSelectReference => !Settings.Comparison.UsePersonalBestAsReferenceTime;

    public void SelectRun(HistoricalRun? selected, Func<string, RouteComparisonData?> loadData)
    {
        // The current route is a read-only live view. Isolate historical routes
        // and archived fallbacks before changing any reference selection.
        var context = source;
        var record = selected?.Load();
        if (selected is not null && selected.RouteId != source.Route.ActiveRouteId)
        {
            context = AppSettingsCloner.Clone(source);
            RoutePreset? route = source.Route.Presets.FirstOrDefault(route => route.Id == selected.RouteId);
            RouteComparisonData? data = route?.Data;
            if (data is null && !string.IsNullOrEmpty(selected.RouteId) && selected.RouteId != "race")
                data = loadData(selected.RouteId);
            context.Route = new RouteSettings
            {
                ActiveRouteId = selected.RouteId,
                ActiveRouteName = selected.RouteName,
                SplitRoute = route is not null ? AppSettingsCloner.CloneRouteEntries(route.SplitRoute)
                    : record?.Route is { } archived ? AppSettingsCloner.CloneRouteEntries(archived.Entries)
                    : (record?.Splits.Keys.AsEnumerable() ?? []).Where(id => !id.StartsWith("condition:", StringComparison.OrdinalIgnoreCase)).Select(id => new SplitRouteEntry
                        { Id = id, DisplayName = id, Condition = SplitCondition.Fact(id) }).ToList()
            };
            context.Comparison = data is null ? new() : AppSettingsCloner.CloneComparisonSettings(data.Comparison);
        }

        ComparisonSettings comparison = context.Comparison;
        if (context.Route.ActiveRouteId == "race")
        {
            context = AppSettingsCloner.Clone(context);
            comparison = context.Comparison = new();
        }
        else if (comparison.ReferenceSplitSets.Count == 0 && !comparison.UsePersonalBestAsReferenceTime &&
            record?.Route?.Reference is { } reference)
        {
            if (ReferenceEquals(context, source))
            {
                context = AppSettingsCloner.Clone(source);
                comparison = context.Comparison;
            }
            comparison.ReferenceSplitSets = [new ReferenceSplitSet
                { Name = reference.Name, Splits = new(reference.Splits, StringComparer.OrdinalIgnoreCase) }];
            comparison.ActiveReferenceSplitSet = reference.Name;
        }
        Settings = context;
        run = record;
        References = CanSelectReference ? comparison.ReferenceSplitSets.ToList()
            : [ReferenceSplitSetService.CreatePersonalBestReferenceSet(context)];
        if (References.Count == 0) References.Add(new ReferenceSplitSet { Name = Localizer.Get("No reference", context) });
        string name = choices.GetValueOrDefault(context.Route.ActiveRouteId, comparison.ActiveReferenceSplitSet);
        ReferenceName = ResolveReference(name).Name;
    }

    public void SelectReference(string name)
    {
        ReferenceName = ResolveReference(name).Name;
        choices[Settings.Route.ActiveRouteId] = ReferenceName;
    }

    private ReferenceSplitSet ResolveReference(string name) =>
        References.FirstOrDefault(set => set.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? References[0];

    public StatisticsReport BuildReport(RunStats stats) =>
        StatisticsReport.Build(Settings, ResolveReference(ReferenceName), run?.Splits ?? stats.LastRunSplits);
}
