using System.Drawing;
using System.Windows.Forms;
using static TerrariaSplit.UI.Rendering.SplitListLayout;

namespace TerrariaSplit.UI.Rendering;

internal static class SplitListRenderer
{
    private const float MinimumFittingTextSize = 1f;

    public static void Render(
        Graphics graphics,
        OverlayRenderContext context,
        OverlayRenderResources resources,
        float listOpacity,
        Rectangle? clipBounds = null)
    {
        Render(graphics, context, resources, OverlayFrameBuilder.Build(context), listOpacity, clipBounds);
    }

    public static void Render(
        Graphics graphics,
        OverlayRenderContext context,
        OverlayRenderResources resources,
        OverlayFrame frame,
        float listOpacity,
        Rectangle? clipBounds = null)
    {
        foreach (OverlayFrameRow row in frame.PaintOrderRows)
        {
            RenderRow(graphics, context, resources, listOpacity, row, frame.FocusRowIndex, clipBounds);
        }
    }

    /// <summary>
    /// Margin around a row rect that covers every pixel the row can emit
    /// (shadow offsets and outline radii are absolute-capped well below this).
    /// Partial redraw uses it both to build dirty regions and to decide which
    /// rows intersect them.
    /// </summary>
    public static int GetRowBleedMargin(AppSettings settings)
    {
        return Math.Max(OverlayRenderContext.ScaleInt(settings, 8), 10);
    }

    private static void RenderRow(
        Graphics graphics,
        OverlayRenderContext context,
        OverlayRenderResources resources,
        float listOpacity,
        OverlayFrameRow row,
        int focusIndex,
        Rectangle? clipBounds)
    {
        Rectangle rowRect = context.Layout.GetRowRect(row.RowIndex);
        if (clipBounds is Rectangle clip)
        {
            int bleed = GetRowBleedMargin(context.Settings);
            if (!Rectangle.Inflate(rowRect, bleed, bleed).IntersectsWith(clip))
            {
                return;
            }
        }

        SplitStatusSnapshot status = context.Statuses[row.StatusIndex];
        bool isCurrent = row.StatusIndex == context.CurrentSplitIndex &&
            context.TimerPhase != SplitTimerPhase.NotStarted;
        float depthScale = GetCurrentSplitDepthScale(context.Settings, row.RowIndex, focusIndex);
        DrawSplitRow(
            graphics,
            context,
            resources,
            rowRect,
            status,
            row.StatusIndex,
            row.RowIndex,
            isCurrent,
            GetCurrentSplitDepthOpacity(context.Settings, row.RowIndex, focusIndex, listOpacity),
            depthScale,
            row);
    }

    public static ColumnRects GetColumnRects(AppSettings settings, Rectangle rect, bool attached = false) =>
        SplitListLayout.GetColumnRects(settings, rect, attached);

    public static UiColumnSettings GetDeltaColumnSettings(AppSettings settings, bool attached) =>
        SplitListLayout.GetDeltaColumnSettings(settings, attached);

    private static void DrawSplitRow(
        Graphics graphics,
        OverlayRenderContext context,
        OverlayRenderResources resources,
        Rectangle rect,
        SplitStatusSnapshot status,
        int statusIndex,
        int rowIndex,
        bool isCurrent,
        float opacity,
        float wheelScale,
        OverlayFrameRow frameRow)
    {
        if (opacity <= 0.01f)
        {
            return;
        }

        bool attached = status.Definition.IsAttached;
        UiColumnSettings iconSettings = GetIconColumnSettings(context.Settings, attached);
        UiColumnSettings nameSettings = GetNameColumnSettings(context.Settings, attached);
        UiColumnSettings timeSettings = GetTimeColumnSettings(context.Settings, attached);
        UiColumnSettings deltaSettings = GetDeltaColumnSettings(context.Settings, attached);
        ColumnRects columns = GetColumnRects(context.Settings, rect, attached);

        SplitExpandedConditionRow? expandedRow = frameRow.ExpandedRow;
        if (iconSettings.Show && columns.Icon is Rectangle iconColumnRect)
        {
            Rectangle iconRect = Rectangle.Inflate(iconColumnRect, -2, 0);
            if (expandedRow is null || frameRow.DrawExpandedIcons)
            {
                DrawIcons(
                    graphics,
                    context,
                    resources,
                    iconRect,
                    status,
                    iconSettings,
                    SplitListLayout.GetColumnContentAlignment(
                        context.Settings,
                        attached ? UiColumnDescriptors.AttachedIcon : UiColumnDescriptors.Icon),
                    opacity * OverlayTextStyles.GetIconOpacity(context.Settings, attached),
                    wheelScale,
                    context.Settings.Overlay.EnableDefeatedBossIconLighting &&
                        statusIndex == context.CurrentSplitIndex);
            }
        }

        SplitComparison comparison = frameRow.Comparison;

        if (nameSettings.Show && columns.Name is Rectangle nameRect &&
            (expandedRow is null || frameRow.DrawExpandedIcons))
        {
            string nameText = status.Definition.DisplayName;
            bool completed = status.IsCompleted || SplitRenderData.ShouldShowSkippedTime(status);
            TextRenderStyle nameStyle = OverlayTextStyles.GetNameTextStyle(
                context.Settings,
                context.Palette,
                isCurrent,
                completed,
                attached);
            TextEffectRenderer.DrawStyledText(
                graphics,
                nameText,
                GetFittingColumnFont(
                    graphics,
                    resources,
                    nameText,
                    nameSettings,
                    context.ScaleFactor,
                    wheelScale,
                    nameStyle,
                    nameRect),
                nameStyle,
                nameRect,
                GetColumnContentAlignment(
                    context.Settings,
                    attached ? UiColumnDescriptors.AttachedName : UiColumnDescriptors.Name),
                opacity * OverlayTextStyles.GetNameTextOpacity(context.Settings, attached),
                supersampleEffects: false);
        }

        if (timeSettings.Show && columns.Time is Rectangle timeRect)
        {
            TextRenderStyle timeStyle = frameRow.UseSplitTimeStyle
                ? OverlayTextStyles.GetSplitTextStyle(context.Settings, context.Palette, attached)
                : OverlayTextStyles.GetReferenceTextStyle(context.Settings, context.Palette, isCurrent, attached);

            TextEffectRenderer.DrawStyledText(
                graphics,
                frameRow.TimeText,
                GetFittingColumnFont(
                    graphics,
                    resources,
                    frameRow.TimeText,
                    timeSettings,
                    context.ScaleFactor,
                    wheelScale,
                    timeStyle,
                    timeRect),
                timeStyle,
                timeRect,
                GetColumnContentAlignment(
                    context.Settings,
                    attached ? UiColumnDescriptors.AttachedTime : UiColumnDescriptors.Time),
                opacity * OverlayTextStyles.GetTimeTextOpacity(context.Settings, attached),
                supersampleEffects: false);
        }

        if (deltaSettings.Show && columns.Delta is Rectangle deltaRect)
        {
            bool enableDeltaGradient = frameRow.UseCompletedDeltaGradient
                ? context.Settings.Overlay.EnableDeltaGradientColor
                : context.Settings.Overlay.EnableCurrentDeltaGradientColor;
            Color deltaColor = OverlayColorMath.GetDeltaComparisonColor(
                context.Settings,
                comparison,
                context.Palette,
                enableDeltaGradient);
            TextRenderStyle deltaStyle = OverlayTextStyles.GetDeltaTextStyle(
                context.Settings,
                comparison,
                context.Palette,
                attached);
            if (TryGetSegmentBestDeltaHighlight(context, statusIndex, out SegmentBestDeltaHighlight highlight))
            {
                double seconds = (context.NowUtc - highlight.StartedAtUtc).TotalSeconds;
                deltaColor = SegmentBestDeltaHighlightColorMath.Apply(deltaColor, highlight.Style, seconds);
            }

            TextEffectRenderer.DrawStyledText(
                graphics,
                SplitRenderData.FormatSplitDelta(context.Settings, comparison),
                GetFittingColumnFont(
                    graphics,
                    resources,
                    SplitRenderData.FormatSplitDelta(context.Settings, comparison),
                    deltaSettings,
                    context.ScaleFactor,
                    wheelScale,
                    deltaStyle,
                    deltaRect),
                deltaStyle with { Fill = deltaColor },
                deltaRect,
                GetColumnContentAlignment(
                    context.Settings,
                    attached ? UiColumnDescriptors.AttachedDelta : UiColumnDescriptors.Delta),
                opacity * OverlayTextStyles.GetDeltaTextOpacity(context.Settings, attached),
                supersampleEffects: false);
        }
    }

    private static Font GetFittingColumnFont(
        Graphics graphics,
        OverlayRenderResources resources,
        string text,
        UiColumnSettings columnSettings,
        float scaleFactor,
        float baseSizeScale,
        TextRenderStyle style,
        Rectangle bounds)
    {
        Font font = resources.Fonts.GetColumnFont(columnSettings, scaleFactor, sizeScale: baseSizeScale);
        float textScale = GetFittingColumnTextScale(graphics, text, font, style, bounds);
        return textScale >= 0.995f
            ? font
            : resources.Fonts.GetColumnFont(
                columnSettings,
                scaleFactor,
                sizeScale: baseSizeScale * textScale,
                minimumSize: MinimumFittingTextSize);
    }

    private static float GetFittingColumnTextScale(
        Graphics graphics,
        string text,
        Font font,
        TextRenderStyle style,
        Rectangle bounds)
    {
        if (string.IsNullOrEmpty(text) || bounds.Width <= 1 || font.Size <= MinimumFittingTextSize)
        {
            return 1f;
        }

        using var format = new StringFormat
        {
            Trimming = StringTrimming.None,
            FormatFlags = StringFormatFlags.NoWrap,
            LineAlignment = StringAlignment.Center
        };

        SizeF measured = graphics.MeasureString(
            text,
            font,
            new SizeF(10000f, Math.Max(1, bounds.Height)),
            format);
        if (measured.Width <= 1f)
        {
            return 1f;
        }

        float outline = TextEffectGeometry.GetTextOutlineRadius(graphics, font, style);
        float shadow = TextEffectGeometry.GetTextShadowOpacity(style) > 0f
            ? TextEffectGeometry.GetTextShadowOffset(graphics, font, style)
            : 0f;
        float availableWidth = Math.Max(1f, bounds.Width - MathF.Ceiling(outline * 2f + shadow + 2f));
        if (measured.Width <= availableWidth)
        {
            return 1f;
        }

        float minimumScale = MinimumFittingTextSize / font.Size;
        return Math.Clamp(availableWidth / measured.Width, minimumScale, 1f);
    }

    private static void DrawIcons(
        Graphics graphics,
        OverlayRenderContext context,
        OverlayRenderResources resources,
        Rectangle rect,
        SplitStatusSnapshot status,
        UiColumnSettings iconSettings,
        string alignment,
        float opacity = 1f,
        float sizeScale = 1f,
        bool brighten = false)
    {
        SplitDefinition definition = status.Definition;
        var iconContext = new SplitIconContext(context.Settings, context.TimerPhase, context.Snapshot.Facts);
        IReadOnlyList<int> iconOrder = SplitIconRules.GetIconDrawOrder(iconContext, status, definition);
        int count = iconOrder.Count;
        if (count == 0)
        {
            return;
        }

        ImageRenderStyle iconStyle = OverlayTextStyles.GetIconImageStyle(
            context.Settings,
            context.Palette,
            definition.IsAttached);

        Rectangle iconRect = GetFirstIconRect(context.Settings, rect, iconSettings, sizeScale, count, alignment);
        int step = iconRect.Width + context.ScaleInt(6);
        for (int i = 0; i < count; i++)
        {
            int iconIndex = iconOrder[i];
            IconPair icon = resources.BossIcons.Load(definition, iconIndex, context.Settings);
            resources.BossIcons.TrackRendered(icon);
            bool lit = SplitIconRules.IsIconLit(iconContext, status, definition, iconIndex);
            Image image = lit
                ? icon.GetLitImage(context.NowUtc)
                : brighten
                    ? icon.GetCurrentImage(context.NowUtc)
                    : icon.GetUndefeatedImage(context.NowUtc);
            TextEffectRenderer.DrawImage(graphics, image, iconRect, opacity, iconStyle);
            iconRect.Offset(step, 0);
        }
    }

    private static ContentAlignment GetColumnContentAlignment(
        AppSettings settings,
        UiColumnDescriptor descriptor)
    {
        return SplitListLayout.GetColumnContentAlignment(settings, descriptor) switch
        {
            UiColumnAlignment.Center => ContentAlignment.MiddleCenter,
            UiColumnAlignment.Right => ContentAlignment.MiddleRight,
            _ => ContentAlignment.MiddleLeft
        };
    }

    private static bool TryGetSegmentBestDeltaHighlight(
        OverlayRenderContext context,
        int statusIndex,
        out SegmentBestDeltaHighlight highlight)
    {
        if (context.Settings.Overlay.ShowSegmentBestDeltaHighlight &&
            context.SegmentBestDeltaHighlights.TryGetValue(statusIndex, out highlight) &&
            statusIndex >= 0 &&
            statusIndex < context.Statuses.Count &&
            context.Statuses[statusIndex].IsCompleted &&
            SegmentBestDeltaHighlightStyles.Normalize(highlight.Style) != SegmentBestDeltaHighlightStyles.None)
        {
            return true;
        }

        highlight = default;
        return false;
    }
}
