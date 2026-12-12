using System.Drawing;

namespace TerrariaSplit.Terraria.Automation;

internal readonly record struct SaveListScroll(int Direction, float TargetY);

internal static class SaveListViewport
{
    // Terraria stores CalculatedStyle in UI units. Scale only the final pointer destination.
    public static SaveListScroll? Locate(byte[] bounds, PointF target, out PointF center)
    {
        float left = BitConverter.ToSingle(bounds, 0), top = BitConverter.ToSingle(bounds, 4);
        float width = BitConverter.ToSingle(bounds, 8), height = BitConverter.ToSingle(bounds, 12);
        center = new(left + width / 2, top + height / 2);
        if (!float.IsFinite(center.X) || !float.IsFinite(center.Y) || !float.IsFinite(target.X) ||
            !float.IsFinite(target.Y) || width <= 0 || height <= 0 || target.X < left || target.X >= left + width)
            return null;
        return new(target.Y < top ? -1 : target.Y >= top + height ? 1 : 0, target.Y);
    }
}
