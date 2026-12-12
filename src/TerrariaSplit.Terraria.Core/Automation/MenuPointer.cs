using System.Drawing;

namespace TerrariaSplit.Terraria.Automation;

internal readonly record struct MenuPointer<T>(PointF? Position, float Scale, bool UsesMenuUi, T Hover)
    where T : struct, IEquatable<T>
{
    public bool Matches(Point target, T element, Func<bool> isHoveredChild)
    {
        if (!UsesMenuUi) return CursorAt(target);
        if (Hover.Equals(default)) return false;
        if (Hover.Equals(element)) return true;
        return CursorAt(target) && (element.Equals(default) || isHoveredChild());
    }

    public bool CursorAt(Point target)
    {
        if (Position is not { } cursor || !float.IsFinite(Scale) || Scale <= 0) return false;
        // The main menu exposes the original mouse position. SetZoom_UI instead
        // multiplies by the reciprocal scale and truncates before caching MousePosition.
        float x = target.X / Scale, y = target.Y / Scale;
        if (UsesMenuUi)
        {
            float inverse = 1f / Scale;
            x = MathF.Truncate(target.X * inverse);
            y = MathF.Truncate(target.Y * inverse);
        }
        return Math.Abs(cursor.X - x) <= 1 && Math.Abs(cursor.Y - y) <= 1;
    }
}
