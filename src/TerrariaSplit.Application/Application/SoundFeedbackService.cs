namespace TerrariaSplit.Application;

internal static class SoundFeedbackService
{
    public static string GetSplitSoundPath(
        AppSettings settings,
        IReadOnlyList<SplitStatusSnapshot> statuses,
        int completedIndex)
    {
        if (completedIndex < 0 ||
            completedIndex >= statuses.Count ||
            statuses[completedIndex].Time is not TimeSpan splitTime)
        {
            return string.Empty;
        }

        SplitDefinition definition = statuses[completedIndex].Definition;
        bool isFinalGroupCompletion = IsFinalGroupCompletion(settings, definition.Id);
        TimeSpan? referenceSplit = ReferenceSplitSetService.TryGetReferenceSplit(settings, definition, out TimeSpan configuredReferenceSplit)
            ? configuredReferenceSplit
            : null;
        TimeSpan? segmentTime = SplitComparisonService.TryGetCompletedSegmentTime(statuses, completedIndex, out TimeSpan completedSegmentTime)
            ? completedSegmentTime
            : null;
        TimeSpan? personalBestSegment = SplitComparisonService.TryGetPersonalBestSegment(settings, definition, out TimeSpan configuredPersonalBestSegment)
            ? configuredPersonalBestSegment
            : null;

        return SplitSoundSelector.GetPath(
            settings.Overlay.Sounds,
            isFinalGroupCompletion,
            splitTime,
            referenceSplit,
            segmentTime,
            personalBestSegment);
    }

    private static bool IsFinalGroupCompletion(AppSettings settings, string splitId)
    {
        var last = settings.Route.SplitRoute.LastOrDefault(entry => entry.Enabled && !entry.IsAttached &&
            !string.IsNullOrWhiteSpace(entry.Id));
        return last is not null && string.Equals(last.Id, splitId, StringComparison.OrdinalIgnoreCase);
    }
}
