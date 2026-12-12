using System.Drawing;
using System.Windows.Forms;
using static TerrariaSplit.UI.Rendering.SplitCompletionTimeline;

namespace TerrariaSplit.UI.Rendering;

internal static class SplitCompletionAnimationRenderer
{
    public const int ReservedRowCount = SplitCompletionTimeline.ReservedRowCount;
    private const float SplitCompletionLabelFontRatio = 0.64f;
    private const float SplitCompletionDeltaFontRatio = 0.82f;
    private const float SplitCompletionTextLeftPaddingRatio = 0.02f;
    private const float SplitCompletionTextRightPaddingRatio = 0.005f;
    private const float SplitCompletionIconTextGapRatio = 0.012f;
    private const float SplitCompletionDeltaGapRatio = 0.28f;
    private const float SplitCompletionRowGapRatio = 0.16f;

    public static TimeSpan GetAnimationDuration(AppSettings settings) =>
        SplitCompletionTimeline.GetAnimationDuration(settings);

    public static float GetAnimationOpacity(TimeSpan elapsed, TimeSpan duration) =>
        SplitCompletionTimeline.GetAnimationOpacity(elapsed, duration);

    public static float GetListOpacity(TimeSpan elapsed, TimeSpan duration) =>
        SplitCompletionTimeline.GetListOpacity(elapsed, duration);

    public static SplitCompletionDeltaMotion GetDeltaMotion(TimeSpan elapsed, TimeSpan duration, float slideDistance) =>
        SplitCompletionTimeline.GetDeltaMotion(elapsed, duration, slideDistance);

    public static void Render(
        Graphics graphics,
        OverlayRenderContext context,
        OverlayRenderResources resources,
        SplitCompletionAnimation animation,
        TimeSpan elapsed,
        float opacity)
    {
        if (context.Statuses.Count <= 0)
        {
            return;
        }

        Rectangle listBounds = GetAnimationBounds(context);
        if (listBounds.Width <= 0 || listBounds.Height <= 0)
        {
            return;
        }

        float centerX = GetCenterX(graphics, context, resources, context.Layout.TimerRect, listBounds);
        DrawIcon(graphics, context, resources, listBounds, centerX, animation, elapsed, opacity);
        DrawTimes(graphics, context, resources, listBounds, centerX, animation, elapsed, opacity);
    }

    public static Rectangle GetAnimationBounds(OverlayRenderContext context)
    {
        if (context.CompletionGeometry is SplitCompletionAnimationGeometry geometry)
        {
            return geometry.Bounds;
        }

        IReadOnlyList<SplitDisplayRow> rows = SplitDisplayRows.Build(
            context.Settings,
            context.Statuses,
            context.CurrentSplitIndex,
            context.VisibleStatusRowCount,
            context.IgnoreVisibleGroupLimit);
        return SplitCompletionTimeline.GetAnimationBounds(context.Layout, rows, context.VisibleStatusRowCount);
    }

    public static SplitCompletionAnimationGeometry CaptureGeometry(
        Graphics graphics,
        OverlayRenderContext context,
        OverlayRenderResources resources)
    {
        OverlayRenderContext naturalContext = context with { CompletionGeometry = null };
        Rectangle bounds = GetAnimationBounds(naturalContext);
        return new SplitCompletionAnimationGeometry(bounds,
            GetCenterX(graphics, naturalContext, resources, naturalContext.Layout.TimerRect, bounds));
    }

    private static void DrawIcon(
        Graphics graphics,
        OverlayRenderContext context,
        OverlayRenderResources resources,
        Rectangle listBounds,
        float centerX,
        SplitCompletionAnimation animation,
        TimeSpan elapsed,
        float opacity)
    {
        IReadOnlyList<string> iconFileNames = animation.Definition.IconFileNames;
        if (iconFileNames.Count == 0)
        {
            return;
        }

        Rectangle iconRect = GetIconRect(context.Settings, listBounds, centerX);

        if (iconFileNames.Count == 1)
        {
            DrawIconFrame(graphics, context, resources, animation, 0, iconRect, opacity);
            return;
        }

        TimeSpan duration = GetAnimationDuration(context.Settings);
        (int iconIndex, float fadeProgress) = GetIconFrame(elapsed, duration, iconFileNames.Count);

        DrawIconFrame(
            graphics,
            context,
            resources,
            animation,
            iconIndex,
            iconRect,
            opacity * (1f - fadeProgress));

        if (fadeProgress > 0.01f)
        {
            DrawIconFrame(
                graphics,
                context,
                resources,
                animation,
                iconIndex + 1,
                iconRect,
                opacity * fadeProgress);
        }
    }

    private static void DrawIconFrame(
        Graphics graphics,
        OverlayRenderContext context,
        OverlayRenderResources resources,
        SplitCompletionAnimation animation,
        int iconIndex,
        Rectangle iconRect,
        float opacity)
    {
        if (opacity <= 0.01f)
        {
            return;
        }

        IconPair icon = resources.BossIcons.Load(animation.Definition, iconIndex, context.Settings);
        resources.BossIcons.TrackRendered(icon);
        TextEffectRenderer.DrawImage(graphics, icon.GetLitImage(context.NowUtc), iconRect, opacity);
    }

    private static void DrawTimes(
        Graphics graphics,
        OverlayRenderContext context,
        OverlayRenderResources resources,
        Rectangle listBounds,
        float centerX,
        SplitCompletionAnimation animation,
        TimeSpan elapsed,
        float opacity)
    {
        Rectangle iconRect = GetIconRect(context.Settings, listBounds, centerX);
        int leftPadding = Math.Max(context.ScaleInt(6), (int)Math.Round(listBounds.Width * SplitCompletionTextLeftPaddingRatio));
        int rightPadding = Math.Max(context.ScaleInt(1), (int)Math.Round(listBounds.Width * SplitCompletionTextRightPaddingRatio));
        int top = iconRect.Bottom + Math.Max(context.ScaleInt(4), (int)Math.Round(listBounds.Height * SplitCompletionIconTextGapRatio));
        int bottom = listBounds.Bottom - context.ScaleInt(1);
        float leftLimit = listBounds.Left + leftPadding;
        float rightLimit = listBounds.Right - rightPadding;
        float textCenterX = Math.Clamp(centerX, leftLimit, rightLimit);
        var textBounds = Rectangle.FromLTRB(
            (int)Math.Floor(leftLimit),
            Math.Min(top, bottom),
            (int)Math.Ceiling(rightLimit),
            bottom);
        if (textBounds.Width <= 0 || textBounds.Height <= 0)
        {
            return;
        }

        var cacheKey = new SplitCompletionAnimationTextCacheKey(
            animation,
            textBounds,
            textCenterX,
            context.ScaleFactor,
            context.Settings.Overlay.SplitCompletionText,
            context.Settings.General.Language,
            context.Settings.Overlay.EnableDynamicDeltaTimeUnits,
            graphics.DpiX,
            graphics.DpiY);
        SplitCompletionAnimationTextCache textCache = resources.SplitCompletionAnimationText;
        if (!textCache.TryGet(cacheKey, out SplitCompletionAnimationTextResources textResources))
        {
            textResources = CreateTextResources(
                graphics,
                context,
                animation,
                cacheKey,
                textCenterX - leftLimit,
                rightLimit - textCenterX,
                textCache.FontFactory);
            textCache.Store(textResources);
        }

        Font labelFont = textResources.LabelFont;
        Font valueFont = textResources.ValueFont;
        Font deltaFont = textResources.DeltaFont;
        TimeSpan animationDuration = GetAnimationDuration(context.Settings);

        int labelHeight = Math.Max(1, (int)Math.Ceiling(labelFont.GetHeight(graphics)));
        int valueHeight = Math.Max(1, (int)Math.Ceiling(valueFont.GetHeight(graphics)) + context.ScaleInt(2));
        int rowHeight = labelHeight + valueHeight + context.ScaleInt(2);
        float reservedGap = string.IsNullOrEmpty(textResources.SegmentDelta) && string.IsNullOrEmpty(textResources.SplitDelta)
            ? 0f
            : Math.Max(4f, valueFont.Size * SplitCompletionDeltaGapRatio);
        int gap = Math.Max(2, (int)Math.Round(valueFont.Size * SplitCompletionRowGapRatio));
        int totalHeight = rowHeight * 2 + gap;
        int startY = textBounds.Top + Math.Max(0, (textBounds.Height - totalHeight) / 2);

        var segmentRect = new Rectangle(textBounds.Left, startY, textBounds.Width, rowHeight);
        var splitRect = new Rectangle(textBounds.Left, startY + rowHeight + gap, textBounds.Width, rowHeight);

        DrawTimeRow(
            graphics,
            context,
            segmentRect,
            textCenterX,
            textResources.SegmentLabel,
            textResources.SegmentValue,
            textResources.SegmentDelta,
            animation.PersonalBestSegmentComparison,
            animation.SegmentTimeOutlineStyle,
            context.Palette.SplitCompletionLabelText,
            context.Palette.SplitCompletionTimeText,
            context.Settings.Overlay.SplitCompletionText.Hint,
            context.Settings.Overlay.SplitCompletionText.Time,
            context.Palette.SplitCompletionLabelTextOutline,
            context.Palette.SplitCompletionLabelTextShadow,
            context.Palette.SplitCompletionTimeTextOutline,
            context.Palette.SplitCompletionTimeTextShadow,
            labelFont,
            valueFont,
            deltaFont,
            reservedGap,
            animationDuration,
            elapsed,
            opacity,
            animation.SegmentBestDeltaHighlightStyle);
        DrawTimeRow(
            graphics,
            context,
            splitRect,
            textCenterX,
            textResources.SplitLabel,
            textResources.SplitValue,
            textResources.SplitDelta,
            animation.ReferenceSplitComparison,
            animation.SplitTimeOutlineStyle,
            context.Palette.SplitCompletionLabelText,
            context.Palette.SplitCompletionTimeText,
            context.Settings.Overlay.SplitCompletionText.Hint,
            context.Settings.Overlay.SplitCompletionText.Time,
            context.Palette.SplitCompletionLabelTextOutline,
            context.Palette.SplitCompletionLabelTextShadow,
            context.Palette.SplitCompletionTimeTextOutline,
            context.Palette.SplitCompletionTimeTextShadow,
            labelFont,
            valueFont,
            deltaFont,
            reservedGap,
            animationDuration,
            elapsed,
            opacity,
            SegmentBestDeltaHighlightStyles.None);
    }

    private static SplitCompletionAnimationTextResources CreateTextResources(
        Graphics graphics,
        OverlayRenderContext context,
        SplitCompletionAnimation animation,
        SplitCompletionAnimationTextCacheKey cacheKey,
        float availableLeftWidth,
        float availableRightWidth,
        IUiFontFactory fontFactory)
    {
        string segmentValue = SplitTimerFormatter.Format(animation.SegmentTime);
        string segmentDelta = GetDeltaText(
            context.Settings,
            animation.PersonalBestSegmentComparison,
            animation.ShowSegmentComparison);
        string splitValue = SplitTimerFormatter.Format(animation.SplitTime);
        string splitDelta = GetDeltaText(
            context.Settings,
            animation.ReferenceSplitComparison,
            animation.ShowSplitComparison);
        float valueSize = GetValueFontSize(
            graphics,
            availableLeftWidth,
            availableRightWidth,
            cacheKey.TextBounds.Height,
            segmentValue,
            segmentDelta,
            splitValue,
            splitDelta,
            cacheKey.Scale,
            cacheKey,
            fontFactory);

        Font? labelFont = null;
        Font? valueFont = null;
        Font? deltaFont = null;
        try
        {
            labelFont = CreateFont(valueSize * SplitCompletionLabelFontRatio, cacheKey.HintStyle, fontFactory);
            valueFont = CreateFont(valueSize, cacheKey.TimeStyle, fontFactory);
            deltaFont = CreateFont(valueSize * SplitCompletionDeltaFontRatio, cacheKey.DeltaStyle, fontFactory);
            return new SplitCompletionAnimationTextResources(
                cacheKey,
                Localizer.Get("Segment time", context.Settings),
                segmentValue,
                segmentDelta,
                Localizer.Get("Cumulative time", context.Settings),
                splitValue,
                splitDelta,
                labelFont,
                valueFont,
                deltaFont);
        }
        catch
        {
            labelFont?.Dispose();
            valueFont?.Dispose();
            deltaFont?.Dispose();
            throw;
        }
    }

    private static float GetCenterX(
        Graphics graphics,
        OverlayRenderContext context,
        OverlayRenderResources resources,
        Rectangle timerRect,
        Rectangle listBounds)
    {
        if (context.CompletionGeometry is SplitCompletionAnimationGeometry geometry)
        {
            return geometry.CenterX;
        }

        Rectangle timerTextBounds = TimerRenderer.GetTimerTextBounds(context, timerRect);
        float width = TimerTextLayout.AnchorsToTimer(context.Settings)
            ? TimerRenderer.MeasureTimerTextGroupWidth(graphics, context, resources, timerTextBounds) : 0f;
        return TimerTextLayout.CompletionCenter(context.Settings, listBounds, timerTextBounds, width);
    }

    private static float GetValueFontSize(
        Graphics graphics,
        float availableLeftWidth,
        float availableRightWidth,
        int availableHeight,
        string firstValue,
        string firstDelta,
        string secondValue,
        string secondDelta,
        float scale,
        SplitCompletionAnimationTextCacheKey styles,
        IUiFontFactory fontFactory)
    {
        if (availableLeftWidth <= 0f || availableRightWidth <= 0f || availableHeight <= 0)
        {
            return 24f;
        }

        float low = 8f;
        float high = Math.Clamp(56f * scale, 24f, 96f);
        for (int i = 0; i < 12; i++)
        {
            float mid = (low + high) / 2f;
            if (DoesTextFit(
                graphics,
                availableLeftWidth,
                availableRightWidth,
                availableHeight,
                mid,
                firstValue,
                firstDelta,
                secondValue,
                secondDelta,
                styles,
                fontFactory))
            {
                low = mid;
            }
            else
            {
                high = mid;
            }
        }

        return low;
    }

    private static bool DoesTextFit(
        Graphics graphics,
        float availableLeftWidth,
        float availableRightWidth,
        int availableHeight,
        float valueSize,
        string firstValue,
        string firstDelta,
        string secondValue,
        string secondDelta,
        SplitCompletionAnimationTextCacheKey styles,
        IUiFontFactory fontFactory)
    {
        using var labelFont = CreateFont(valueSize * SplitCompletionLabelFontRatio, styles.HintStyle, fontFactory);
        using var valueFont = CreateFont(valueSize, styles.TimeStyle, fontFactory);
        using var deltaFont = CreateFont(valueSize * SplitCompletionDeltaFontRatio, styles.DeltaStyle, fontFactory);
        using var format = new StringFormat(StringFormat.GenericTypographic)
        {
            FormatFlags = StringFormatFlags.NoWrap
        };

        float firstValueWidth = graphics.MeasureString(firstValue, valueFont, Size.Empty, format).Width;
        float secondValueWidth = graphics.MeasureString(secondValue, valueFont, Size.Empty, format).Width;
        float firstDeltaWidth = MeasureDeltaTextWidth(graphics, deltaFont, firstDelta, format);
        float secondDeltaWidth = MeasureDeltaTextWidth(graphics, deltaFont, secondDelta, format);
        float slidePadding = GetDeltaSlideDistance(deltaFont.Size);
        float deltaGap = firstDeltaWidth > 0f || secondDeltaWidth > 0f
            ? Math.Max(4f, valueFont.Size * SplitCompletionDeltaGapRatio)
            : 0f;
        float requiredLeftWidth = Math.Max(firstValueWidth / 2f, secondValueWidth / 2f);
        float requiredRightWidth = Math.Max(
            firstValueWidth / 2f + (firstDeltaWidth > 0f ? deltaGap + firstDeltaWidth + slidePadding : 0f),
            secondValueWidth / 2f + (secondDeltaWidth > 0f ? deltaGap + secondDeltaWidth + slidePadding : 0f));
        float labelHeight = labelFont.GetHeight(graphics);
        float valueHeight = valueFont.GetHeight(graphics) + 2f;
        float rowHeight = labelHeight + valueHeight + 2f;
        float totalHeight = rowHeight * 2f + Math.Max(2f, valueFont.Size * SplitCompletionRowGapRatio);
        return requiredLeftWidth <= availableLeftWidth &&
            requiredRightWidth <= availableRightWidth &&
            totalHeight <= availableHeight;
    }

    private static Font CreateFont(float size, SplitCompletionTextStyle style, IUiFontFactory factory) =>
        OverlayTextMetrics.CreatePixelFont(size,
            (style.Bold ? FontStyle.Bold : FontStyle.Regular) | (style.Italic ? FontStyle.Italic : FontStyle.Regular),
            style.FontFamily, factory);

    private static float MeasureDeltaTextWidth(
        Graphics graphics,
        Font deltaFont,
        string deltaText,
        StringFormat format)
    {
        return string.IsNullOrEmpty(deltaText)
            ? 0f
            : graphics.MeasureString(deltaText, deltaFont, Size.Empty, format).Width;
    }

    private static void DrawTimeRow(
        Graphics graphics,
        OverlayRenderContext context,
        Rectangle bounds,
        float centerX,
        string label,
        string value,
        string deltaText,
        SplitComparison comparison,
        string outlineStyle,
        Color labelColor,
        Color valueColor,
        SplitCompletionTextStyle labelStyle,
        SplitCompletionTextStyle valueStyle,
        Color labelOutline,
        Color labelShadow,
        Color valueOutline,
        Color valueShadow,
        Font labelFont,
        Font valueFont,
        Font deltaFont,
        float reservedGap,
        TimeSpan animationDuration,
        TimeSpan elapsed,
        float opacity,
        string deltaHighlightStyle)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        bool isAhead = valueStyle.OutlineThicknessPercent > 0 &&
            SplitCompletionOutlineStyles.Normalize(outlineStyle) != SplitCompletionOutlineStyles.None &&
            comparison.Delta is TimeSpan aheadDelta &&
            aheadDelta < TimeSpan.Zero;

        using var format = new StringFormat(StringFormat.GenericTypographic)
        {
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap
        };

        int labelHeight = Math.Max(1, (int)Math.Ceiling(labelFont.GetHeight(graphics)));
        float labelHalfWidth = Math.Max(0f, Math.Min(centerX - bounds.Left, bounds.Right - centerX));
        var labelRect = Rectangle.FromLTRB(
            (int)Math.Floor(centerX - labelHalfWidth),
            bounds.Top,
            (int)Math.Ceiling(centerX + labelHalfWidth),
            bounds.Top + labelHeight);
        TextEffectRenderer.DrawStyledText(
            graphics,
            label,
            labelFont,
            new TextRenderStyle(labelColor, labelOutline, labelShadow, labelStyle.ShadowPercent, labelStyle.OutlineThicknessPercent, LinearEffects: true),
            labelRect,
            ContentAlignment.MiddleCenter,
            opacity * labelStyle.OpacityPercent / 100f);

        SizeF valueSize = graphics.MeasureString(value, valueFont, bounds.Size, format);
        float gap = string.IsNullOrEmpty(deltaText) ? 0f : reservedGap;
        float startX = centerX - valueSize.Width / 2f;
        FontMetrics valueMetrics = OverlayTextMetrics.GetFontMetrics(graphics, valueFont);
        float valueTextHeight = valueMetrics.Ascent + valueMetrics.Descent;
        float valueBaselineY = bounds.Top + labelHeight + Math.Max(0f, (bounds.Height - labelHeight - valueTextHeight) / 2f) + valueMetrics.Ascent;
        float valueY = valueBaselineY - valueMetrics.Ascent;
        float valueOpacity = opacity * valueStyle.OpacityPercent / 100f;
        var renderStyle = new TextRenderStyle(valueColor, valueOutline, valueShadow,
            valueStyle.ShadowPercent, valueStyle.OutlineThicknessPercent, LinearEffects: true);

        if (isAhead)
        {
            TextEffectRenderer.DrawOutlinedString(
                graphics,
                value,
                valueFont,
                renderStyle,
                startX,
                valueY,
                format,
                elapsed,
                outlineStyle,
                valueOpacity);
        }
        else
        {
            TextEffectRenderer.DrawStyledString(
                graphics,
                value,
                valueFont,
                renderStyle,
                startX,
                valueY,
                format,
                valueOpacity);
        }

        if (!string.IsNullOrEmpty(deltaText))
        {
            Color deltaColor = OverlayColorMath.GetDeltaComparisonColor(
                context.Settings,
                comparison,
                context.Palette,
                context.Settings.Overlay.EnableCurrentDeltaGradientColor);
            if (context.Settings.Overlay.ShowSegmentBestDeltaHighlight &&
                comparison.Delta is TimeSpan deltaValue &&
                deltaValue < TimeSpan.Zero)
            {
                deltaColor = SegmentBestDeltaHighlightColorMath.Apply(deltaColor, deltaHighlightStyle, elapsed.TotalSeconds);
            }

            SplitCompletionDeltaMotion deltaMotion = GetDeltaMotion(
                elapsed,
                animationDuration,
                GetDeltaSlideDistance(deltaFont.Size));
            float deltaX = startX + valueSize.Width + gap + deltaMotion.OffsetX;
            float deltaY = TextEffectRenderer.AlignTextPathCenter(
                graphics,
                value,
                valueFont,
                startX,
                valueY,
                deltaText,
                deltaFont,
                deltaX,
                valueY,
                format);
            SplitCompletionTextStyle deltaAppearance = context.Settings.Overlay.SplitCompletionText.Delta;
            TextRenderStyle deltaStyle = OverlayTextStyles.GetDeltaTextStyle(context.Settings, comparison, context.Palette) with
            {
                Fill = deltaColor,
                ShadowPercent = deltaAppearance.ShadowPercent,
                OutlineThicknessPercent = deltaAppearance.OutlineThicknessPercent
            };
            // Delta has its own ordinary outline; the time's animated outline never applies here.
            TextEffectRenderer.DrawStyledString(
                graphics,
                deltaText,
                deltaFont,
                deltaStyle,
                deltaX,
                deltaY,
                format,
                opacity * deltaMotion.Opacity * deltaAppearance.OpacityPercent / 100f);
        }
    }
}
