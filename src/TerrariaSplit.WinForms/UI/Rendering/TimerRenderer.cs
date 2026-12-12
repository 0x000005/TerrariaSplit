using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace TerrariaSplit.UI.Rendering;

internal static class TimerRenderer
{
    public static void Render(
        Graphics graphics,
        OverlayRenderContext context,
        OverlayRenderResources resources)
    {
        if (!context.Settings.Overlay.Columns.Timer.Show && !context.Settings.Overlay.Columns.TimerMilliseconds.Show)
        {
            return;
        }

        Rectangle timerRect = context.Layout.TimerRect;
        Rectangle timeRect = GetTimerTextBounds(context, timerRect);
        var indicators = DrawTimerText(
            graphics,
            context,
            resources,
            GetTimerTextStyle(context, milliseconds: false),
            GetTimerTextStyle(context, milliseconds: true),
            timeRect);
        DrawIndicator(graphics, indicators.Mouse);
        DrawIndicator(graphics, indicators.Filter);
    }

    public static Rectangle GetTimerTextBounds(OverlayRenderContext context, Rectangle rect)
    {
        return GetTimerTextBounds(context.Settings, rect);
    }

    public static Rectangle GetTimerTextBounds(AppSettings settings, Rectangle rect) =>
        SplitLayoutCalculator.GetTimerTextBounds(settings, rect);

    public static float MeasureTimerTextGroupWidth(
        Graphics graphics,
        OverlayRenderContext context,
        OverlayRenderResources resources,
        Rectangle bounds)
    {
        if (!context.Settings.Overlay.Columns.Timer.Show && !context.Settings.Overlay.Columns.TimerMilliseconds.Show)
        {
            return bounds.Width;
        }

        string mainText = SplitTimerFormatter.FormatWithoutMilliseconds(context.TimerElapsed);
        string millisecondsText = SplitTimerFormatter.FormatMilliseconds(context.TimerElapsed);
        Font mainFont = resources.Fonts.GetColumnFont(context.Settings.Overlay.Columns.Timer, context.ScaleFactor);
        Font millisecondsFont = resources.Fonts.GetColumnFont(context.Settings.Overlay.Columns.TimerMilliseconds, context.ScaleFactor);

        float millisecondsWidth = context.Settings.Overlay.Columns.TimerMilliseconds.Show
            ? resources.MeasureStableTimerTextWidth(graphics, millisecondsText, millisecondsFont, bounds.Size)
            : 0f;
        float mainWidth = context.Settings.Overlay.Columns.Timer.Show
            ? resources.MeasureStableTimerTextWidth(graphics, mainText, mainFont, bounds.Size)
            : 0f;

        return mainWidth + TimerTextLayout.Gap(context.Settings) + millisecondsWidth;
    }

    public static Rectangle GetTimerPaintBounds(
        Graphics graphics,
        OverlayRenderContext context,
        OverlayRenderResources resources)
    {
        return GetTimerPaintFrame(graphics, context, resources).PaintBounds;
    }

    public static TimerPaintFrame GetTimerPaintFrame(
        Graphics graphics,
        OverlayRenderContext context,
        OverlayRenderResources resources)
    {
        if (!context.Settings.Overlay.Columns.Timer.Show && !context.Settings.Overlay.Columns.TimerMilliseconds.Show)
        {
            return TimerPaintFrame.Empty;
        }

        Rectangle timerRect = context.Layout.TimerRect;
        Rectangle timeRect = GetTimerTextBounds(context, timerRect);
        TimerTextGeometry geometry = CreateTimerTextGeometry(
            graphics,
            context,
            resources,
            GetTimerTextStyle(context, milliseconds: false),
            GetTimerTextStyle(context, milliseconds: true),
            timeRect);

        TimerPaintElement main = TimerPaintElement.Empty;
        if (context.Settings.Overlay.Columns.Timer.Show)
        {
            main = CreateStyledStringPaintElement(
                graphics,
                geometry.MainText,
                geometry.MainFont,
                geometry.MainStyle,
                geometry.MainX,
                geometry.MainY,
                resources.TypographicFormat,
                geometry.MainOpacity);
        }

        TimerPaintElement milliseconds = TimerPaintElement.Empty;
        if (context.Settings.Overlay.Columns.TimerMilliseconds.Show)
        {
            milliseconds = CreateStyledStringPaintElement(
                graphics,
                geometry.MillisecondsText,
                geometry.MillisecondsFont,
                geometry.MillisecondsStyle,
                geometry.MillisecondsX,
                geometry.MillisecondsY,
                resources.TypographicFormat,
                geometry.MillisecondsOpacity);
        }

        return new TimerPaintFrame(main, milliseconds,
            IndicatorElement(graphics, geometry.Indicators.Mouse),
            IndicatorElement(graphics, geometry.Indicators.Filter));
    }

    private static TextRenderStyle GetTimerTextStyle(OverlayRenderContext context, bool milliseconds)
    {
        TextRenderStyle style = OverlayTextStyles.GetTimerTextStyle(
            context.Settings,
            context.Statuses,
            context.CurrentSplitIndex,
            context.TimerPhase,
            context.TimerElapsed,
            context.Palette,
            milliseconds);
        return context.TimerFillOverride is Color fill
            ? style with { Fill = fill }
            : style;
    }

    private static (TimerIndicator Mouse, TimerIndicator Filter) DrawTimerText(
        Graphics graphics,
        OverlayRenderContext context,
        OverlayRenderResources resources,
        TextRenderStyle mainStyle,
        TextRenderStyle millisecondsStyle,
        Rectangle bounds)
    {
        TimerTextGeometry geometry = CreateTimerTextGeometry(
            graphics,
            context,
            resources,
            mainStyle,
            millisecondsStyle,
            bounds);

        if (context.Settings.Overlay.Columns.Timer.Show)
        {
            TextEffectRenderer.DrawStyledString(
                graphics,
                geometry.MainText,
                geometry.MainFont,
                geometry.MainStyle,
                geometry.MainX,
                geometry.MainY,
                resources.TypographicFormat,
                geometry.MainOpacity,
                supersampleEffects: false);
        }

        if (context.Settings.Overlay.Columns.TimerMilliseconds.Show)
        {
            TextEffectRenderer.DrawStyledString(
                graphics,
                geometry.MillisecondsText,
                geometry.MillisecondsFont,
                geometry.MillisecondsStyle,
                geometry.MillisecondsX,
                geometry.MillisecondsY,
                resources.TypographicFormat,
                geometry.MillisecondsOpacity,
                supersampleEffects: false);
        }

        return geometry.Indicators;
    }

    private static TimerTextGeometry CreateTimerTextGeometry(
        Graphics graphics,
        OverlayRenderContext context,
        OverlayRenderResources resources,
        TextRenderStyle mainStyle,
        TextRenderStyle millisecondsStyle,
        Rectangle bounds)
    {
        string mainText = SplitTimerFormatter.FormatWithoutMilliseconds(context.TimerElapsed);
        string millisecondsText = SplitTimerFormatter.FormatMilliseconds(context.TimerElapsed);
        Font mainFont = resources.Fonts.GetColumnFont(context.Settings.Overlay.Columns.Timer, context.ScaleFactor);
        Font millisecondsFont = resources.Fonts.GetColumnFont(context.Settings.Overlay.Columns.TimerMilliseconds, context.ScaleFactor);
        float mainOpacity = OverlayTextStyles.GetTimerTextOpacity(context.Settings, milliseconds: false);
        float millisecondsOpacity = OverlayTextStyles.GetTimerTextOpacity(context.Settings, milliseconds: true);

        float millisecondsWidth = context.Settings.Overlay.Columns.TimerMilliseconds.Show
            ? resources.MeasureStableTimerTextWidth(graphics, millisecondsText, millisecondsFont, bounds.Size)
            : 0f;
        float mainWidth = context.Settings.Overlay.Columns.Timer.Show
            ? resources.MeasureStableTimerTextWidth(graphics, mainText, mainFont, bounds.Size)
            : 0f;

        var columns = context.Settings.Overlay.Columns;
        FontMetrics mainMetrics = columns.Timer.Show ? resources.GetFontMetrics(graphics, mainFont) : default;
        FontMetrics fractionMetrics = columns.TimerMilliseconds.Show ? resources.GetFontMetrics(graphics, millisecondsFont) : default;
        FontMetrics Ink(Font font, FontMetrics metrics)
        {
            if (metrics == default) return default;
            var (top, height) = resources.GetTimerDigitsVisualBounds(graphics, font);
            return TimerTextLayout.Ink(metrics, top, height);
        }

        var line = TimerTextLayout.Place(bounds, Ink(mainFont, mainMetrics), Ink(millisecondsFont, fractionMetrics));
        float fractionX = bounds.Left + mainWidth + TimerTextLayout.Gap(context.Settings);
        var indicators = line.Indicators(context.Settings, fractionX + millisecondsWidth,
            context.MouseClickThrough, context.CheatFilterIndicator);
        return new TimerTextGeometry(mainText, millisecondsText, mainFont, millisecondsFont,
            mainStyle, millisecondsStyle, bounds.Left, line.Baseline - mainMetrics.Ascent,
            fractionX, line.Baseline - fractionMetrics.Ascent, mainOpacity, millisecondsOpacity, indicators);
    }

    private static void DrawIndicator(Graphics graphics, TimerIndicator indicator)
    {
        if (indicator.Bounds.IsEmpty) return;
        SmoothingMode previousSmoothingMode = graphics.SmoothingMode;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        try
        {
            using var dotBrush = new SolidBrush(TextEffectRenderer.WithOpacity(indicator.Color, indicator.Opacity));
            graphics.FillEllipse(dotBrush, indicator.Bounds);
        }
        finally
        {
            graphics.SmoothingMode = previousSmoothingMode;
        }
    }

    private static TimerPaintElement CreateStyledStringPaintElement(
        Graphics graphics,
        string text,
        Font font,
        TextRenderStyle style,
        float x,
        float y,
        StringFormat format,
        float opacity)
    {
        if (string.IsNullOrEmpty(text) || opacity <= 0.01f)
        {
            return TimerPaintElement.Empty;
        }

        using GraphicsPath path = TextEffectRenderer.CreateTextPath(graphics, text, font, x, y, format);
        if (path.PointCount == 0)
        {
            return TimerPaintElement.Empty;
        }

        RectangleF paintBounds = style.ShadowPercent > 0 || style.OutlineThicknessPercent > 0
            ? TextEffectGeometry.GetTextEffectLayerBounds(graphics, path, font, style)
            : path.GetBounds();
        return new TimerPaintElement(
            true,
            text,
            style,
            opacity,
            ToPaintRectangle(paintBounds, GetDevicePixelGuard(graphics)));
    }

    private static TimerPaintElement IndicatorElement(Graphics graphics, TimerIndicator indicator)
    {
        if (indicator.Bounds.IsEmpty) return TimerPaintElement.Empty;
        return new TimerPaintElement(true, string.Empty,
            new TextRenderStyle(indicator.Color, Color.Empty, Color.Empty, 0, 0),
            indicator.Opacity, ToPaintRectangle(indicator.Bounds, GetDevicePixelGuard(graphics)));
    }

    private static Rectangle ToPaintRectangle(RectangleF bounds, int guard)
    {
        return Rectangle.FromLTRB(
            (int)Math.Floor(bounds.Left) - guard,
            (int)Math.Floor(bounds.Top) - guard,
            (int)Math.Ceiling(bounds.Right) + guard,
            (int)Math.Ceiling(bounds.Bottom) + guard);
    }

    private static int GetDevicePixelGuard(Graphics graphics)
    {
        float dpiScale = Math.Max(graphics.DpiX, graphics.DpiY) / 96f;
        return Math.Clamp((int)Math.Ceiling(3f * dpiScale), 3, 12);
    }

    private readonly record struct TimerTextGeometry(
        string MainText,
        string MillisecondsText,
        Font MainFont,
        Font MillisecondsFont,
        TextRenderStyle MainStyle,
        TextRenderStyle MillisecondsStyle,
        float MainX,
        float MainY,
        float MillisecondsX,
        float MillisecondsY,
        float MainOpacity,
        float MillisecondsOpacity,
        (TimerIndicator Mouse, TimerIndicator Filter) Indicators);
}

internal readonly record struct TimerPaintFrame(
    TimerPaintElement Main,
    TimerPaintElement Milliseconds,
    TimerPaintElement Indicator,
    TimerPaintElement PyramidFilterIndicator)
{
    public static TimerPaintFrame Empty => new(
        TimerPaintElement.Empty,
        TimerPaintElement.Empty,
        TimerPaintElement.Empty,
        TimerPaintElement.Empty);

    public Rectangle PaintBounds
    {
        get
        {
            Rectangle bounds = Rectangle.Empty;
            AddElementBounds(ref bounds, Main);
            AddElementBounds(ref bounds, Milliseconds);
            AddElementBounds(ref bounds, Indicator);
            AddElementBounds(ref bounds, PyramidFilterIndicator);
            return bounds;
        }
    }

    private static void AddElementBounds(ref Rectangle bounds, TimerPaintElement element)
    {
        if (!element.HasPaint)
        {
            return;
        }

        bounds = bounds.IsEmpty ? element.Bounds : Rectangle.Union(bounds, element.Bounds);
    }
}

internal readonly record struct TimerPaintElement(
    bool Visible,
    string Text,
    TextRenderStyle Style,
    float Opacity,
    Rectangle Bounds)
{
    public static TimerPaintElement Empty => new(
        false,
        string.Empty,
        default,
        0f,
        Rectangle.Empty);

    public bool HasPaint => Visible && Bounds.Width > 0 && Bounds.Height > 0 && Opacity > 0.01f;
}
