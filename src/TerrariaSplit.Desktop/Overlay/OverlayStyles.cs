using Avalonia.Media;
using TerrariaSplit.Application;
using TerrariaSplit.Configuration;
using TerrariaSplit.UI.Rendering;

namespace TerrariaSplit.Desktop.Overlay;

internal static class OverlayStyles
{
    public static OverlayTextStyle Name(AppSettings settings, bool current, bool completed, bool attached, UiPalette? palette = null) =>
        FromStyle(OverlayTextStyles.GetNameTextStyle(settings, palette ?? UiPalette.From(settings.Overlay.Colors), current, completed, attached),
            OverlayTextStyles.GetNameTextOpacity(settings, attached));

    public static OverlayTextStyle Time(AppSettings settings, bool current, bool completed, bool attached, UiPalette? palette = null)
    {
        UiPalette colors = palette ?? UiPalette.From(settings.Overlay.Colors);
        TextRenderStyle style = completed
            ? OverlayTextStyles.GetSplitTextStyle(settings, colors, attached)
            : OverlayTextStyles.GetReferenceTextStyle(settings, colors, current, attached);
        return FromStyle(style, OverlayTextStyles.GetTimeTextOpacity(settings, attached));
    }

    public static OverlayTextStyle Delta(AppSettings settings, TimeSpan delta, bool completed, bool attached, UiPalette? palette = null)
    {
        UiPalette colors = palette ?? UiPalette.From(settings.Overlay.Colors);
        var comparison = new SplitComparison(delta, true);
        bool gradient = completed ? settings.Overlay.EnableDeltaGradientColor : settings.Overlay.EnableCurrentDeltaGradientColor;
        TextRenderStyle style = OverlayTextStyles.GetDeltaTextStyle(settings, comparison, colors, attached) with
        {
            Fill = OverlayColorMath.GetDeltaComparisonColor(settings, comparison, colors, gradient)
        };
        return FromStyle(style, OverlayTextStyles.GetDeltaTextOpacity(settings, attached));
    }

    public static OverlayTextStyle Timer(AppSettings settings, RuntimeRunSnapshot snapshot, TimeSpan elapsed, bool milliseconds, UiPalette palette) =>
        FromStyle(OverlayTextStyles.GetTimerTextStyle(settings, snapshot.Statuses, snapshot.CurrentSplitIndex,
            snapshot.TimerPhase, elapsed, palette, milliseconds), OverlayTextStyles.GetTimerTextOpacity(settings, milliseconds));

    private static OverlayTextStyle FromStyle(TextRenderStyle style, float opacity) => new(
        ToColor(style.Fill), ToColor(style.Outline), ToColor(style.Shadow),
        (int)Math.Round(opacity * 100), style.ShadowPercent, style.OutlineThicknessPercent, style.LinearEffects);

    public static Color ToColor(System.Drawing.Color value) => Color.FromArgb(value.A, value.R, value.G, value.B);

    public static Color Parse(string value) => Color.TryParse(value, out Color color) ? color : Colors.White;

    public static Color SegmentBestHighlight(Color color, string style, double seconds)
    {
        System.Drawing.Color result = SegmentBestDeltaHighlightColorMath.Apply(
            System.Drawing.Color.FromArgb(color.A, color.R, color.G, color.B), style, seconds);
        return Color.FromArgb(result.A, result.R, result.G, result.B);
    }
}
