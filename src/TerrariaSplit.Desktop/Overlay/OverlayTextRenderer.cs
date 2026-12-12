using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using TerrariaSplit.Configuration;
using TerrariaSplit.UI.Rendering;
using FontMetrics = TerrariaSplit.UI.Rendering.FontMetrics;

namespace TerrariaSplit.Desktop.Overlay;

internal readonly record struct OverlayTextStyle(
    Color Fill,
    Color Outline,
    Color Shadow,
    int OpacityPercent,
    int ShadowPercent,
    int OutlinePercent,
    bool LinearEffects = false,
    IImmutableBrush? OutlineBrush = null);

internal sealed class OverlayTextRenderer
{
    private readonly Dictionary<TextKey, TextShape> shapes = new();
    private readonly Dictionary<FontKey, (double Width, FontMetrics Ink)> timerMetrics = new();
    private readonly Dictionary<string, FontFamily> families = new(StringComparer.OrdinalIgnoreCase);

    public void Clear()
    {
        shapes.Clear();
        timerMetrics.Clear();
    }

    public TextShape Measure(string text, UiColumnSettings column, double scale, double minimumPointSize = 6)
    {
        double size = Math.Clamp(column.FontSize * scale, minimumPointSize, 144) * 96d / 72d;
        var key = new TextKey(text, column.FontFamily, size, column.Bold, column.Italic);
        if (shapes.TryGetValue(key, out TextShape? shape))
        {
            return shape;
        }

        // A bounded cache also covers the continually changing centiseconds and deltas.
        if (shapes.Count >= 768)
        {
            // Evict only old text; timer digit outlines remain hot across deltas.
            foreach (TextKey old in shapes.Keys.Where(candidate => candidate.Text.Length > 1).Take(384).ToArray())
                shapes.Remove(old);
        }

        var typeface = new Typeface(
            ResolveFamily(column.FontFamily),
            column.Italic ? FontStyle.Italic : FontStyle.Normal,
            column.Bold ? FontWeight.Bold : FontWeight.Normal);
        var formatted = new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            typeface,
            size,
            Brushes.White);
        shape = new TextShape(
            formatted.BuildGeometry(default) ?? new StreamGeometry(),
            formatted.WidthIncludingTrailingWhitespace,
            formatted.Height,
            formatted.Baseline,
            size);
        shapes.Add(key, shape);
        return shape;
    }

    public void Draw(
        DrawingContext context,
        string text,
        UiColumnSettings column,
        double scale,
        Rect bounds,
        string alignment,
        OverlayTextStyle style)
    {
        if (!column.Show || string.IsNullOrEmpty(text) || bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        TextShape shape = Measure(text, column, scale);
        double outline = OutlineRadius(shape.FontSize, style);
        double shadow = ShadowOpacity(style) > 0 ? ShadowOffset(shape.FontSize, style) : 0;
        double bleed = Math.Ceiling(outline * 2 + shadow + 2) / 2;
        double fit = Math.Min(1, Math.Min(
            Math.Max(1, bounds.Width - bleed * 2) / Math.Max(1, shape.Width),
            1));
        double width = shape.Width * fit;
        double x = alignment switch
        {
            UiColumnAlignment.Right => bounds.Right - width - bleed,
            UiColumnAlignment.Center => bounds.X + (bounds.Width - width) / 2,
            _ => bounds.X + bleed
        };
        double y = bounds.Y + (bounds.Height - shape.Height * fit) / 2;
        DrawShape(context, shape, new Point(x, y), fit, style);
    }

    public double MeasureTimerWidth(string value, UiColumnSettings column, double scale)
    {
        double digitWidth = GetTimerMetrics(column, scale).Width;
        double width = 0;
        foreach (char character in value)
            width += char.IsAsciiDigit(character) ? digitWidth : Measure(character.ToString(), column, scale).Width;
        return width;
    }

    internal void DrawFitted(DrawingContext context, string value, UiColumnSettings column, double scale,
        Rect bounds, string alignment, OverlayTextStyle style)
    {
        if (!column.Show || string.IsNullOrEmpty(value) || bounds.Width <= 0 || bounds.Height <= 0 || style.OpacityPercent <= 0) return;
        TextShape shape = Measure(value, column, scale);
        if (!Fits(shape))
        {
            double low = 0.01;
            double high = 1;
            for (int index = 0; index < 12; index++)
            {
                double middle = (low + high) / 2;
                if (Fits(Measure(value, column, scale * middle, 1))) low = middle;
                else high = middle;
            }
            shape = Measure(value, column, scale * Math.Clamp(Math.Round(low, 3), 0.01, 1), 1);
        }
        Rect painted = EffectBounds(shape);
        double x = alignment switch
        {
            UiColumnAlignment.Right => bounds.Right - painted.Right,
            UiColumnAlignment.Center => bounds.X + (bounds.Width - painted.Width) / 2 - painted.X,
            _ => bounds.X - painted.X
        };
        double y = bounds.Y + (bounds.Height - painted.Height) / 2 - painted.Y;
        DrawShape(context, shape, new Point(x, y), 1, style);

        bool Fits(TextShape candidate)
        {
            Rect extent = EffectBounds(candidate);
            double safety = Math.Max(2, candidate.FontSize * 72 / 96 * 0.08);
            return extent.Width + safety <= bounds.Width && extent.Height + safety <= bounds.Height;
        }

        Rect EffectBounds(TextShape candidate)
        {
            Rect ink = candidate.Geometry.Bounds;
            double shadow = ShadowOpacity(style) > 0 ? ShadowOffset(candidate.FontSize, style) : 0;
            if (shadow > 0) ink = ink.Union(ink.Translate(new Vector(shadow, shadow)));
            double padding = Math.Ceiling(Math.Max(OutlineRadius(candidate.FontSize, style), shadow) + 3);
            return new Rect(Math.Floor(ink.Left - padding), Math.Floor(ink.Top - padding),
                Math.Ceiling(ink.Right + padding) - Math.Floor(ink.Left - padding),
                Math.Ceiling(ink.Bottom + padding) - Math.Floor(ink.Top - padding));
        }
    }

    public double DrawTimerText(DrawingContext context, string value, UiColumnSettings column, double scale,
        double x, double baseline, OverlayTextStyle style)
    {
        double digitWidth = GetTimerMetrics(column, scale).Width;
        foreach (char character in value)
        {
            TextShape shape = Measure(character.ToString(), column, scale);
            double advance = char.IsAsciiDigit(character) ? digitWidth : shape.Width;
            DrawShape(context, shape, new Point(x + (advance - shape.Width) / 2, baseline - shape.Baseline), 1, style);
            x += advance;
        }

        return x;
    }

    public static void DrawShape(
        DrawingContext context,
        TextShape shape,
        Point origin,
        double scale,
        OverlayTextStyle style)
    {
        if (style.OpacityPercent <= 0)
        {
            return;
        }

        using var opacity = context.PushOpacity(Math.Clamp(style.OpacityPercent / 100d, 0, 1));
        using var transform = context.PushTransform(
            Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(origin.X, origin.Y));
        double shadow = ShadowOpacity(style);
        if (shadow > 0)
        {
            double offset = ShadowOffset(shape.FontSize, style);
            using var shadowTransform = context.PushTransform(Matrix.CreateTranslation(offset, offset));
            using var shadowOpacity = context.PushOpacity(shadow);
            context.DrawGeometry(new ImmutableSolidColorBrush(style.Shadow), null, shape.Geometry);
        }

        double outline = OutlineRadius(shape.FontSize, style);
        IPen? pen = outline > 0
            ? new ImmutablePen(style.OutlineBrush ?? new ImmutableSolidColorBrush(style.Outline), outline * 2, lineJoin: PenLineJoin.Round)
            : null;
        // GDI paints the outline first, then the fill; Avalonia DrawGeometry's
        // combined fill/stroke paints in the opposite order.
        if (pen is not null) context.DrawGeometry(null, pen, shape.Geometry);
        context.DrawGeometry(new ImmutableSolidColorBrush(style.Fill), null, shape.Geometry);
    }

    internal (double Width, FontMetrics Ink) GetTimerMetrics(UiColumnSettings column, double scale)
    {
        var key = new FontKey(column.FontFamily, column.FontSize * scale, column.Bold, column.Italic);
        if (timerMetrics.TryGetValue(key, out var cached)) return cached;

        double width = Enumerable.Range(0, 10).Max(digit =>
            Measure(digit.ToString(CultureInfo.InvariantCulture), column, scale).Width);
        var digits = Measure(TimerTextLayout.Digits, column, scale);
        var bounds = digits.Geometry.Bounds;
        var ink = TimerTextLayout.Ink(new((float)digits.Baseline, (float)(digits.Height - digits.Baseline)),
            (float)bounds.Top, (float)bounds.Height);
        return timerMetrics[key] = (width, ink);
    }

    internal FontFamily ResolveFamily(string? configured)
    {
        string name = string.IsNullOrWhiteSpace(configured) ? UiFontDefaults.DefaultFamilyName : configured;
        if (families.TryGetValue(name, out FontFamily? family)) return family;
        IReadOnlyList<FontFamily> installed = FontManager.Current.SystemFonts;
        family = installed.FirstOrDefault(candidate => string.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase));
        // Liberation/Nimbus Sans have numeral advances close to the Windows
        // default. The Linux generic sans fallback (often DejaVu Sans) is much
        // wider and changes the timer anchor and completion text sizing.
        foreach (string fallback in new[] { "Liberation Sans", "Nimbus Sans", "Noto Sans" })
            family ??= installed.FirstOrDefault(candidate => string.Equals(candidate.Name, fallback, StringComparison.OrdinalIgnoreCase));
        family ??= FontFamily.Default;
        families[name] = family;
        return family;
    }

    private static double ShadowOpacity(OverlayTextStyle style)
    {
        double amount = Math.Clamp(style.ShadowPercent, 0, 100) / 10d;
        if (style.LinearEffects) return amount / 10;
        return amount <= 0 ? 0 : amount <= 1 ? Math.Clamp(0.08 + 0.58 * Math.Pow(amount, 0.85), 0, 0.66)
            : Math.Clamp(0.66 + 0.34 * ((amount - 1) / 4), 0, 1);
    }

    private static double ShadowOffset(double fontPixels, OverlayTextStyle style) => style.ShadowPercent <= 0 ? 0
        : Math.Clamp(Math.Clamp(fontPixels * 0.08, 1, 4) * Math.Clamp(style.ShadowPercent, 0, 100) / 20d * 0.6, 1, 5);

    private static double OutlineRadius(double fontPixels, OverlayTextStyle style) => style.OutlinePercent <= 0 ? 0
        : Math.Clamp(fontPixels * 0.075 * Math.Clamp(style.OutlinePercent, 0, 100) / 40d + (style.LinearEffects ? 0 : 0.15), 0.2, 8);

    internal sealed record TextShape(Geometry Geometry, double Width, double Height, double Baseline, double FontSize);

    private readonly record struct TextKey(string Text, string Family, double Size, bool Bold, bool Italic);
    private readonly record struct FontKey(string Family, double Size, bool Bold, bool Italic);
}
