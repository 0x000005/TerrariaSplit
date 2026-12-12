namespace TerrariaSplit.UI.Rendering;

internal readonly record struct OverlayFrameInput(
    AppSettings Settings,
    IReadOnlyList<SplitStatusSnapshot> Statuses,
    int CurrentSplitIndex,
    SplitTimerPhase TimerPhase,
    TimeSpan TimerElapsed);

internal static class OverlayFrameBuilder
{
    public static OverlayFrame Build(OverlayRenderContext context)
    {
        IReadOnlyList<SplitDisplayRow> rows = SplitDisplayRows.Build(
            context.Settings,
            context.Statuses,
            context.CurrentSplitIndex,
            context.VisibleStatusRowCount,
            context.IgnoreVisibleGroupLimit);
        return Build(new OverlayFrameInput(context.Settings, context.Statuses, context.CurrentSplitIndex,
            context.TimerPhase, context.TimerElapsed), rows);
    }

    public static OverlayFrame Build(OverlayFrameInput context, IReadOnlyList<SplitDisplayRow> rows)
    {
        int focusRowIndex = GetCurrentSplitHighlightIndex(context, rows);
        IReadOnlyList<OverlayFrameRow> frameRows = BuildFrameRows(context, rows);
        IReadOnlyList<OverlayFrameRow> paintOrderRows = focusRowIndex < 0 || frameRows.Count <= 1
            ? frameRows
            : frameRows.OrderByDescending(row => Math.Abs(row.RowIndex - focusRowIndex))
                .ThenBy(row => row.RowIndex).ToArray();
        return new OverlayFrame(
            context.Settings,
            frameRows,
            paintOrderRows,
            focusRowIndex,
            context.TimerPhase,
            context.TimerElapsed);
    }

    public static int GetCurrentSplitHighlightIndex(
        OverlayFrameInput context,
        IReadOnlyList<SplitDisplayRow> rows)
    {
        return context.Settings.Overlay.ShowCurrentSplitHighlight &&
            context.TimerPhase != SplitTimerPhase.NotStarted &&
            context.CurrentSplitIndex >= 0 &&
            context.CurrentSplitIndex < context.Statuses.Count
            ? rows.FirstOrDefault(row => row.StatusIndex == context.CurrentSplitIndex, new SplitDisplayRow(-1, -1)).RowIndex
            : -1;
    }

    private static IReadOnlyList<OverlayFrameRow> BuildFrameRows(
        OverlayFrameInput context,
        IReadOnlyList<SplitDisplayRow> rows)
    {
        return rows.Select(row => BuildFrameRow(context, row)).ToArray();
    }

    private static OverlayFrameRow BuildFrameRow(OverlayFrameInput context, SplitDisplayRow row)
    {
        SplitStatusSnapshot status = context.Statuses[row.StatusIndex];
        bool isCurrent = row.StatusIndex == context.CurrentSplitIndex &&
            context.TimerPhase != SplitTimerPhase.NotStarted;
        SplitExpandedConditionRow? expandedRow = row.ExpandedRow;

        SplitComparison comparison = expandedRow is SplitExpandedConditionRow expandedComparison
            ? GetExpandedComparison(
                context.Settings,
                context.TimerPhase,
                context.TimerElapsed,
                expandedComparison,
                isCurrent)
            : SplitComparisonService.GetSplitComparison(
                context.Settings,
                context.TimerPhase,
                context.TimerElapsed,
                status,
                isCurrent);
        bool showSplitTimeStyle = GetUseSplitTimeStyle(status, expandedRow);
        bool useCompletedDeltaGradient = expandedRow is SplitExpandedConditionRow expandedDelta
            ? expandedDelta.CompletionTime.HasValue
            : status.Time.HasValue;

        return new OverlayFrameRow(
            row,
            comparison,
            FormatTimeText(context.Settings, status, expandedRow),
            showSplitTimeStyle,
            useCompletedDeltaGradient);
    }

    internal static SplitComparison GetExpandedComparison(
        AppSettings settings,
        SplitTimerPhase timerPhase,
        TimeSpan timerElapsed,
        SplitExpandedConditionRow row,
        bool isCurrent)
    {
        if (row.ReferenceTime is not TimeSpan reference)
        {
            return SplitComparison.Empty;
        }

        if (row.CompletionTime is TimeSpan completion)
        {
            return new SplitComparison(
                TimeText.ToRecordPrecision(completion) - TimeText.ToRecordPrecision(reference),
                ShowDelta: true);
        }

        return SplitComparisonService.GetRunningComparison(
            settings,
            timerPhase,
            timerElapsed,
            reference,
            isCurrent);
    }

    private static bool GetUseSplitTimeStyle(
        SplitStatusSnapshot status,
        SplitExpandedConditionRow? expandedRow)
    {
        if (expandedRow is SplitExpandedConditionRow expanded)
        {
            return expanded.CompletionTime.HasValue;
        }

        return status.IsCompleted && status.Time is not null ||
            SplitRenderData.ShouldShowSkippedTime(status);
    }

    private static string FormatTimeText(
        AppSettings settings,
        SplitStatusSnapshot status,
        SplitExpandedConditionRow? expandedRow)
    {
        if (expandedRow is SplitExpandedConditionRow expanded)
        {
            return FormatExpandedTime(expanded);
        }

        if (status.IsCompleted && status.Time is TimeSpan splitTime)
        {
            return TimeText.FormatSplit(splitTime);
        }

        if (SplitRenderData.ShouldShowSkippedTime(status))
        {
            return "--";
        }

        return SplitRenderData.FormatReferenceTime(settings, status.Definition);
    }

    private static string FormatExpandedTime(SplitExpandedConditionRow row)
    {
        if (row.CompletionTime is TimeSpan completion)
        {
            return TimeText.FormatSplit(completion);
        }

        return row.ReferenceTime is TimeSpan reference
            ? TimeText.FormatSplit(reference)
            : "--";
    }
}
