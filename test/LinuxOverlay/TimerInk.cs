// The default fixture has white numerals and colored indicators. Measure actual
// painted numerals rather than line spacing, outline, or transparent margins.
internal static class TimerInk
{
    public static double CenterY(int width, int start, int end, Func<int, int, bool> isDigit)
    {
        int first = end, last = start - 1;
        for (int y = start; y < end; y++)
        {
            for (int x = 0; x < width; x++)
            {
                if (!isDigit(x, y)) continue;
                first = Math.Min(first, y);
                last = y;
                break;
            }
        }
        if (last <= first) throw new InvalidOperationException("The default timer has no visible digits.");
        return (first + last + 1) / 2d;
    }
}
