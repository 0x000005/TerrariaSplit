using System.Drawing;

namespace TerrariaSplit.UI.Rendering;

internal static class OverlayColorMath
{
    public static Color GetDeltaComparisonColor(
        AppSettings settings,
        SplitComparison comparison,
        UiPalette palette,
        bool enableGradient)
    {
        TimeSpan? delta = comparison.Delta;
        if (delta is null)
        {
            return palette.DeltaBehindText;
        }

        if (enableGradient)
        {
            return GetGradientDeltaColor(
                settings,
                delta.Value,
                palette.DeltaAheadText,
                palette.DeltaEqualText,
                palette.DeltaBehindText);
        }

        if (TimeText.IsDeltaDisplayedAsZero(delta.Value, settings.Overlay.EnableDynamicDeltaTimeUnits))
        {
            return palette.DeltaEqualText;
        }

        if (delta < TimeSpan.Zero)
        {
            return palette.DeltaAheadText;
        }

        if (delta > TimeSpan.Zero)
        {
            return palette.DeltaBehindText;
        }

        return palette.DeltaEqualText;
    }

    public static Color GetGradientDeltaColor(
        AppSettings settings,
        TimeSpan delta,
        Color aheadColor,
        Color baseColor,
        Color behindColor)
    {
        if (delta == TimeSpan.Zero)
        {
            return baseColor;
        }

        float thresholdSeconds = Math.Max(1, settings.Overlay.DeltaGradientThresholdSeconds);
        float magnitude = Math.Min(1f, (float)(Math.Abs(delta.TotalSeconds) / thresholdSeconds));
        float amount = DeltaGradientCurveMath.Evaluate(settings.Overlay.DeltaGradientCurve, magnitude);
        return delta < TimeSpan.Zero
            ? Blend(baseColor, aheadColor, amount)
            : Blend(baseColor, behindColor, amount);
    }

    internal static Color Blend(Color a, Color b, float amount)
    {
        float t = Math.Clamp(amount, 0f, 1f);
        return Color.FromArgb(
            (int)MathF.Round(a.R + (b.R - a.R) * t),
            (int)MathF.Round(a.G + (b.G - a.G) * t),
            (int)MathF.Round(a.B + (b.B - a.B) * t));
    }

    internal static Color FromHsv(float hue, float saturation, float value)
    {
        float h = ((hue % 360f) + 360f) % 360f;
        float c = value * saturation;
        float x = c * (1f - Math.Abs((h / 60f) % 2f - 1f));
        float m = value - c;

        (float r, float g, float b) = h switch
        {
            < 60f => (c, x, 0f),
            < 120f => (x, c, 0f),
            < 180f => (0f, c, x),
            < 240f => (0f, x, c),
            < 300f => (x, 0f, c),
            _ => (c, 0f, x)
        };

        return Color.FromArgb(
            (int)MathF.Round((r + m) * 255),
            (int)MathF.Round((g + m) * 255),
            (int)MathF.Round((b + m) * 255));
    }
}
