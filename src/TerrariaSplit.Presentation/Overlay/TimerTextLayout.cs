using System.Drawing;

namespace TerrariaSplit.UI.Rendering;

internal readonly record struct TimerIndicator(RectangleF Bounds, Color Color, float Opacity);

internal readonly record struct TimerTextLayout(float Baseline, float Top, float Height)
{
    public const string Digits = "0123456789:.";

    public static float Gap(AppSettings settings) =>
        settings.Overlay.Columns.Timer.Show && settings.Overlay.Columns.TimerMilliseconds.Show
            ? OverlayRenderContext.ScaleInt(settings, 2) : 0;

    public static FontMetrics Ink(FontMetrics line, float top, float height) =>
        height > 0 ? new(line.Ascent - top, top + height - line.Ascent) : line;

    // Use the ink of every possible timer glyph, not line spacing or the current
    // digits. A hidden column must not move the other column or its indicators.
    public static TimerTextLayout Place(Rectangle bounds, FontMetrics main, FontMetrics fraction)
    {
        float ascent = Math.Max(main.Ascent, fraction.Ascent);
        float descent = Math.Max(main.Descent, fraction.Descent);
        float baseline = bounds.Top + Math.Max(0f, (bounds.Height - ascent - descent) / 2f) + ascent;
        FontMetrics anchor = main.Ascent + main.Descent > 0 ? main : fraction;
        return new(baseline, baseline - anchor.Ascent, anchor.Ascent + anchor.Descent);
    }

    public (TimerIndicator Mouse, TimerIndicator Filter) Indicators(
        AppSettings settings, float right, bool mouseClickThrough, CheatFilterIndicatorLevel filter)
    {
        if (Height <= 0f) return default;
        float opacity = OverlayTextStyles.GetTimerTextOpacity(settings, milliseconds: !settings.Overlay.Columns.Timer.Show);
        float diameter = Math.Clamp(Height * 0.18f, 9f, 28f);
        float left = right + Math.Max(6f, diameter * 0.45f);
        TimerIndicator mouse = default;
        if (settings.General.ShowMouseClickThroughIndicator && !mouseClickThrough)
        {
            mouse = new(new(left, Top, diameter, diameter), Color.FromArgb(255, 179, 92, 255), opacity);
            left += diameter + Math.Max(4f, diameter * 0.28f);
        }

        TimerIndicator seed = filter == CheatFilterIndicatorLevel.None
            ? default : new(new(left, Top, diameter, diameter), CheatFilterIndicator.GetColor(filter), opacity);
        return (mouse, seed);
    }

    public static bool AnchorsToTimer(AppSettings settings) =>
        (settings.Overlay.Columns.Timer.Show || settings.Overlay.Columns.TimerMilliseconds.Show) &&
        SplitCompletionAnimationHorizontalPositions.Normalize(settings.Overlay.SplitCompletionAnimationHorizontalPosition) ==
            SplitCompletionAnimationHorizontalPositions.MainTimer;

    public static float CompletionCenter(AppSettings settings, Rectangle list, Rectangle timerText, float timerWidth)
    {
        if (!AnchorsToTimer(settings))
        {
            var cell = SplitListLayout.GetColumnRects(settings, list).Time;
            var target = cell is { Width: > 0 } column ? column : list;
            return target.X + target.Width / 2f;
        }

        return Math.Clamp(timerText.Left + timerWidth / 2f, list.Left, list.Right);
    }
}
