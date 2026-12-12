using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using TerrariaSplit.Desktop.Overlay;
using TerrariaSplit.UI.Rendering;

namespace TerrariaSplit.Desktop.Management;

internal enum AppearancePreviewKind { Gradient, Outline, BestSegment }

/// <summary>Reads only the settings draft and shares the overlay's text, image and animation math.</summary>
internal sealed class AppearancePreview : Control
{
    private static readonly OverlayTextStyle DisabledPreview = new(
        Color.Parse(ManagementDesign.DisabledTextRgb), Colors.Transparent, Colors.Transparent, 100, 0, 0);
    private readonly AppSettings settings;
    private readonly AppearancePreviewKind kind;
    private readonly OverlayTextRenderer text = new();
    private readonly DispatcherTimer timer;
    private readonly Stopwatch elapsed = new();

    public AppearancePreview(AppSettings settings, AppearancePreviewKind kind)
    {
        this.settings = settings;
        this.kind = kind;
        Height = kind == AppearancePreviewKind.Gradient ? 110 : 62;
        MinWidth = 280;
        ClipToBounds = true;
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += OnTick;
    }

    public string OutlineStyle { get; set; } = SplitCompletionOutlineStyles.Rainbow;
    public string BestSegmentStyle { get; set; } = SegmentBestDeltaHighlightStyles.Aurora;

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        Rect bounds = new(Bounds.Size);
        context.DrawRectangle(new SolidColorBrush(Color.Parse("#1C1C1C")), new Pen(ManagementUi.Divider), bounds, 5, 5);
        if (bounds.Width < 1 || bounds.Height < 1) return;
        Rect area = bounds.Deflate(8);
        switch (kind)
        {
            case AppearancePreviewKind.Gradient: DrawGradient(context, area); break;
            case AppearancePreviewKind.Outline: DrawOutline(context, area); break;
            case AppearancePreviewKind.BestSegment: DrawBestSegment(context, area); break;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        elapsed.Restart();
        timer.Start();
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        timer.Stop();
        elapsed.Stop();
        text.Clear();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnTick(object? sender, EventArgs e)
    {
        InvalidateVisual();
    }

    private void DrawGradient(DrawingContext context, Rect area)
    {
        OverlaySettings overlay = settings.Overlay;
        int threshold = Math.Clamp(overlay.DeltaGradientThresholdSeconds, 1, 3600);
        string extent = TimeText.FormatSplit(TimeSpan.FromSeconds(threshold));
        DrawLabel(context, "−" + extent, new Rect(area.X + 100, area.Y, 100, 20), UiColumnAlignment.Left);
        DrawLabel(context, "0", new Rect(area.X + 100, area.Y, area.Width - 100, 20), UiColumnAlignment.Center);
        DrawLabel(context, "+" + extent, new Rect(area.X + 100, area.Y, area.Width - 100, 20), UiColumnAlignment.Right);
        Bar(overlay.Colors.DeltaAheadText, overlay.Colors.DeltaEqualText, overlay.Colors.DeltaBehindText,
            overlay.EnableDeltaGradientColor || overlay.EnableCurrentDeltaGradientColor, T("Delta"), area.Y + 29);
        Bar(overlay.Colors.TimerAheadText, overlay.Colors.TimerEqualText, overlay.Colors.TimerBehindText,
            overlay.EnableTimerGradientColor, T("Main timer"), area.Y + 62);

        void Bar(string ahead, string equal, string behind, bool enabled, string label, double y)
        {
            DrawLabel(context, label, new Rect(area.X, y - 2, 96, 22));
            var rect = new Rect(area.X + 100, y, Math.Max(1, area.Width - 100), 18);
            if (!enabled)
            {
                context.DrawRectangle(ManagementUi.DisabledSelected, new Pen(ManagementUi.Divider), rect, 3, 3);
                return;
            }
            var brush = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative) };
            for (int index = 0; index <= 32; index++)
            {
                double signed = index / 16d - 1;
                float amount = DeltaGradientCurveMath.Evaluate(overlay.DeltaGradientCurve, (float)Math.Abs(signed));
                Color from = OverlayStyles.Parse(equal);
                Color to = OverlayStyles.Parse(signed < 0 ? ahead : behind);
                brush.GradientStops.Add(new GradientStop(Blend(from, to, amount), index / 32d));
            }
            context.DrawRectangle(brush, new Pen(ManagementUi.Divider), rect, 3, 3);
        }
    }

    private void DrawOutline(DrawingContext context, Rect area)
    {
        OverlaySettings overlay = settings.Overlay;
        SplitCompletionTextStyle appearance = overlay.SplitCompletionText.Time;
        UiColorSettings colors = overlay.Colors;
        text.DrawFitted(context, "0:01:23.45", Column(appearance, 20), 1, area, UiColumnAlignment.Center,
            overlay.ShowSplitCompletionAnimation
                ? WithOutline(CompletionStyle(appearance, colors.SplitCompletionTimeText, colors.SplitCompletionTimeTextOutline, colors.SplitCompletionTimeTextShadow))
                : DisabledPreview);
    }

    private OverlayTextStyle WithOutline(OverlayTextStyle style, string? configured = null)
    {
        string outline = SplitCompletionOutlineStyles.Normalize(configured ?? OutlineStyle);
        if (outline == SplitCompletionOutlineStyles.None || style.OutlinePercent <= 0) return style;
        System.Drawing.Color[] colors = SplitCompletionOutlineColorPalette.GetColors(outline, elapsed.Elapsed.TotalSeconds);
        var brush = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative) };
        for (int index = 0; index < colors.Length; index++)
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(colors[index].A, colors[index].R, colors[index].G, colors[index].B), index / (double)(colors.Length - 1)));
        return style with { OutlineBrush = brush.ToImmutable() };
    }

    private void DrawBestSegment(DrawingContext context, Rect area)
    {
        for (int index = 0; index < 2; index++)
        {
            TimeSpan delta = TimeSpan.FromSeconds(index == 0 ? -1.23 : 1.23);
            OverlayTextStyle style = OverlayStyles.Delta(settings, delta, true, false);
            if (settings.Overlay.ShowSegmentBestDeltaHighlight)
                style = style with { Fill = OverlayStyles.SegmentBestHighlight(style.Fill, BestSegmentStyle, elapsed.Elapsed.TotalSeconds) };
            else style = DisabledPreview;
            text.DrawFitted(context, index == 0 ? "-0:01.23" : "+0:01.23", CopyColumn(settings.Overlay.Columns.Delta, 16), 1,
                new Rect(area.X + index * area.Width / 2, area.Y, area.Width / 2, area.Height), UiColumnAlignment.Center, style);
        }
    }

    private void DrawLabel(DrawingContext context, string label, Rect area, string alignment = UiColumnAlignment.Left) => text.DrawFitted(context, label,
        new UiColumnSettings { Show = true, FontSize = 10 }, 1, area, alignment, new OverlayTextStyle(Color.Parse("#B7BCC8"), Colors.Transparent, Colors.Transparent, 100, 0, 0));

    private string T(string key) => Localizer.Get(key, settings);
    private static UiColumnSettings Column(SplitCompletionTextStyle style, float size) => new() { Show = true, FontSize = size, FontFamily = style.FontFamily, Bold = style.Bold, Italic = style.Italic };
    private static UiColumnSettings CopyColumn(UiColumnSettings column, float size) => new() { Show = true, FontSize = size, FontFamily = column.FontFamily, Bold = column.Bold, Italic = column.Italic };
    private static OverlayTextStyle CompletionStyle(SplitCompletionTextStyle style, string fill, string outline, string shadow) => new(OverlayStyles.Parse(fill), OverlayStyles.Parse(outline), OverlayStyles.Parse(shadow), style.OpacityPercent, style.ShadowPercent, style.OutlineThicknessPercent, true);
    private static Color Blend(Color from, Color to, float amount) => Color.FromArgb(
        (byte)Math.Round(from.A + (to.A - from.A) * amount), (byte)Math.Round(from.R + (to.R - from.R) * amount),
        (byte)Math.Round(from.G + (to.G - from.G) * amount), (byte)Math.Round(from.B + (to.B - from.B) * amount));
}
