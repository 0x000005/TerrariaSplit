using System.Drawing;

namespace TerrariaSplit.UI.Rendering;

internal static class SplitListLayout
{
    public static bool TryHitRow(SplitLayout layout, IReadOnlyList<SplitDisplayRow> rows, Point point,
        out int statusIndex, out Rectangle rowRect)
    {
        foreach (SplitDisplayRow row in rows)
        {
            Rectangle bounds = layout.GetRowRect(row.RowIndex);
            if (bounds.Contains(point))
            {
                statusIndex = row.StatusIndex;
                rowRect = bounds;
                return true;
            }
        }

        statusIndex = -1;
        rowRect = Rectangle.Empty;
        return false;
    }

    public static bool IsCompletedTimeHit(AppSettings settings, SplitStatusSnapshot status, Rectangle rowRect, Point point) =>
        status.IsCompleted && GetColumnRects(settings, rowRect).Time is Rectangle time && time.Contains(point);

    public static float GetCurrentSplitDepthScale(AppSettings settings, int rowIndex, int focusIndex)
    {
        if (focusIndex < 0)
        {
            return 1f;
        }

        float maximumScale = Math.Clamp(settings.Overlay.CurrentSplitHighlightScalePercent, 100, 140) / 100f;
        float lift = maximumScale - 1f;
        if (lift <= 0.001f)
        {
            return 1f;
        }

        int distance = Math.Abs(rowIndex - focusIndex);
        float falloff = distance switch
        {
            0 => 1f,
            1 => 0.58f,
            2 => 0.28f,
            3 => 0.10f,
            _ => 0f
        };
        return 1f + lift * falloff;
    }

    public static float GetCurrentSplitDepthOpacity(
        AppSettings settings,
        int rowIndex,
        int focusIndex,
        float baseOpacity)
    {
        if (focusIndex < 0)
        {
            return baseOpacity;
        }

        float strength = Math.Clamp(settings.Overlay.CurrentSplitDepthStrengthPercent * 2f, 0f, 100f) / 100f;
        int distance = Math.Abs(rowIndex - focusIndex);
        float depthLoss = distance switch
        {
            0 => 0f,
            1 => 0.24f,
            2 => 0.46f,
            3 => 0.62f,
            _ => 0.72f
        };
        float depthOpacity = 1f - depthLoss * strength;
        return baseOpacity * depthOpacity;
    }

    public static ColumnRects GetColumnRects(AppSettings settings, Rectangle rect, bool attached = false)
    {
        Span<ColumnWidth> visibleColumns = stackalloc ColumnWidth[4];
        int columnCount = 0;
        UiColumnLayoutSettings columns = settings.Overlay.Columns;
        bool showIconColumn = columns.Icon.Show || columns.AttachedIcon.Show;
        bool showNameColumn = columns.Name.Show || columns.AttachedName.Show;
        bool showTimeColumn = columns.Time.Show || columns.AttachedTime.Show;
        bool showDeltaColumn = columns.Delta.Show || columns.AttachedDelta.Show;
        AddColumn(
            visibleColumns,
            ref columnCount,
            SplitColumn.Icon,
            showIconColumn,
            UiColumnDescriptors.GetSharedWidth(settings.Overlay.Columns, UiColumnDescriptors.Icon),
            gapBefore: 0);
        AddColumn(
            visibleColumns,
            ref columnCount,
            SplitColumn.Name,
            showNameColumn,
            UiColumnDescriptors.GetSharedWidth(settings.Overlay.Columns, UiColumnDescriptors.Name),
            showIconColumn && showNameColumn ? settings.Overlay.Columns.IconNameGap : 0);
        AddColumn(
            visibleColumns,
            ref columnCount,
            SplitColumn.Time,
            showTimeColumn,
            UiColumnDescriptors.GetSharedWidth(settings.Overlay.Columns, UiColumnDescriptors.Time),
            showTimeColumn && (showIconColumn || showNameColumn) ? settings.Overlay.Columns.NameTimeGap : 0);
        AddColumn(
            visibleColumns,
            ref columnCount,
            SplitColumn.Delta,
            showDeltaColumn,
            UiColumnDescriptors.GetSharedWidth(settings.Overlay.Columns, UiColumnDescriptors.Delta),
            showDeltaColumn && (showIconColumn || showNameColumn || showTimeColumn)
                ? settings.Overlay.Columns.TimeDeltaGap
                : 0);

        int requestedWidth = 0;
        for (int i = 0; i < columnCount; i++)
        {
            requestedWidth += OverlayRenderContext.ScaleInt(settings, visibleColumns[i].Width);
            requestedWidth += OverlayRenderContext.ScaleInt(settings, visibleColumns[i].GapBefore);
        }

        float scale = requestedWidth > rect.Width && requestedWidth > 0
            ? rect.Width / (float)requestedWidth
            : 1f;

        Rectangle? icon = null;
        Rectangle? name = null;
        Rectangle? time = null;
        Rectangle? delta = null;

        int x = rect.X;
        for (int i = 0; i < columnCount; i++)
        {
            ColumnWidth column = visibleColumns[i];
            x += Math.Max(0, (int)Math.Round(OverlayRenderContext.ScaleInt(settings, column.GapBefore) * scale));
            int width = i == columnCount - 1
                ? rect.Right - x
                : Math.Max(1, (int)Math.Round(OverlayRenderContext.ScaleInt(settings, column.Width) * scale));
            var columnRect = new Rectangle(x, rect.Y, width, rect.Height);
            x += width;

            switch (column.Column)
            {
                case SplitColumn.Icon:
                    icon = columnRect;
                    break;
                case SplitColumn.Name:
                    name = Rectangle.Inflate(columnRect, -4, 0);
                    break;
                case SplitColumn.Time:
                    time = Rectangle.Inflate(columnRect, -4, 0);
                    break;
                case SplitColumn.Delta:
                    delta = Rectangle.Inflate(columnRect, -4, 0);
                    break;
            }
        }

        return new ColumnRects(icon, name, time, delta);
    }

    public static UiColumnSettings GetIconColumnSettings(AppSettings settings, bool attached)
    {
        return GetColumnSettings(settings, attached ? UiColumnDescriptors.AttachedIcon : UiColumnDescriptors.Icon);
    }

    public static UiColumnSettings GetTimeColumnSettings(AppSettings settings, bool attached)
    {
        return GetColumnSettings(settings, attached ? UiColumnDescriptors.AttachedTime : UiColumnDescriptors.Time);
    }

    public static UiColumnSettings GetNameColumnSettings(AppSettings settings, bool attached)
    {
        return GetColumnSettings(settings, attached ? UiColumnDescriptors.AttachedName : UiColumnDescriptors.Name);
    }

    public static UiColumnSettings GetDeltaColumnSettings(AppSettings settings, bool attached)
    {
        return GetColumnSettings(settings, attached ? UiColumnDescriptors.AttachedDelta : UiColumnDescriptors.Delta);
    }

    private static UiColumnSettings GetColumnSettings(AppSettings settings, UiColumnDescriptor descriptor)
    {
        return descriptor.GetValue(settings.Overlay.Columns) ?? new UiColumnSettings();
    }

    public static string GetColumnContentAlignment(
        AppSettings settings,
        UiColumnDescriptor descriptor)
    {
        UiColumnDescriptor owner = UiColumnDescriptors.GetWidthOwner(descriptor);
        string fallback;
        if (string.Equals(owner.Key, UiColumnDescriptors.Icon.Key, StringComparison.Ordinal) ||
            string.Equals(owner.Key, UiColumnDescriptors.Time.Key, StringComparison.Ordinal))
        {
            fallback = UiColumnAlignment.Right;
        }
        else if (string.Equals(owner.Key, UiColumnDescriptors.Name.Key, StringComparison.Ordinal))
        {
            fallback = UiColumnAlignment.Center;
        }
        else
        {
            fallback = UiColumnAlignment.Left;
        }

        return UiColumnAlignment.Normalize(
            UiColumnDescriptors.GetSharedAlignment(settings.Overlay.Columns, descriptor),
            fallback);
    }

    public static Rectangle GetFirstIconRect(AppSettings settings, Rectangle rect, UiColumnSettings iconSettings,
        float sizeScale, int count, string alignment)
    {
        int iconGap = OverlayRenderContext.ScaleInt(settings, 6);
        int available = count == 1 ? rect.Width : Math.Max(12, (rect.Width - (count - 1) * iconGap) / count);
        int size = Math.Min(
            Math.Min(Math.Max(12, OverlayRenderContext.ScaleInt(settings, (int)Math.Round(iconSettings.FontSize * sizeScale))), rect.Height),
            available);
        int totalWidth = count * size + (count - 1) * iconGap;
        int x = alignment switch
        {
            UiColumnAlignment.Center => rect.X + Math.Max(0, (rect.Width - totalWidth) / 2),
            UiColumnAlignment.Right => rect.Right - totalWidth,
            _ => rect.X
        };
        return new Rectangle(x, rect.Y + Math.Max(0, (rect.Height - size) / 2), size, size);
    }

    private static void AddColumn(
        Span<ColumnWidth> columns,
        ref int columnCount,
        SplitColumn column,
        bool show,
        int sharedWidth,
        int gapBefore)
    {
        if (show)
        {
            columns[columnCount++] = new ColumnWidth(column, Math.Max(1, sharedWidth), Math.Max(0, gapBefore));
        }
    }
}
