using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace TerrariaSplit.Desktop.Overlay;

internal static class OverlayImageEffects
{
    private static readonly (int X, int Y)[] OutlineOffsets = [(-1, 0), (1, 0), (0, -1), (0, 1), (-1, -1), (1, -1), (-1, 1), (1, 1)];

    public static void Draw(DrawingContext context, Bitmap image, Rect bounds, double effectSize,
        Color shadow, Color outline, int shadowPercent, int outlinePercent)
    {
        if (shadowPercent > 0)
        {
            double reference = Math.Clamp(Math.Round(effectSize * 0.08 * 0.6), 1, 3);
            double offset = Math.Clamp(Math.Round(reference * Math.Clamp(shadowPercent, 0, 100) / 20d * 0.6), 1, 5);
            double amount = Math.Clamp(shadowPercent, 0, 100) / 10d;
            double opacity = (amount <= 1 ? Math.Clamp(0.08 + 0.58 * Math.Pow(amount, 0.85), 0, 0.66)
                : Math.Clamp(0.66 + 0.34 * ((amount - 1) / 4), 0, 1)) * 0.8;
            using var shadowOpacity = context.PushOpacity(opacity);
            DrawTinted(context, image, bounds.Translate(new Vector(offset, offset)), shadow);
        }
        if (outlinePercent > 0)
        {
            double radius = Math.Clamp(Math.Ceiling(effectSize * 0.055 * Math.Clamp(outlinePercent, 0, 100) / 100d), 1, 6);
            using var outlineOpacity = context.PushOpacity(Math.Pow(Math.Clamp(outlinePercent, 0, 100) / 100d, 0.65));
            foreach ((int x, int y) in OutlineOffsets)
                DrawTinted(context, image, bounds.Translate(new Vector(x * radius, y * radius)), outline);
        }
    }

    private static void DrawTinted(DrawingContext context, Bitmap image, Rect bounds, Color color)
    {
        using var mask = context.PushOpacityMask(new ImageBrush(image) { Stretch = Stretch.Fill }, bounds);
        context.DrawRectangle(new SolidColorBrush(color), null, bounds);
    }
}
