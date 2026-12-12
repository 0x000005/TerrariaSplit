using System.Drawing;

namespace TerrariaSplit.UI.Rendering;

internal static class SplitCompletionTimeline
{
    public const int ReservedRowCount = 7;
    private static readonly TimeSpan SplitCompletionFadeDuration = TimeSpan.FromSeconds(0.45);
    private static readonly TimeSpan SplitCompletionDeltaIntroGap = TimeSpan.FromSeconds(0.06);
    private const float SplitCompletionIconTopRatio = 0.05f;
    private const float SplitCompletionDeltaOutroLeadRatio = 0.55f;
    private const float SplitCompletionDeltaIntroDurationRatio = 0.85f;
    private const float SplitCompletionDeltaSlideDistanceRatio = 0.55f;
    private const float SplitCompletionDeltaMinSlideDistance = 10f;
    private const float SplitCompletionDeltaMaxSlideDistance = 20f;

    public static bool TryGetActiveAnimation(
        AppSettings settings,
        SplitCompletionAnimation? animation,
        DateTime nowUtc,
        out TimeSpan elapsed,
        out float opacity)
    {
        elapsed = TimeSpan.Zero;
        opacity = 0f;
        if (animation is null)
        {
            return false;
        }

        elapsed = nowUtc - animation.StartedAtUtc;
        TimeSpan duration = GetAnimationDuration(settings);
        if (elapsed >= duration)
        {
            return false;
        }

        opacity = GetAnimationOpacity(elapsed, duration);
        return true;
    }

    public static TimeSpan GetAnimationDuration(AppSettings settings)
    {
        return TimeSpan.FromSeconds(Math.Clamp(settings.Overlay.SplitCompletionAnimationDurationSeconds, 2f, 20f));
    }

    public static float GetAnimationOpacity(TimeSpan elapsed, TimeSpan duration)
    {
        if (elapsed < TimeSpan.Zero || elapsed >= duration)
        {
            return 0f;
        }

        TimeSpan fadeDuration = GetFadeDuration(duration);
        TimeSpan listFadeDuration = GetListFadeDuration(duration);
        if (elapsed < fadeDuration)
        {
            return EaseInOut((float)((elapsed - listFadeDuration).TotalMilliseconds /
                (fadeDuration - listFadeDuration).TotalMilliseconds));
        }

        TimeSpan fadeOutStart = duration - fadeDuration;
        if (elapsed > fadeOutStart)
        {
            return EaseInOut((float)((duration - listFadeDuration - elapsed).TotalMilliseconds /
                (fadeDuration - listFadeDuration).TotalMilliseconds));
        }

        return 1f;
    }

    public static bool IsOutgoingListPhase(TimeSpan elapsed, TimeSpan duration) =>
        elapsed < GetListFadeDuration(duration);

    public static bool IsIncomingListPhase(TimeSpan elapsed, TimeSpan duration) =>
        elapsed >= duration - GetListFadeDuration(duration);

    public static float GetListOpacity(TimeSpan elapsed, TimeSpan duration)
    {
        TimeSpan listFade = GetListFadeDuration(duration);
        if (IsOutgoingListPhase(elapsed, duration))
        {
            return 1f - EaseInOut((float)(elapsed.TotalMilliseconds / listFade.TotalMilliseconds));
        }

        return IsIncomingListPhase(elapsed, duration)
            ? EaseInOut((float)((elapsed - (duration - listFade)).TotalMilliseconds / listFade.TotalMilliseconds))
            : 0f;
    }

    // The list uses 40% of each existing fade window; the Boss uses the remaining 60%.
    private static TimeSpan GetListFadeDuration(TimeSpan duration) =>
        TimeSpan.FromTicks(GetFadeDuration(duration).Ticks * 2 / 5);

    public static SplitCompletionDeltaMotion GetDeltaMotion(
        TimeSpan elapsed,
        TimeSpan duration,
        float slideDistance)
    {
        if (slideDistance <= 0f || duration <= TimeSpan.Zero)
        {
            return new SplitCompletionDeltaMotion(0f, 1f);
        }

        TimeSpan fadeDuration = GetFadeDuration(duration);
        if (elapsed < TimeSpan.Zero || elapsed >= duration)
        {
            return new SplitCompletionDeltaMotion(slideDistance, 0f);
        }

        TimeSpan fadeOutStart = duration - fadeDuration;
        TimeSpan deltaFadeOutStart = fadeOutStart - TimeSpan.FromMilliseconds(
            fadeDuration.TotalMilliseconds * SplitCompletionDeltaOutroLeadRatio);
        TimeSpan deltaIntroStart = fadeDuration + SplitCompletionDeltaIntroGap;
        TimeSpan deltaIntroDuration = TimeSpan.FromMilliseconds(Math.Max(
            0.24 * 1000d,
            Math.Min(
                0.40 * 1000d,
                fadeDuration.TotalMilliseconds * SplitCompletionDeltaIntroDurationRatio)));
        TimeSpan deltaIntroEnd = deltaIntroStart + deltaIntroDuration;

        if (elapsed < deltaIntroStart)
        {
            return new SplitCompletionDeltaMotion(slideDistance, 0f);
        }

        if (elapsed < deltaIntroEnd)
        {
            float progress = (float)((elapsed - deltaIntroStart).TotalMilliseconds / deltaIntroDuration.TotalMilliseconds);
            float reveal = EaseInOut(progress);
            return new SplitCompletionDeltaMotion(slideDistance * (1f - reveal), reveal);
        }

        if (elapsed > deltaFadeOutStart)
        {
            float progress = (float)((elapsed - deltaFadeOutStart).TotalMilliseconds / fadeDuration.TotalMilliseconds);
            float hide = EaseInOut(progress);
            return new SplitCompletionDeltaMotion(slideDistance * hide, 1f - hide);
        }

        return new SplitCompletionDeltaMotion(0f, 1f);
    }

    public static float GetDeltaSlideDistance(float deltaFontSize)
    {
        return Math.Clamp(
            deltaFontSize * SplitCompletionDeltaSlideDistanceRatio,
            SplitCompletionDeltaMinSlideDistance,
            SplitCompletionDeltaMaxSlideDistance);
    }

    private static TimeSpan GetFadeDuration(TimeSpan duration)
    {
        double seconds = Math.Min(SplitCompletionFadeDuration.TotalSeconds, duration.TotalSeconds * 0.45);
        return TimeSpan.FromSeconds(Math.Max(0.05, seconds));
    }

    private static float EaseInOut(float value)
    {
        float t = Math.Clamp(value, 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    public static (int Index, float Fade) GetIconFrame(TimeSpan elapsed, TimeSpan duration, int count)
    {
        float progress = Math.Clamp((float)(elapsed.TotalMilliseconds / duration.TotalMilliseconds), 0f, 0.999f);
        float position = progress * count;
        int iconIndex = Math.Min(count - 1, (int)position);
        float localProgress = position - iconIndex;
        bool hasNextIcon = iconIndex < count - 1;
        float fadeProgress = hasNextIcon
            ? EaseInOut((localProgress - 0.68f) / 0.32f)
            : 0f;
        return (iconIndex, fadeProgress);
    }

    public static Rectangle GetIconRect(AppSettings settings, Rectangle listBounds, float centerX)
    {
        int maxIconSize = Math.Max(1, Math.Min((int)(listBounds.Width * 0.475f), (int)(listBounds.Height * 0.40f)));
        int minIconSize = Math.Min(OverlayRenderContext.ScaleInt(settings, 90), maxIconSize);
        int iconSize = Math.Clamp(OverlayRenderContext.ScaleInt(settings, 188), minIconSize, maxIconSize);
        int iconX = (int)Math.Round(centerX - iconSize / 2f, MidpointRounding.AwayFromZero);
        iconX = Math.Clamp(iconX, listBounds.Left, listBounds.Right - iconSize);
        return new Rectangle(
            iconX,
            listBounds.Top + Math.Max(0, (int)Math.Round(listBounds.Height * SplitCompletionIconTopRatio)),
            iconSize,
            iconSize);
    }

    public static Rectangle GetAnimationBounds(SplitLayout layout, IReadOnlyList<SplitDisplayRow> rows, int visibleRowCount)
    {
        (int firstRowIndex, int lastRowIndex) = GetRenderedRowRange(rows, visibleRowCount);
        Rectangle firstVisibleRow = layout.GetRowRect(firstRowIndex);
        Rectangle lastVisibleRow = layout.GetRowRect(lastRowIndex);
        int animationHeight = firstVisibleRow.Height * ReservedRowCount +
            layout.RowGap * Math.Max(0, ReservedRowCount - 1);
        int visibleCenterY = firstVisibleRow.Top + (lastVisibleRow.Bottom - firstVisibleRow.Top) / 2;
        int animationTop = visibleCenterY - animationHeight / 2;
        return new Rectangle(firstVisibleRow.X, animationTop, firstVisibleRow.Width, animationHeight);
    }

    private static (int FirstRowIndex, int LastRowIndex) GetRenderedRowRange(IReadOnlyList<SplitDisplayRow> rows, int visibleRowCount)
    {
        if (rows.Count == 0)
        {
            return (0, Math.Max(ReservedRowCount, visibleRowCount) - 1);
        }

        int first = rows.Min(row => row.RowIndex);
        int last = rows.Max(row => row.RowIndex);
        int span = last - first + 1;
        if (span >= ReservedRowCount)
        {
            return (first, last);
        }

        int totalRows = Math.Max(Math.Max(visibleRowCount, last + 1), ReservedRowCount);
        int start = first - (ReservedRowCount - span) / 2;
        start = Math.Clamp(start, 0, Math.Max(0, totalRows - ReservedRowCount));
        return (start, start + ReservedRowCount - 1);
    }

    public static string GetDeltaText(
        AppSettings settings,
        SplitComparison comparison,
        bool showComparison)
    {
        return showComparison && comparison.ShowDelta && comparison.Delta is TimeSpan delta
            ? TimeText.FormatDelta(delta, settings.Overlay.EnableDynamicDeltaTimeUnits)
            : string.Empty;
    }
}
