using System.Diagnostics;

namespace TerrariaSplit.Application;

public sealed record ApplicationViewState(
    AppSettings Settings,
    RuntimeRunSnapshot RuntimeSnapshot)
{
    public IReadOnlyList<SplitStatusSnapshot> DisplayStatuses => RuntimeSnapshot.Statuses;

    public int CurrentSplitIndex => RuntimeSnapshot.CurrentSplitIndex;

    public SplitTimerState TimerState => RuntimeSnapshot.TimerState;

    public int StatusHash => RuntimeSnapshot.StatusHash;

    public SplitTimerPhase TimerPhase => RuntimeSnapshot.TimerPhase;

    public TimeSpan ElapsedAt(long timestamp)
    {
        return RuntimeSnapshot.ElapsedAt(timestamp);
    }

    public TimeSpan ElapsedNow()
    {
        return ElapsedAt(Stopwatch.GetTimestamp());
    }

    public static ApplicationViewState FromSettings(AppSettings settings)
    {
        return FromDefinitions(settings, SplitCatalog.Build(settings));
    }

    public static ApplicationViewState FromDefinitions(
        AppSettings settings,
        IReadOnlyList<SplitDefinition> definitions)
    {
        return new ApplicationViewState(
            settings,
            RuntimeRunSnapshot.FromDefinitions(definitions));
    }

    public static ApplicationViewState FromRuntimeSnapshot(
        AppSettings settings,
        RuntimeRunSnapshot snapshot,
        IReadOnlyList<SplitDefinition>? definitions = null)
    {
        if (definitions is not null) snapshot = WithDisplayDefinitions(snapshot, definitions);
        return new ApplicationViewState(settings, snapshot);
    }

    public ApplicationViewState WithSettings(AppSettings nextSettings)
    {
        return this with
        {
            Settings = nextSettings,
            RuntimeSnapshot = WithDisplayDefinitions(RuntimeSnapshot, SplitCatalog.Build(nextSettings))
        };
    }

    private static RuntimeRunSnapshot WithDisplayDefinitions(RuntimeRunSnapshot snapshot, IReadOnlyList<SplitDefinition> definitions)
    {
        var byId = definitions.ToDictionary(definition => definition.Id, StringComparer.OrdinalIgnoreCase);
        bool changed = false;
        SplitStatusSnapshot[] statuses = snapshot.Statuses.Select(status =>
        {
            if (!byId.TryGetValue(status.Definition.Id, out SplitDefinition? definition) ||
                (status.Definition.DisplayName == definition.DisplayName &&
                 status.Definition.IsAttached == definition.IsAttached &&
                 status.Definition.IconFileNames.SequenceEqual(definition.IconFileNames) &&
                 status.Definition.IconKeys.SequenceEqual(definition.IconKeys) &&
                 status.Definition.TargetIds.SequenceEqual(definition.TargetIds))) return status;
            changed = true;
            return status with { Definition = definition };
        }).ToArray();
        if (!changed) return snapshot;
        return snapshot with
        {
            Statuses = statuses
        };
    }
}
