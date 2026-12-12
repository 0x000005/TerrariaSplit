namespace TerrariaSplit.UI.Settings;

internal static class ColumnStyleTable
{
    private static readonly string[] StyleKeys =
        ["Font family", "Size", "Bold", "Italic", "Opacity %", "Shadow %", "Outline %"];
    private static readonly string[] SplitKeys = ["Column", "Show", "Width", "Alignment", .. StyleKeys];
    private static readonly string[] TimerKeys = ["Section", "Show", .. StyleKeys];

    public static string[] Headers(Func<string, string> localize, bool timer = false) =>
        (timer ? TimerKeys : SplitKeys).Select(localize).ToArray();
}
