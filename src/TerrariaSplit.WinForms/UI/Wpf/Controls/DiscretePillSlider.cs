using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;
using WpfCursors = System.Windows.Input.Cursors;
using WpfFlowDirection = System.Windows.FlowDirection;
using WpfFontFamily = System.Windows.Media.FontFamily;
using WpfPen = System.Windows.Media.Pen;
using WpfPoint = System.Windows.Point;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace TerrariaSplit.UI.Wpf.Controls;

internal sealed class DiscretePillSlider : FrameworkElement
{
    private const double TrackHeight = 24;
    private const double TrackRadius = TrackHeight / 2.0;
    private const double ThumbInset = 0.0;
    private const double LabelFontSize = 11.5;

    private static readonly WpfBrush FallbackAccentBrush = CreateFrozenBrush(0xFF, 0x4C, 0xC2, 0xFF);
    private static readonly WpfBrush FallbackAccentHoverBrush = CreateFrozenBrush(0xFF, 0x60, 0xCD, 0xFF);
    private static readonly WpfBrush FallbackAccentTextBrush = CreateFrozenBrush(0xFF, 0x00, 0x00, 0x00);
    private static readonly WpfBrush FallbackTrackBrush = CreateFrozenBrush(0xFF, 0x32, 0x32, 0x32);
    private static readonly WpfBrush FallbackHoverBrush = CreateFrozenBrush(0xFF, 0x38, 0x38, 0x38);
    private static readonly WpfBrush FilledRangeBrush = CreateFrozenBrush(0xFF, 0x3A, 0x73, 0x96);
    private static readonly WpfBrush FilledRangeHoverBrush = CreateFrozenBrush(0xFF, 0x4A, 0x83, 0xA6);
    private static readonly WpfBrush DisabledFillBrush = CreateFrozenBrush(0xFF, 0x46, 0x46, 0x46);
    private static readonly WpfBrush DisabledThumbBrush = CreateFrozenBrush(0xFF, 0x5E, 0x5E, 0x5E);
    private static readonly WpfBrush DisabledTextBrush = CreateFrozenBrush(0xD0, 0xFF, 0xFF, 0xFF);
    private static readonly WpfBrush UnfilledTextBrush = CreateFrozenBrush(0xD0, 0xFF, 0xFF, 0xFF);
    private static readonly WpfBrush UnfilledHoverTextBrush = CreateFrozenBrush(0xFF, 0xFF, 0xFF, 0xFF);
    private static readonly WpfPen TrackBorderPen = CreateFrozenPen(0x1A, 0xFF, 0xFF, 0xFF, 1.0);
    private static readonly WpfPen ThumbBorderPen = CreateFrozenPen(0x28, 0xFF, 0xFF, 0xFF, 0.8);
    private static readonly WpfFontFamily FallbackFontFamily = new("Segoe UI, Microsoft YaHei UI");

    private IReadOnlyList<string> labels = Array.Empty<string>();
    private int selectedIndex;
    private int hoveredIndex = -1;
    private bool isDragging;
    private bool fillFromStart;

    public DiscretePillSlider()
    {
        Height = 26;
        MinWidth = 120;
        Cursor = WpfCursors.Hand;
        SnapsToDevicePixels = false;
        IsEnabledChanged += (_, _) =>
        {
            Opacity = IsEnabled ? 1.0 : 0.42;
            InvalidateVisual();
        };
    }

    public event Action<int>? SelectedIndexChanged;

    public bool FillFromStart
    {
        get => fillFromStart;
        set
        {
            if (fillFromStart == value) return;
            fillFromStart = value;
            InvalidateVisual();
        }
    }

    public IReadOnlyList<string> Labels
    {
        get => labels;
        set
        {
            labels = value ?? Array.Empty<string>();
            selectedIndex = ClampIndex(selectedIndex);
            InvalidateVisual();
        }
    }

    public int SelectedIndex
    {
        get => selectedIndex;
        set
        {
            int clamped = ClampIndex(value);
            if (clamped == selectedIndex)
            {
                return;
            }

            selectedIndex = clamped;
            InvalidateVisual();
            SelectedIndexChanged?.Invoke(selectedIndex);
        }
    }

    public void SetSelectedIndexSilently(int index)
    {
        int clamped = ClampIndex(index);
        if (clamped == selectedIndex)
        {
            return;
        }

        selectedIndex = clamped;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        double width = ActualWidth;
        double height = ActualHeight;
        int count = labels.Count;
        if (width <= TrackHeight || height <= 0 || count <= 0)
        {
            return;
        }

        double trackTop = (height - TrackHeight) / 2.0;
        double slotWidth = width / count;

        // 1. Unfilled outer capsule track (matches ChipToggleStyle SurfaceRaisedBrush)
        WpfBrush trackBrush = TryFindResource("SurfaceRaisedBrush") as WpfBrush ?? FallbackTrackBrush;
        dc.DrawRoundedRectangle(
            trackBrush,
            TrackBorderPen,
            new Rect(0, trackTop, width, TrackHeight),
            TrackRadius,
            TrackRadius);

        // 2. Fill the accepted range, or the completed stages through the selected endpoint.
        WpfBrush fillBrush = IsEnabled ? FilledRangeBrush : DisabledFillBrush;
        double fillX = FillFromStart ? 0 : selectedIndex * slotWidth;
        double fillWidth = Math.Clamp(FillFromStart ? (selectedIndex + 1) * slotWidth : width - fillX, TrackHeight, width);
        dc.DrawRoundedRectangle(
            fillBrush,
            null,
            new Rect(fillX, trackTop, fillWidth, TrackHeight),
            TrackRadius,
            TrackRadius);

        // 3. Unified hover highlight on non-selected slot (matches ThumbInset pill geometry & theme SurfaceHoverBrush)
        if (IsEnabled && hoveredIndex >= 0 && hoveredIndex < count && hoveredIndex != selectedIndex)
        {
            double hoverHeight = TrackHeight - ThumbInset * 2.0;
            double hoverRadius = hoverHeight / 2.0;
            double hoverX = hoveredIndex * slotWidth + ThumbInset;
            double hoverWidth = Math.Max(hoverHeight, slotWidth - ThumbInset * 2.0);
            WpfBrush surfaceHoverBrush = TryFindResource("SurfaceHoverBrush") as WpfBrush ?? FallbackHoverBrush;
            dc.DrawRoundedRectangle(
                IsInFilledRange(hoveredIndex) ? FilledRangeHoverBrush : surfaceHoverBrush,
                null,
                new Rect(hoverX, trackTop + ThumbInset, hoverWidth, hoverHeight),
                hoverRadius,
                hoverRadius);
        }

        // 4. Solid accent-blue pill thumb flush with the full track height
        double thumbHeight = TrackHeight - ThumbInset * 2.0;
        double thumbRadius = thumbHeight / 2.0;
        double thumbX = selectedIndex * slotWidth + ThumbInset;
        double thumbWidth = Math.Max(thumbHeight, slotWidth - ThumbInset * 2.0);
        var thumbRect = new Rect(thumbX, trackTop + ThumbInset, thumbWidth, thumbHeight);

        WpfBrush accentBrush = TryFindResource("AccentBrush") as WpfBrush ?? FallbackAccentBrush;
        WpfBrush accentHoverBrush = TryFindResource("AccentHoverBrush") as WpfBrush ?? FallbackAccentHoverBrush;
        WpfBrush thumbBrush = !IsEnabled
            ? DisabledThumbBrush
            : (hoveredIndex == selectedIndex || isDragging)
                ? accentHoverBrush
                : accentBrush;

        dc.DrawRoundedRectangle(
            thumbBrush,
            IsEnabled ? ThumbBorderPen : null,
            thumbRect,
            thumbRadius,
            thumbRadius);

        // 5. Embedded tier labels centered in each slot
        WpfFontFamily fontFamily = TryFindResource("PrimaryFontFamily") as WpfFontFamily ?? FallbackFontFamily;
        WpfBrush accentTextBrush = TryFindResource("AccentTextBrush") as WpfBrush ?? FallbackAccentTextBrush;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double maxTextWidth = Math.Max(8.0, slotWidth - 10.0);

        for (int i = 0; i < count; i++)
        {
            string text = labels[i];
            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            bool isSelected = i == selectedIndex;
            bool isFilled = IsInFilledRange(i);
            FontWeight weight = isSelected || isFilled ? FontWeights.SemiBold : FontWeights.Normal;
            WpfBrush foreground = isSelected || isFilled
                ? (IsEnabled ? accentTextBrush : DisabledTextBrush)
                : (IsEnabled && hoveredIndex == i ? UnfilledHoverTextBrush : UnfilledTextBrush);

            var formatted = new FormattedText(
                text,
                CultureInfo.CurrentUICulture,
                WpfFlowDirection.LeftToRight,
                new Typeface(fontFamily, FontStyles.Normal, weight, FontStretches.Normal),
                LabelFontSize,
                foreground,
                dpi)
            {
                MaxLineCount = 1,
                MaxTextWidth = maxTextWidth,
                Trimming = TextTrimming.CharacterEllipsis,
                TextAlignment = TextAlignment.Center
            };

            double textX = i * slotWidth + (slotWidth - maxTextWidth) / 2.0;
            double textY = trackTop + (TrackHeight - formatted.Height) / 2.0;
            dc.DrawText(formatted, new WpfPoint(textX, textY));
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!IsEnabled || labels.Count == 0)
        {
            return;
        }

        isDragging = true;
        CaptureMouse();
        SelectedIndex = HitTestStep(e.GetPosition(this).X);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!IsEnabled || labels.Count == 0)
        {
            return;
        }

        int hit = HitTestStep(e.GetPosition(this).X);
        if (hit != hoveredIndex)
        {
            hoveredIndex = hit;
            InvalidateVisual();
        }

        if (isDragging && IsMouseCaptured)
        {
            SelectedIndex = hit;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (isDragging)
        {
            isDragging = false;
            if (IsMouseCaptured)
            {
                ReleaseMouseCapture();
            }

            InvalidateVisual();
            e.Handled = true;
        }
    }

    protected override void OnLostMouseCapture(System.Windows.Input.MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (isDragging)
        {
            isDragging = false;
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (hoveredIndex != -1)
        {
            hoveredIndex = -1;
            InvalidateVisual();
        }
    }

    private bool IsInFilledRange(int index) => FillFromStart ? index <= selectedIndex : index >= selectedIndex;

    private int HitTestStep(double x)
    {
        int count = labels.Count;
        if (count <= 1 || ActualWidth <= 0)
        {
            return 0;
        }

        double slotWidth = ActualWidth / count;
        return ClampIndex((int)Math.Floor(x / slotWidth));
    }

    private int ClampIndex(int index)
    {
        return labels.Count == 0 ? 0 : Math.Clamp(index, 0, labels.Count - 1);
    }

    private static WpfSolidColorBrush CreateFrozenBrush(byte a, byte r, byte g, byte b)
    {
        var brush = new WpfSolidColorBrush(WpfColor.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private static WpfPen CreateFrozenPen(byte a, byte r, byte g, byte b, double thickness)
    {
        var pen = new WpfPen(CreateFrozenBrush(a, r, g, b), thickness);
        pen.Freeze();
        return pen;
    }
}
