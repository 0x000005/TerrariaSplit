namespace TerrariaSplit.UI.Rendering;

internal static class SplitCompletionAnimationFactory
{
    public static string? GetHighlightStyle(AppSettings settings, IReadOnlyList<SplitStatusSnapshot> statuses, int completedIndex)
    {
        if (completedIndex < 0 ||
            completedIndex >= statuses.Count ||
            !settings.Overlay.ShowSegmentBestDeltaHighlight ||
            !SplitComparisonService.TryGetCompletedSegmentTime(statuses, completedIndex, out TimeSpan segmentTime))
        {
            return null;
        }

        SplitDefinition definition = statuses[completedIndex].Definition;
        if (!SplitComparisonService.TryGetPersonalBestSegment(settings, definition, out TimeSpan personalBestSegment) ||
            segmentTime >= personalBestSegment)
        {
            return null;
        }

        string style = SplitRenderData.GetSegmentBestDeltaHighlightStyle(
            settings,
            definition.Id);
        if (SegmentBestDeltaHighlightStyles.Normalize(style) == SegmentBestDeltaHighlightStyles.None)
        {
            return null;
        }

        return style;
    }

    public static SplitCompletionAnimation? Create(
        AppSettings settings,
        IReadOnlyList<SplitStatusSnapshot> statuses,
        int completedIndex,
        DateTime startedAtUtc)
    {
        if (completedIndex < 0 ||
            completedIndex >= statuses.Count ||
            statuses[completedIndex].Time is not TimeSpan splitTime)
        {
            return null;
        }

        if (!SplitComparisonService.TryGetCompletedSegmentTime(statuses, completedIndex, out TimeSpan segmentTime))
        {
            return null;
        }

        SplitStatusSnapshot status = statuses[completedIndex];
        SplitDefinition definition = status.Definition;
        SplitDefinition displayDefinition = SplitRenderData.GetDisplayDefinition(status);
        string groupKey = definition.Id;
        string segmentBestDeltaHighlightStyle = SplitRenderData.GetSegmentBestDeltaHighlightStyle(settings, groupKey);

        return new SplitCompletionAnimation(
            displayDefinition,
            segmentTime,
            TimeText.ToRecordPrecision(splitTime),
            SplitComparisonService.GetReferenceSplitComparison(settings, definition, splitTime),
            SplitComparisonService.GetPersonalBestSegmentComparison(settings, definition, segmentTime),
            SplitRenderData.IsSplitCompletionSplitComparisonEnabled(settings, groupKey),
            SplitRenderData.GetSplitCompletionOutlineStyle(settings.Overlay.SplitCompletionOutlineSplitStyles, groupKey),
            SplitRenderData.IsSplitCompletionSegmentComparisonEnabled(settings, groupKey),
            SplitRenderData.GetSplitCompletionOutlineStyle(settings.Overlay.SplitCompletionOutlineSegmentStyles, groupKey),
            segmentBestDeltaHighlightStyle,
            startedAtUtc);
    }
}
