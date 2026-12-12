using System.Drawing;

namespace TerrariaSplit.UI;

internal sealed class OverlayLayoutMetrics(float dpiScale)
{
    private const float DefaultDpi = 96f;

    public bool TryCreate(
        Rectangle compositeBounds,
        AppSettings settings,
        int statusCount,
        int visibleStatusCount,
        int baseRowGap,
        out OverlayCompositeLayout layout)
    {
        layout = default;
        if (compositeBounds.Width <= 0 || compositeBounds.Height <= 0)
        {
            return false;
        }

        int animationRowCount = SplitCompletionTimeline.ReservedRowCount;
        statusCount = Math.Max(animationRowCount, Math.Max(statusCount, visibleStatusCount));
        visibleStatusCount = Math.Clamp(Math.Max(visibleStatusCount, animationRowCount), 1, statusCount);
        var localBounds = new Rectangle(0, 0, compositeBounds.Width, compositeBounds.Height);
        if (!SplitLayoutCalculator.TryCreate(localBounds, statusCount, baseRowGap, value => OverlayRenderContext.ScaleInt(settings, value), out SplitLayout splitLayout))
        {
            return false;
        }

        SplitLayout visibleLayout = OffsetRowsFromBottom(splitLayout, statusCount - visibleStatusCount);

        Rectangle timerTextBounds = SplitLayoutCalculator.GetTimerTextBounds(settings, visibleLayout.TimerRect);
        int maxFontHeight = SplitLayoutCalculator.GetTimerMaxFontPixels(settings, OverlayRenderContext.GetScaleFactor(settings), dpiScale);
        int effectBleed = GetTimerTextEffectBleed(settings, maxFontHeight);
        int verticalBleed = Math.Max(
            OverlayRenderContext.ScaleInt(settings, 28),
            maxFontHeight + OverlayRenderContext.ScaleInt(settings, 12) + effectBleed);
        int timerBottomBleed = verticalBleed + Math.Max(
            OverlayRenderContext.ScaleInt(settings, 10),
            maxFontHeight / 8);
        int timerTop = Math.Min(visibleLayout.TimerRect.Top, timerTextBounds.Top - verticalBleed);
        int requestedTimerBottom = Math.Max(visibleLayout.TimerRect.Bottom, timerTextBounds.Bottom + timerBottomBleed);
        if (requestedTimerBottom > compositeBounds.Height)
        {
            return false;
        }

        timerTop = Math.Clamp(timerTop, 0, compositeBounds.Height - 1);
        int timerBottom = Math.Clamp(requestedTimerBottom, timerTop + 1, compositeBounds.Height);
        int statusBottom = GetStatusBottom(settings, visibleLayout, visibleStatusCount, compositeBounds.Height);

        layout = new OverlayCompositeLayout(
            compositeBounds,
            visibleLayout,
            new Rectangle(0, 0, compositeBounds.Width, statusBottom),
            new Rectangle(0, timerTop, compositeBounds.Width, timerBottom - timerTop));
        return true;
    }

    public int GetFittingHeight(
        int width,
        int initialHeight,
        AppSettings settings,
        int statusCount,
        int visibleStatusCount,
        int baseRowGap,
        int maximumHeight = 10000)
    {
        int height = Math.Max(1, initialHeight);
        if (CanCreate(height))
        {
            return height;
        }

        int step = Math.Max(OverlayRenderContext.ScaleInt(settings, 24), 8);
        int high = height;
        while (high < maximumHeight)
        {
            high = Math.Min(maximumHeight, high + step);
            if (CanCreate(high))
            {
                break;
            }
        }

        if (!CanCreate(high))
        {
            return height;
        }

        int low = height;
        while (low + 1 < high)
        {
            int middle = low + (high - low) / 2;
            if (CanCreate(middle))
            {
                high = middle;
            }
            else
            {
                low = middle;
            }
        }

        return high;

        bool CanCreate(int candidateHeight)
        {
            return TryCreate(
                new Rectangle(0, 0, width, candidateHeight),
                settings,
                statusCount,
                visibleStatusCount,
                baseRowGap,
                out _);
        }
    }

    private SplitLayout OffsetRowsFromBottom(SplitLayout layout, int rowOffset)
    {
        return rowOffset <= 0
            ? layout
            : new SplitLayout(layout.GetRowRect(rowOffset), layout.TimerRect, layout.RowGap);
    }

    private int GetStatusBottom(AppSettings settings, SplitLayout splitLayout, int statusCount, int compositeHeight)
    {
        if (statusCount <= 0)
        {
            return Math.Clamp(splitLayout.FirstRowRect.Bottom, 1, compositeHeight);
        }

        Rectangle lastRow = splitLayout.GetRowRect(statusCount - 1);
        int bleed = Math.Max(
            OverlayRenderContext.ScaleInt(settings, 16),
            GetStatusMaxFontPixelHeight(settings) + GetStatusTextEffectBleed(settings));
        return Math.Clamp(lastRow.Bottom + bleed, 1, compositeHeight);
    }

    private int GetStatusMaxFontPixelHeight(AppSettings settings)
    {
        float scaleFactor = OverlayRenderContext.GetScaleFactor(settings);
        float dpiMultiplier = dpiScale * DefaultDpi / 72f;
        float nameSize = SplitLayoutCalculator.GetColumnFontSize(settings.Overlay.Columns.Name, scaleFactor);
        float timeSize = SplitLayoutCalculator.GetColumnFontSize(settings.Overlay.Columns.Time, scaleFactor);
        float deltaSize = SplitLayoutCalculator.GetColumnFontSize(settings.Overlay.Columns.Delta, scaleFactor);
        float attachedNameSize = SplitLayoutCalculator.GetColumnFontSize(settings.Overlay.Columns.AttachedName, scaleFactor);
        float attachedTimeSize = SplitLayoutCalculator.GetColumnFontSize(settings.Overlay.Columns.AttachedTime, scaleFactor);
        float attachedDeltaSize = SplitLayoutCalculator.GetColumnFontSize(settings.Overlay.Columns.AttachedDelta, scaleFactor);
        float maxSize = Math.Max(
            Math.Max(Math.Max(nameSize, timeSize), deltaSize),
            Math.Max(Math.Max(attachedNameSize, attachedTimeSize), attachedDeltaSize));
        return Math.Max(1, (int)Math.Ceiling(maxSize * dpiMultiplier));
    }

    private int GetTimerTextEffectBleed(AppSettings settings, int maxFontPixels)
    {
        int mainBleed = EstimateTextEffectBleed(
            maxFontPixels,
            settings.Overlay.TextEffects.TimerShadowPercent,
            settings.Overlay.TextEffects.TimerOutlineThicknessPercent);
        int millisecondsBleed = EstimateTextEffectBleed(
            maxFontPixels,
            settings.Overlay.TextEffects.TimerMillisecondsShadowPercent,
            settings.Overlay.TextEffects.TimerMillisecondsOutlineThicknessPercent);
        return Math.Max(settings.Overlay.Columns.Timer.Show ? mainBleed : 0,
            settings.Overlay.Columns.TimerMilliseconds.Show ? millisecondsBleed : 0);
    }

    private int GetStatusTextEffectBleed(AppSettings settings)
    {
        int fontPixels = GetStatusMaxFontPixelHeight(settings);
        int nameBleed = EstimateTextEffectBleed(
            fontPixels,
            settings.Overlay.TextEffects.NameShadowPercent,
            settings.Overlay.TextEffects.NameOutlineThicknessPercent);
        int timeBleed = EstimateTextEffectBleed(
            fontPixels,
            settings.Overlay.TextEffects.TimeShadowPercent,
            settings.Overlay.TextEffects.TimeOutlineThicknessPercent);
        int deltaBleed = EstimateTextEffectBleed(
            fontPixels,
            settings.Overlay.TextEffects.DeltaShadowPercent,
            settings.Overlay.TextEffects.DeltaOutlineThicknessPercent);
        int attachedTimeBleed = EstimateTextEffectBleed(
            fontPixels,
            settings.Overlay.TextEffects.AttachedTimeShadowPercent,
            settings.Overlay.TextEffects.AttachedTimeOutlineThicknessPercent);
        int attachedNameBleed = EstimateTextEffectBleed(
            fontPixels,
            settings.Overlay.TextEffects.AttachedNameShadowPercent,
            settings.Overlay.TextEffects.AttachedNameOutlineThicknessPercent);
        int attachedDeltaBleed = EstimateTextEffectBleed(
            fontPixels,
            settings.Overlay.TextEffects.AttachedDeltaShadowPercent,
            settings.Overlay.TextEffects.AttachedDeltaOutlineThicknessPercent);
        return Math.Max(
            Math.Max(Math.Max(nameBleed, timeBleed), deltaBleed),
            Math.Max(Math.Max(attachedNameBleed, attachedTimeBleed), attachedDeltaBleed));
    }

    private int EstimateTextEffectBleed(int fontPixels, int shadowPercent, int outlineThicknessPercent)
    {
        float shadowOffset = Math.Clamp(shadowPercent, 0, 100) > 0
            ? Math.Clamp(fontPixels * 0.08f, 1f, 4f)
            : 0f;
        float outlineRadius = Math.Clamp(outlineThicknessPercent, 0, 100) > 0
            ? Math.Clamp(fontPixels * 0.075f * (Math.Clamp(outlineThicknessPercent, 0, 100) / 100f) + 0.15f, 0.2f, 3.5f)
            : 0f;
        return (int)Math.Ceiling(Math.Max(shadowOffset, outlineRadius) + 3f);
    }
}
