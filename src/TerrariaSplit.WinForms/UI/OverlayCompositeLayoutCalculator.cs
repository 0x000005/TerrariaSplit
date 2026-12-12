using System.Drawing;

namespace TerrariaSplit.UI;

internal static class OverlayCompositeLayoutCalculator
{
    private const float DefaultDpi = 96f;
    private static readonly Lazy<OverlayLayoutMetrics> Metrics = new(() => new(GetSystemDpiScale()));

    public static bool TryCreate(
        Rectangle compositeBounds,
        AppSettings settings,
        int statusCount,
        int visibleStatusCount,
        int baseRowGap,
        out OverlayCompositeLayout layout) =>
        Metrics.Value.TryCreate(compositeBounds, settings, statusCount, visibleStatusCount, baseRowGap, out layout);

    public static bool TryCreate(
        Rectangle compositeBounds,
        AppSettings settings,
        int statusCount,
        int baseRowGap,
        out OverlayCompositeLayout layout)
    {
        return TryCreate(compositeBounds, settings, statusCount, statusCount, baseRowGap, out layout);
    }

    public static int GetFittingHeight(
        int width,
        int initialHeight,
        AppSettings settings,
        int statusCount,
        int visibleStatusCount,
        int baseRowGap) =>
        Metrics.Value.GetFittingHeight(width, initialHeight, settings, statusCount, visibleStatusCount, baseRowGap);

    private static float GetSystemDpiScale()
    {
        try
        {
            using Graphics graphics = Graphics.FromHwnd(IntPtr.Zero);
            return Math.Clamp(graphics.DpiY / DefaultDpi, 0.75f, 4f);
        }
        catch
        {
            return 1f;
        }
    }
}
