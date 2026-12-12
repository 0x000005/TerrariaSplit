using Avalonia;
using TerrariaSplit.Configuration;
using TerrariaSplit.Models;
using TerrariaSplit.UI;
using TerrariaSplit.UI.Rendering;
using Rectangle = System.Drawing.Rectangle;

namespace TerrariaSplit.Desktop.Overlay;

internal readonly record struct OverlayLayout(SplitLayout Layout, int VisibleRows, Size Size)
{
    // Avalonia coordinates are already in logical (96 DPI) pixels.
    private static readonly OverlayLayoutMetrics Metrics = new(1f);
    public const int AnimationRows = SplitCompletionTimeline.ReservedRowCount;
    public const int BaseRowGap = 9;
    public Rect FirstRow => ToRect(Layout.FirstRowRect);
    public Rect Timer => ToRect(Layout.TimerRect);
    public int RowGap => Layout.RowGap;
    public Rect Row(int index) => ToRect(Layout.GetRowRect(index));
    public static Rect ToRect(Rectangle bounds) => new(bounds.X, bounds.Y, bounds.Width, bounds.Height);
    public static int ScaleInt(AppSettings settings, int value) => OverlayRenderContext.ScaleInt(settings, value);

    public static OverlayLayout Create(AppSettings settings, IReadOnlyList<SplitStatusSnapshot> statuses, int currentIndex, bool ignoreLimit,
        Size? requestedSize = null)
    {
        int reserved = Math.Max(AnimationRows, SplitDisplayRows.GetReservedRowCount(settings, statuses));
        int visible = Math.Max(AnimationRows, SplitDisplayRows.GetRequiredRowCount(settings, statuses, currentIndex, ignoreLimit));
        int width = Math.Max(SplitLayoutCalculator.GetMinimumWindowSize(settings).Width, requestedSize is Size requested
            ? (int)Math.Round(requested.Width, MidpointRounding.AwayFromZero)
            : SplitLayoutCalculator.GetDefaultWindowWidth(settings));
        int height = Math.Max(SplitLayoutCalculator.GetMinimumWindowHeightForRows(settings, reserved, BaseRowGap),
            requestedSize is Size requestedHeight
                ? (int)Math.Round(requestedHeight.Height, MidpointRounding.AwayFromZero)
                : SplitLayoutCalculator.GetDefaultWindowHeight(settings));
        // Long routes at high scale can exceed the Windows window limit before the top margin is cropped.
        int maximumHeight = reserved * (ScaleInt(settings, 58) + ScaleInt(settings, BaseRowGap)) + 10000;
        height = Metrics.GetFittingHeight(width, height, settings, reserved, visible, BaseRowGap, maximumHeight);
        if (!Metrics.TryCreate(new Rectangle(0, 0, width, height), settings, reserved, visible, BaseRowGap, out var composite))
            throw new InvalidOperationException("Unable to fit the overlay layout.");
        return new OverlayLayout(composite.Layout, visible, new Size(width, height));
    }
}
