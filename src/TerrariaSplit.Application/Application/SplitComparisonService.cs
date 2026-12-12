namespace TerrariaSplit.Application;

public static class SplitComparisonService
{
    public static SplitComparison GetSplitComparison(
        AppSettings settings,
        SplitTimerPhase timerPhase,
        TimeSpan timerElapsed,
        SplitStatusSnapshot status,
        bool isCurrent)
    {
        if (!ReferenceSplitSetService.TryGetReferenceSplit(settings, status.Definition, out TimeSpan referenceTime))
        {
            return SplitComparison.Empty;
        }

        if (status.Time is TimeSpan splitTime)
        {
            return new SplitComparison(
                TimeText.ToRecordPrecision(splitTime) - TimeText.ToRecordPrecision(referenceTime),
                ShowDelta: true);
        }

        return GetRunningComparison(
            settings,
            timerPhase,
            timerElapsed,
            referenceTime,
            isCurrent);
    }

    public static SplitComparison GetRunningComparison(
        AppSettings settings,
        SplitTimerPhase timerPhase,
        TimeSpan timerElapsed,
        TimeSpan referenceTime,
        bool isCurrent)
    {
        if (!isCurrent || timerPhase == SplitTimerPhase.NotStarted)
        {
            return SplitComparison.Empty;
        }

        TimeSpan runningDelta = timerElapsed - referenceTime;
        TimeSpan visibleDeltaDistance = TimeSpan.FromSeconds(settings.Overlay.EarlyDeltaTimeSeconds);
        bool showRunningDelta = settings.Overlay.ShowEarlyDeltaTime && runningDelta >= -visibleDeltaDistance;
        return new SplitComparison(runningDelta, showRunningDelta);
    }

    public static SplitComparison GetReferenceSplitComparison(
        AppSettings settings,
        SplitDefinition definition,
        TimeSpan splitTime)
    {
        if (!ReferenceSplitSetService.TryGetReferenceSplit(settings, definition, out TimeSpan referenceSplit))
        {
            return SplitComparison.Empty;
        }

        return new SplitComparison(
            TimeText.ToRecordPrecision(splitTime) - TimeText.ToRecordPrecision(referenceSplit),
            ShowDelta: true);
    }

    public static SplitComparison GetPersonalBestSegmentComparison(
        AppSettings settings,
        SplitDefinition definition,
        TimeSpan segmentTime)
    {
        if (!TryGetPersonalBestSegment(settings, definition, out TimeSpan personalBestSegment))
        {
            return SplitComparison.Empty;
        }

        return new SplitComparison(TimeText.ToRecordPrecision(segmentTime) - personalBestSegment, ShowDelta: true);
    }

    public static bool TryGetPersonalBestSegment(
        AppSettings settings,
        SplitDefinition definition,
        out TimeSpan segment)
    {
        segment = TimeSpan.Zero;
        if (!settings.Comparison.PersonalBestSegmentTimes.TryGetValue(definition.Id, out var value) ||
            !TimeText.TryParse(value, out var parsed)) return false;
        segment = TimeText.ToRecordPrecision(parsed);
        return true;
    }

    public static bool TryGetCompletedSegmentTime(
        IReadOnlyList<SplitStatusSnapshot> statuses,
        int completedIndex,
        out TimeSpan segmentTime)
    {
        segmentTime = TimeSpan.Zero;
        if ((uint)completedIndex >= statuses.Count || statuses[completedIndex].Time is not TimeSpan current)
            return false;
        bool attached = statuses[completedIndex].Definition.IsAttached;
        var baseline = TimeSpan.Zero;
        for (int i = completedIndex - 1; i >= 0; i--)
        {
            if (!attached && statuses[i].Definition.IsAttached) continue;
            if (statuses[i].Time is not TimeSpan previous) continue;
            baseline = TimeText.ToRecordPrecision(previous);
            break;
        }
        var elapsed = TimeText.ToRecordPrecision(current) - baseline;
        if (elapsed > TimeSpan.Zero) segmentTime = elapsed;
        return true;
    }
}
