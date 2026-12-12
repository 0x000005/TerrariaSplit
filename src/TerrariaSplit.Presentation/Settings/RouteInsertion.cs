namespace TerrariaSplit.UI.Settings;

internal readonly record struct RouteInsertion(int Index, double LineTop)
{
    public const double LineHeight = 2;

    public static RouteInsertion? At(double x, double y, double width, double height,
        IEnumerable<(int Index, double Top, double Height)> rows)
    {
        if (x < 0 || y < 0 || x >= width || y >= height || height < LineHeight) return null;
        int index = -1;
        double edge = 0;
        foreach (var row in rows)
        {
            if (row.Index < 0 || row.Height <= 0 || row.Top + row.Height <= 0 || row.Top >= height) continue;
            if (y < row.Top + row.Height / 2)
            {
                index = row.Index;
                edge = row.Top;
                break;
            }
            index = row.Index + 1;
            edge = row.Top + row.Height;
        }
        return index < 0 ? null : new(index, Math.Clamp(edge - LineHeight / 2, 0, height - LineHeight));
    }

    public bool ChangesOrder(int source) => Index != source && Index != source + 1;
}
