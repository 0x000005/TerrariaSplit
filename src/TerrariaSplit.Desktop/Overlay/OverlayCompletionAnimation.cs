using System.Diagnostics;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using TerrariaSplit.Application;
using TerrariaSplit.Configuration;
using TerrariaSplit.Domain.Formatting;
using TerrariaSplit.Localization;
using TerrariaSplit.Models;
using TerrariaSplit.UI.Rendering;

namespace TerrariaSplit.Desktop.Overlay;

internal sealed class OverlayCompletionAnimation
{
    private readonly Func<double> elapsedSeconds;
    private readonly SplitCompletionAnimation animation;
    private readonly TimeSpan duration;
    private readonly double initialListOpacity;
    private TextLayout? cachedText;

    public OverlayCompletionAnimation(AppSettings settings, SplitCompletionAnimation animation, Rect bounds,
        double initialListOpacity, Func<double>? elapsedSeconds = null)
    {
        long startedAt = Stopwatch.GetTimestamp();
        this.elapsedSeconds = elapsedSeconds ?? (() => Stopwatch.GetElapsedTime(startedAt).TotalSeconds);
        this.animation = animation;
        Bounds = bounds;
        this.initialListOpacity = initialListOpacity;
        duration = SplitCompletionTimeline.GetAnimationDuration(settings);
    }

    public Rect Bounds { get; }
    public double Seconds => elapsedSeconds();
    public bool IsFinishedAt(double seconds) => TimeSpan.FromSeconds(seconds) >= duration;
    public bool IsOutgoingAt(double seconds) => SplitCompletionTimeline.IsOutgoingListPhase(TimeSpan.FromSeconds(seconds), duration);
    public double GetListOpacity(double seconds) => ListOpacityAt(seconds, duration.TotalSeconds, initialListOpacity);

    internal static double ListOpacityAt(double seconds, double duration, double initialOpacity = 1)
    {
        TimeSpan elapsed = TimeSpan.FromSeconds(seconds);
        TimeSpan length = TimeSpan.FromSeconds(duration);
        return SplitCompletionTimeline.GetListOpacity(elapsed, length) *
            (SplitCompletionTimeline.IsOutgoingListPhase(elapsed, length) ? initialOpacity : 1);
    }

    internal static double OpacityAt(double seconds, double duration) =>
        SplitCompletionTimeline.GetAnimationOpacity(TimeSpan.FromSeconds(seconds), TimeSpan.FromSeconds(duration));

    internal static (double Offset, double Opacity) DeltaMotionAt(double seconds, double duration, double distance)
    {
        var motion = SplitCompletionTimeline.GetDeltaMotion(TimeSpan.FromSeconds(seconds), TimeSpan.FromSeconds(duration), (float)distance);
        return (motion.OffsetX, motion.Opacity);
    }

    public void Render(DrawingContext context, AppSettings settings, OverlayTextRenderer text,
        OverlayIconCache icons, Rect area, double centerX, double scale, DateTime? nowUtc = null, double? sampledSeconds = null)
    {
        double seconds = sampledSeconds ?? Seconds;
        double opacity = OpacityAt(seconds, duration.TotalSeconds);
        if (opacity <= 0.01) return;
        using var animationOpacity = context.PushOpacity(opacity);
        var bounds = new System.Drawing.Rectangle((int)area.X, (int)area.Y, (int)area.Width, (int)area.Height);
        Rect iconRect = OverlayLayout.ToRect(SplitCompletionTimeline.GetIconRect(settings, bounds, (float)centerX));
        int count = animation.Definition.IconFileNames.Count;
        if (count > 0)
        {
            (int index, float fade) = SplitCompletionTimeline.GetIconFrame(TimeSpan.FromSeconds(seconds), duration, count);
            DrawIcon(index, 1 - fade);
            if (fade > 0.01) DrawIcon(index + 1, fade);
        }

        TextLayout layout = cachedText ??= BuildTextLayout(settings, text, area, iconRect, centerX, scale);
        DrawLine(layout.Segment, animation.PersonalBestSegmentComparison, animation.SegmentTimeOutlineStyle, true);
        DrawLine(layout.Cumulative, animation.ReferenceSplitComparison, animation.SplitTimeOutlineStyle, false);

        void DrawIcon(int index, double alpha)
        {
            Bitmap? image = icons.Get(animation.Definition, index, lit: true, current: false, nowUtc);
            if (image is null || alpha <= 0.01) return;
            double fit = Math.Min(iconRect.Width / image.Size.Width, iconRect.Height / image.Size.Height);
            Size size = new(Math.Max(1, Math.Round(image.Size.Width * fit)), Math.Max(1, Math.Round(image.Size.Height * fit)));
            using var imageOpacity = context.PushOpacity(alpha);
            context.DrawImage(image, new Rect(iconRect.X + Math.Floor((iconRect.Width - size.Width) / 2),
                iconRect.Y + Math.Floor((iconRect.Height - size.Height) / 2), size.Width, size.Height));
        }

        void DrawLine(TimeLine line, SplitComparison comparison, string outlineStyle, bool bestSegment)
        {
            SplitCompletionTextSettings appearance = settings.Overlay.SplitCompletionText;
            UiColorSettings colors = settings.Overlay.Colors;
            OverlayTextRenderer.DrawShape(context, line.Label, line.LabelOrigin, 1,
                ToStyle(appearance.Hint, colors.SplitCompletionLabelText, colors.SplitCompletionLabelTextOutline, colors.SplitCompletionLabelTextShadow));
            OverlayTextStyle timeStyle = ToStyle(appearance.Time, colors.SplitCompletionTimeText,
                colors.SplitCompletionTimeTextOutline, colors.SplitCompletionTimeTextShadow);
            if (comparison.Delta < TimeSpan.Zero && appearance.Time.OutlineThicknessPercent > 0 && outlineStyle != SplitCompletionOutlineStyles.None)
            {
                System.Drawing.Color[] palette = SplitCompletionOutlineColorPalette.GetColors(outlineStyle, seconds);
                var gradient = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative) };
                for (int index = 0; index < palette.Length; index++)
                    gradient.GradientStops.Add(new GradientStop(Color.FromArgb(palette[index].A, palette[index].R, palette[index].G, palette[index].B), index / (double)(palette.Length - 1)));
                timeStyle = timeStyle with { OutlineBrush = gradient.ToImmutable() };
            }
            OverlayTextRenderer.DrawShape(context, line.Value, line.ValueOrigin, 1, timeStyle);
            if (line.Delta is null || comparison.Delta is not TimeSpan delta) return;
            (double offset, double alpha) = DeltaMotionAt(seconds, duration.TotalSeconds, SplitCompletionTimeline.GetDeltaSlideDistance((float)layout.DeltaPixels));
            if (alpha <= 0) return;
            OverlayTextStyle deltaStyle = OverlayStyles.Delta(settings, delta, completed: false, attached: false) with
            {
                OpacityPercent = appearance.Delta.OpacityPercent,
                ShadowPercent = appearance.Delta.ShadowPercent,
                OutlinePercent = appearance.Delta.OutlineThicknessPercent
            };
            if (bestSegment && delta < TimeSpan.Zero && settings.Overlay.ShowSegmentBestDeltaHighlight)
            {
                deltaStyle = deltaStyle with { Fill = OverlayStyles.SegmentBestHighlight(deltaStyle.Fill, animation.SegmentBestDeltaHighlightStyle, seconds) };
            }
            using var reveal = context.PushOpacity(alpha);
            OverlayTextRenderer.DrawShape(context, line.Delta, line.DeltaOrigin + new Vector(offset, 0), 1, deltaStyle);
        }
    }

    private TextLayout BuildTextLayout(AppSettings settings, OverlayTextRenderer text, Rect area, Rect iconRect, double centerX, double scale)
    {
        double left = area.Left + Math.Max(S(6), Math.Round(area.Width * 0.02));
        double right = area.Right - Math.Max(S(1), Math.Round(area.Width * 0.005));
        centerX = Math.Clamp(centerX, left, right);
        double top = iconRect.Bottom + Math.Max(S(4), Math.Round(area.Height * 0.012));
        double bottom = area.Bottom - S(1);
        string segmentValue = SplitTimerFormatter.Format(animation.SegmentTime);
        string cumulativeValue = SplitTimerFormatter.Format(animation.SplitTime);
        string segmentDelta = SplitCompletionTimeline.GetDeltaText(settings, animation.PersonalBestSegmentComparison, animation.ShowSegmentComparison);
        string cumulativeDelta = SplitCompletionTimeline.GetDeltaText(settings, animation.ReferenceSplitComparison, animation.ShowSplitComparison);
        double low = 8;
        double high = Math.Clamp(56 * scale, 24, 96);
        for (int index = 0; index < 12; index++)
        {
            double middle = (low + high) / 2;
            if (Fits(middle)) low = middle;
            else high = middle;
        }

        double pixels = low;
        var labelColumn = Column(settings.Overlay.SplitCompletionText.Hint, pixels * 0.64);
        var valueColumn = Column(settings.Overlay.SplitCompletionText.Time, pixels);
        var deltaColumn = Column(settings.Overlay.SplitCompletionText.Delta, pixels * 0.82);
        double labelHeight = Math.Ceiling(text.Measure("0", labelColumn, 1, 1).Height);
        double valueHeight = Math.Ceiling(text.Measure("0", valueColumn, 1, 1).Height) + S(2);
        double rowHeight = labelHeight + valueHeight + S(2);
        double gap = Math.Max(2, Math.Round(pixels * 0.16));
        double startY = top + Math.Max(0, (bottom - top - rowHeight * 2 - gap) / 2);
        return new TextLayout(Line(Localizer.Get("Segment time", settings), segmentValue, segmentDelta, startY),
            Line(Localizer.Get("Cumulative time", settings), cumulativeValue, cumulativeDelta, startY + rowHeight + gap), pixels * 0.82);

        int S(int value) => Math.Max(1, (int)Math.Round(value * scale, MidpointRounding.AwayFromZero));
        bool Fits(double size)
        {
            var value = Column(settings.Overlay.SplitCompletionText.Time, size);
            var hint = Column(settings.Overlay.SplitCompletionText.Hint, size * 0.64);
            var delta = Column(settings.Overlay.SplitCompletionText.Delta, size * 0.82);
            double first = text.Measure(segmentValue, value, 1, 1).Width;
            double second = text.Measure(cumulativeValue, value, 1, 1).Width;
            double firstDelta = text.Measure(segmentDelta, delta, 1, 1).Width;
            double secondDelta = text.Measure(cumulativeDelta, delta, 1, 1).Width;
            double deltaGap = firstDelta > 0 || secondDelta > 0 ? Math.Max(4, size * 0.28) : 0;
            double slide = SplitCompletionTimeline.GetDeltaSlideDistance((float)(size * 0.82));
            double requiredRight = Math.Max(first / 2 + (firstDelta > 0 ? deltaGap + firstDelta + slide : 0),
                second / 2 + (secondDelta > 0 ? deltaGap + secondDelta + slide : 0));
            double height = (text.Measure("0", hint, 1, 1).Height + text.Measure("0", value, 1, 1).Height + 4) * 2 + Math.Max(2, size * 0.16);
            return Math.Max(first, second) / 2 <= centerX - left && requiredRight <= right - centerX && height <= bottom - top;
        }
        TimeLine Line(string label, string value, string delta, double y)
        {
            OverlayTextRenderer.TextShape hint = text.Measure(label, labelColumn, 1, 1);
            OverlayTextRenderer.TextShape number = text.Measure(value, valueColumn, 1, 1);
            OverlayTextRenderer.TextShape? difference = string.IsNullOrEmpty(delta) ? null : text.Measure(delta, deltaColumn, 1, 1);
            Point valueOrigin = new(centerX - number.Width / 2, y + labelHeight + Math.Max(0, (rowHeight - labelHeight - number.Height) / 2));
            double deltaY = difference is null ? valueOrigin.Y : valueOrigin.Y + number.Geometry.Bounds.Center.Y - difference.Geometry.Bounds.Center.Y;
            return new TimeLine(hint, new Point(centerX - hint.Width / 2, y + (labelHeight - hint.Height) / 2), number, valueOrigin,
                difference, new Point(valueOrigin.X + number.Width + (difference is null ? 0 : Math.Max(4, pixels * 0.28)), deltaY));
        }
    }

    private static UiColumnSettings Column(SplitCompletionTextStyle style, double pixels) => new()
    {
        Show = true, FontFamily = style.FontFamily, FontSize = (float)(pixels * 72 / 96), Bold = style.Bold, Italic = style.Italic
    };

    private static OverlayTextStyle ToStyle(SplitCompletionTextStyle style, string fill, string outline, string shadow) => new(
        OverlayStyles.Parse(fill), OverlayStyles.Parse(outline), OverlayStyles.Parse(shadow),
        style.OpacityPercent, style.ShadowPercent, style.OutlineThicknessPercent, LinearEffects: true);

    private sealed record TextLayout(TimeLine Segment, TimeLine Cumulative, double DeltaPixels);
    private sealed record TimeLine(OverlayTextRenderer.TextShape Label, Point LabelOrigin,
        OverlayTextRenderer.TextShape Value, Point ValueOrigin, OverlayTextRenderer.TextShape? Delta, Point DeltaOrigin);
}
