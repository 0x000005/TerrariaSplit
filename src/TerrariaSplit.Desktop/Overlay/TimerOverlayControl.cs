using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using TerrariaSplit.Application;
using TerrariaSplit.Configuration;
using TerrariaSplit.Domain;
using TerrariaSplit.Domain.Formatting;
using TerrariaSplit.Models;
using TerrariaSplit.UI.Rendering;
using TerrariaSplit.UI;
using static TerrariaSplit.UI.Rendering.SplitListLayout;
using FontMetrics = TerrariaSplit.UI.Rendering.FontMetrics;
using Rectangle = System.Drawing.Rectangle;

namespace TerrariaSplit.Desktop.Overlay;

/// <summary>
/// Transparent, platform-neutral overlay. The shell supplies immutable runtime snapshots;
/// interpolation uses the snapshot's actual Stopwatch timer state.
/// All methods are called on the Avalonia UI thread.
/// </summary>
public sealed class TimerOverlayControl : Control, IDisposable
{
    private readonly OverlayTextRenderer text = new();
    private readonly OverlayIconCache icons = new();
    private readonly DispatcherTimer frameTimer;
    private readonly Dictionary<int, SegmentHighlight> segmentHighlights = new();
    private readonly Dictionary<SplitStatusSnapshot, IReadOnlyList<int>> iconDrawOrders = new(ReferenceEqualityComparer.Instance);
    private UiPalette palette;
    private AppSettings settings = AppSettingsDefaults.Create();
    private RuntimeRunSnapshot snapshot = RuntimeRunSnapshot.Empty;
    private TerrariaGameFacts? facts;
    private IReadOnlyList<SplitDisplayRow> rows = [];
    private OverlayLayout layout;
    private bool mouseClickThrough;
    private Color? raceTimerFill;
    private CheatFilterIndicatorLevel raceFilterIndicator;
    private double? unusedTopMargin;
    private OverlayCompletionAnimation? completion;
    private ListPresentation? lastListPresentation;
    private ListPresentation? outgoingList;
    private double lastPresentedListOpacity = 1;
    private bool lastRenderedOutgoingList;
    private bool completionLayoutHandedOff;
    private double completionCenter;
    private Size preferredSize;
    private Size? requestedLayoutSize;
    private ListPresentation? sampledList;
    private TimeSpan sampledTimerElapsed;
    private double sampledCompletionSeconds;
    private long lastListSampleTimestamp;
    private long lastTimerSampleTimestamp;
    private bool listContentDirty = true;
    private bool timerContentDirty = true;
    private bool attachedToVisualTree;
    private bool disposed;

    public TimerOverlayControl()
    {
        palette = UiPalette.From(settings.Overlay.Colors);
        ClipToBounds = false;
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.None);
        frameTimer = new DispatcherTimer
        {
            Interval = RefreshRateSettings.ToInterval(RefreshRateSettings.NormalizeTimerOverlayRefreshHz(settings.Advanced.TimerOverlayRefreshHz))
        };
        frameTimer.Tick += OnFrameTick;
        icons.LoadFailed = (path, exception) => IconLoadFailed?.Invoke(path, exception);
        RebuildLayout();
    }

    public event EventHandler? PreferredSizeChanged;

    public event Action<string, Exception>? IconLoadFailed;

    public Size PreferredSize => preferredSize;
    public Size DefaultLayoutSize { get; private set; }
    public Size MinimumLayoutSize { get; private set; }
    public Rect TimerBounds => layout.Timer;

    public void SetLayoutSize(Size? size)
    {
        Dispatcher.UIThread.VerifyAccess();
        ObjectDisposedException.ThrowIf(disposed, this);
        if (size is Size requested && (!double.IsFinite(requested.Width) || !double.IsFinite(requested.Height)))
            throw new ArgumentOutOfRangeException(nameof(size), "Overlay layout dimensions must be finite.");
        if (requestedLayoutSize == size) return;
        requestedLayoutSize = size;
        RebuildLayout();
        RefreshFrame();
    }

    public double UnusedTopMargin
    {
        get
        {
            if (unusedTopMargin.HasValue) return unusedTopMargin.Value;
            double top = layout.Timer.Top - 32 * Scale;
            ListPresentation? outgoing = UseOutgoingList ? outgoingList : null;
            IReadOnlyList<SplitDisplayRow> visible = outgoing?.Rows ?? rows;
            AppSettings frameSettings = outgoing?.Settings ?? settings;
            OverlayLayout frameLayout = outgoing?.Layout ?? layout;
            double frameScale = Math.Clamp(frameSettings.Overlay.Columns.ScalePercent, 25, 300) / 100d;
            foreach (SplitDisplayRow row in visible)
            {
                SplitStatusSnapshot status = (outgoing?.Snapshot ?? snapshot).Statuses[row.StatusIndex];
                double rowTop = frameLayout.Row(row.RowIndex).Top;
                double fontHeight = new[] { GetNameColumnSettings(frameSettings, status.Definition.IsAttached),
                    GetTimeColumnSettings(frameSettings, status.Definition.IsAttached),
                    GetDeltaColumnSettings(frameSettings, status.Definition.IsAttached) }
                    .Where(column => column.Show)
                    .Select(column => text.Measure("Ag国012", column, frameScale * 1.4).Height).DefaultIfEmpty(0).Max();
                top = Math.Min(top, rowTop - Math.Max(0, (fontHeight - frameLayout.FirstRow.Height) / 2) - 16 * frameScale - 16);
            }
            if (completion is not null) top = Math.Min(top, completion.Bounds.Top - 16 * Scale - 16);
            unusedTopMargin = Math.Max(0, Math.Floor(top));
            return unusedTopMargin.Value;
        }
    }

    public void SetMouseClickThrough(bool value)
    {
        Dispatcher.UIThread.VerifyAccess();
        if (mouseClickThrough == value) return;
        mouseClickThrough = value;
        timerContentDirty = true;
        InvalidateVisual();
    }

    internal void SetRacePresentation(System.Drawing.Color? timerFill, CheatFilterIndicatorLevel? indicator)
    {
        Dispatcher.UIThread.VerifyAccess();
        ObjectDisposedException.ThrowIf(disposed, this);
        Color? fill = timerFill is System.Drawing.Color value ? Color.FromArgb(value.A, value.R, value.G, value.B) : null;
        CheatFilterIndicatorLevel filter = indicator ?? CheatFilterIndicatorLevel.None;
        if (raceTimerFill == fill && raceFilterIndicator == filter) return;
        raceTimerFill = fill;
        raceFilterIndicator = filter;
        timerContentDirty = true;
        InvalidateVisual();
    }

    /// <summary>Copies the settings so a settings draft cannot change a frame mid-render.</summary>
    public void SetSettings(AppSettings value)
    {
        Dispatcher.UIThread.VerifyAccess();
        ObjectDisposedException.ThrowIf(disposed, this);
        settings = AppSettingsCloner.Clone(value);
        palette = UiPalette.From(settings.Overlay.Colors);
        frameTimer.Interval = RefreshRateSettings.ToInterval(RefreshRateSettings.NormalizeTimerOverlayRefreshHz(settings.Advanced.TimerOverlayRefreshHz));
        iconDrawOrders.Clear();
        text.Clear();
        icons.Clear();
        icons.Prepare(snapshot.Statuses, settings);
        RebuildLayout();
        UpdateFrameTimer();
        RefreshFrame();
    }

    public void SetState(RuntimeRunSnapshot value, TerrariaGameFacts? gameFacts = null)
    {
        Dispatcher.UIThread.VerifyAccess();
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(value);
        bool statusesChanged = !SameDisplayStatuses(snapshot.Statuses, value.Statuses);
        bool layoutChanged = statusesChanged || snapshot.CurrentSplitIndex != value.CurrentSplitIndex || snapshot.TimerPhase != value.TimerPhase;
        bool timerChanged = layoutChanged || snapshot.TimerState != value.TimerState;
        bool displayChanged = timerChanged || !Equals(facts, gameFacts);
        if (!displayChanged)
        {
            // Watcher heartbeats carry a newer observation timestamp without
            // changing anything painted by this control.
            snapshot = value;
            facts = gameFacts;
            return;
        }

        snapshot = value;
        facts = gameFacts;
        listContentDirty = true;
        timerContentDirty |= timerChanged;
        iconDrawOrders.Clear();
        if (layoutChanged)
        {
            icons.Prepare(snapshot.Statuses, settings);
            RebuildLayout();
        }

        UpdateFrameTimer();
        RefreshFrame();
    }

    /// <summary>Apply in application-effect order, after synchronizing the update's settings and snapshot.</summary>
    public void ApplyEffect(ApplicationEffect effect)
    {
        Dispatcher.UIThread.VerifyAccess();
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(effect);
        switch (effect)
        {
            case ClearOverlayAnimationEffect:
                ClearCompletionAnimation();
                lastListPresentation = null;
                lastPresentedListOpacity = 1;
                lastRenderedOutgoingList = false;
                segmentHighlights.Clear();
                break;
            case ClearSplitCompletionAnimationEffect:
                ClearCompletionAnimation();
                break;
            case TrackSegmentBestDeltaHighlightEffect track:
                TrackSegmentHighlight(track.SplitIndex);
                break;
            case StartSplitCompletionAnimationEffect start:
                StartCompletionAnimation(start.SplitIndex);
                break;
            default:
                return;
        }
        unusedTopMargin = null;
        listContentDirty = true;
        UpdateFrameTimer();
        RefreshFrame();
        PreferredSizeChanged?.Invoke(this, EventArgs.Empty);
    }

    public void RefreshFrame()
    {
        Dispatcher.UIThread.VerifyAccess();
        InvalidateVisual();
    }

    public int? HitTestSplit(Point point) =>
        completion is null && TryHitRow(layout.Layout, rows, Pixel(point), out int index, out _) ? index : null;

    public int? HitTestCompletedSplitTime(Point point)
    {
        var pixel = Pixel(point);
        return completion is null && TryHitRow(layout.Layout, rows, pixel, out int index, out Rectangle bounds) &&
            IsCompletedTimeHit(settings, snapshot.Statuses[index], bounds, pixel) ? index : null;
    }

    private static System.Drawing.Point Pixel(Point point) => new((int)Math.Floor(point.X), (int)Math.Floor(point.Y));

    public bool HitTestTimer(Point point) =>
        completion is null && (settings.Overlay.Columns.Timer.Show || settings.Overlay.Columns.TimerMilliseconds.Show) && layout.Timer.Contains(point);

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (disposed)
        {
            return;
        }

        DateTime nowUtc = DateTime.UtcNow;
        RefreshContentSamples(Stopwatch.GetTimestamp(), nowUtc);
        icons.BeginRenderFrame();
        double scale = Scale;
        bool outgoing = UseOutgoingList;
        double listOpacity = completion?.GetListOpacity(sampledCompletionSeconds) ?? 1;
        if (listOpacity > 0)
        {
            ListPresentation presentation = outgoing && outgoingList is not null ? outgoingList : sampledList!;
            OverlayFrame frame = presentation.Frame;
            using var opacity = context.PushOpacity(listOpacity);
            foreach (OverlayFrameRow row in frame.PaintOrderRows)
            {
                DrawRow(context, presentation, row, frame.FocusRowIndex, OverlayRenderContext.GetScaleFactor(presentation.Settings));
            }
            if (!outgoing && presentation.Snapshot.Statuses.Count > 0) lastListPresentation = presentation;
        }

        completion?.Render(context, settings, text, icons,
            GetCompletionBounds(),
            completionCenter, scale, sampledList?.NowUtc ?? nowUtc, sampledCompletionSeconds);
        DrawTimer(context, sampledTimerElapsed, scale);
        lastPresentedListOpacity = listOpacity;
        lastRenderedOutgoingList = outgoing;
        UpdateFrameTimer();
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        frameTimer.Stop();
        frameTimer.Tick -= OnFrameTick;
        icons.Dispose();
        text.Clear();
    }

    protected override Size MeasureOverride(Size availableSize) => preferredSize;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        attachedToVisualTree = true;
        UpdateFrameTimer();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        attachedToVisualTree = false;
        frameTimer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private double Scale => OverlayRenderContext.GetScaleFactor(settings);
    private bool UseOutgoingList => completion?.IsOutgoingAt(sampledCompletionSeconds) == true;
    private bool TimerNeedsFrames => snapshot.TimerPhase == SplitTimerPhase.Running &&
        (settings.Overlay.Columns.Timer.Show || settings.Overlay.Columns.TimerMilliseconds.Show);
    private bool ListNeedsFrames => (snapshot.TimerPhase == SplitTimerPhase.Running && rows.Count > 0) || completion is not null ||
        (settings.Overlay.ShowSegmentBestDeltaHighlight && segmentHighlights.Count > 0);
    private TimeSpan ListRefreshInterval => RefreshRateSettings.ToInterval(RefreshRateSettings.NormalizeRunningStatusPaintHz(settings.Advanced.RunningStatusPaintHz));
    private TimeSpan TimerRefreshInterval => RefreshRateSettings.ToInterval(RefreshRateSettings.NormalizeTimerOverlayRefreshHz(settings.Advanced.TimerOverlayRefreshHz));

    private void OnFrameTick(object? sender, EventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.IsVisible != true)
        {
            frameTimer.Stop();
            return;
        }
        if (RefreshContentSamples(Stopwatch.GetTimestamp(), DateTime.UtcNow)) InvalidateVisual();
        UpdateFrameTimer();
    }

    private void UpdateFrameTimer()
    {
        if (!disposed && attachedToVisualTree && TopLevel.GetTopLevel(this)?.IsVisible == true && (TimerNeedsFrames || ListNeedsFrames || icons.NextAnimationFrameUtc.HasValue))
        {
            TimeSpan interval = TimerNeedsFrames ? TimerRefreshInterval : TimeSpan.MaxValue;
            if (ListNeedsFrames && ListRefreshInterval < interval) interval = ListRefreshInterval;
            if (!ListNeedsFrames && icons.NextAnimationFrameUtc is DateTime nextFrame)
            {
                double remaining = Math.Max(1, (nextFrame - DateTime.UtcNow).TotalMilliseconds);
                if (lastListSampleTimestamp != 0)
                    remaining = Math.Max(remaining, ListRefreshInterval.TotalMilliseconds - Stopwatch.GetElapsedTime(lastListSampleTimestamp).TotalMilliseconds);
                TimeSpan iconInterval = TimeSpan.FromMilliseconds(Math.Max(1, remaining));
                if (iconInterval < interval) interval = iconInterval;
            }
            if (frameTimer.Interval != interval) frameTimer.Interval = interval;
            frameTimer.Start();
        }
        else
        {
            frameTimer.Stop();
        }
    }

    private bool RefreshContentSamples(long timestamp, DateTime nowUtc)
    {
        bool changed = false;
        bool iconDue = icons.NextAnimationFrameUtc.HasValue && icons.NextAnimationFrameUtc.Value <= nowUtc;
        if (listContentDirty || sampledList is null ||
            ((ListNeedsFrames || iconDue) && Stopwatch.GetElapsedTime(lastListSampleTimestamp, timestamp) >= ListRefreshInterval))
        {
            sampledCompletionSeconds = completion?.Seconds ?? 0;
            if (completion is not null)
            {
                if (!UseOutgoingList && !completionLayoutHandedOff)
                {
                    completionLayoutHandedOff = true;
                    RebuildLayout();
                }
                if (completion.IsFinishedAt(sampledCompletionSeconds)) ClearCompletionAnimation();
            }
            iconDrawOrders.Clear();
            sampledList = CaptureCurrentList(snapshot.ElapsedAt(timestamp), nowUtc, timestamp);
            lastListSampleTimestamp = timestamp;
            listContentDirty = false;
            changed = true;
        }
        if (timerContentDirty || lastTimerSampleTimestamp == 0 ||
            (TimerNeedsFrames && Stopwatch.GetElapsedTime(lastTimerSampleTimestamp, timestamp) >= TimerRefreshInterval))
        {
            sampledTimerElapsed = snapshot.ElapsedAt(timestamp);
            lastTimerSampleTimestamp = timestamp;
            timerContentDirty = false;
            changed = true;
        }
        return changed;
    }

    private void RebuildLayout()
    {
        listContentDirty = true;
        timerContentDirty = true;
        double? previousUnusedTopMargin = unusedTopMargin;
        unusedTopMargin = null;
        bool ignoreLimit = settings.Route.EnableVisibleGroupCountLimit && settings.Route.ShowAllVisibleGroupsAfterFinalGroup &&
            snapshot.TimerPhase == SplitTimerPhase.Paused && snapshot.CurrentSplitIndex >= snapshot.Statuses.Count &&
            snapshot.Statuses.Count > 0 && (snapshot.Statuses[^1].IsCompleted || snapshot.Statuses[^1].IsSkipped);
        OverlayLayout previousLayout = layout;
        DefaultLayoutSize = OverlayLayout.Create(settings, snapshot.Statuses, snapshot.CurrentSplitIndex, ignoreLimit).Size;
        MinimumLayoutSize = OverlayLayout.Create(settings, snapshot.Statuses, snapshot.CurrentSplitIndex, ignoreLimit, default(Size)).Size;
        layout = OverlayLayout.Create(settings, snapshot.Statuses, snapshot.CurrentSplitIndex, ignoreLimit, requestedLayoutSize);
        if (requestedLayoutSize.HasValue) requestedLayoutSize = layout.Size;
        rows = SplitDisplayRows.Build(settings, snapshot.Statuses, snapshot.CurrentSplitIndex, layout.VisibleRows, ignoreLimit);
        Size next = layout.Size;
        if (next != preferredSize || previousLayout != layout ||
            (previousUnusedTopMargin.HasValue && previousUnusedTopMargin.Value != UnusedTopMargin))
        {
            preferredSize = next;
            InvalidateMeasure();
            PreferredSizeChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private Rect GetCompletionBounds()
    {
        if (completion is not null) return completion.Bounds;
        return GetNaturalCompletionBounds();
    }

    private Rect GetNaturalCompletionBounds() =>
        OverlayLayout.ToRect(SplitCompletionTimeline.GetAnimationBounds(layout.Layout, rows, layout.VisibleRows));

    private void DrawRow(DrawingContext context, ListPresentation presentation, OverlayFrameRow row, int focus, double scale)
    {
        AppSettings settings = presentation.Settings;
        RuntimeRunSnapshot state = presentation.Snapshot;
        SplitStatusSnapshot status = state.Statuses[row.StatusIndex];
        bool current = row.StatusIndex == state.CurrentSplitIndex && state.TimerPhase != SplitTimerPhase.NotStarted;
        bool attached = status.Definition.IsAttached;
        Rectangle bounds = presentation.Layout.Layout.GetRowRect(row.RowIndex);
        ColumnRects columns = GetColumnRects(settings, bounds, attached);
        float emphasis = GetCurrentSplitDepthScale(settings, row.RowIndex, focus);
        float opacity = GetCurrentSplitDepthOpacity(settings, row.RowIndex, focus, 1);
        if (opacity <= 0.01f) return;
        using var depthOpacity = context.PushOpacity(opacity);
        UiPalette palette = presentation.Palette;
        if (!row.IsExpandedCondition || row.DrawExpandedIcons)
        {
            UiColumnSettings icon = GetIconColumnSettings(settings, attached);
            if (icon.Show && columns.Icon is Rectangle iconRect)
            {
                DrawIcons(context, presentation, status, Rectangle.Inflate(iconRect, -2, 0), icon,
                    settings.Overlay.EnableDefeatedBossIconLighting && row.StatusIndex == state.CurrentSplitIndex, emphasis);
            }

            UiColumnSettings name = GetNameColumnSettings(settings, attached);
            if (name.Show && columns.Name is Rectangle nameRect)
            {
                bool completed = status.IsCompleted || SplitRenderData.ShouldShowSkippedTime(status);
                text.Draw(context, status.Definition.DisplayName, name, scale * emphasis, OverlayLayout.ToRect(nameRect),
                    GetColumnContentAlignment(settings, UiColumnDescriptors.Name),
                    OverlayStyles.Name(settings, current, completed, attached, palette));
            }
        }

        UiColumnSettings time = GetTimeColumnSettings(settings, attached);
        if (time.Show && columns.Time is Rectangle timeRect)
        {
            text.Draw(context, row.TimeText, time, scale * emphasis, OverlayLayout.ToRect(timeRect),
                GetColumnContentAlignment(settings, UiColumnDescriptors.Time),
                OverlayStyles.Time(settings, current, row.UseSplitTimeStyle, attached, palette));
        }

        UiColumnSettings difference = GetDeltaColumnSettings(settings, attached);
        if (difference.Show && columns.Delta is Rectangle deltaRect &&
            row.Comparison.ShowDelta && row.Comparison.Delta is TimeSpan delta)
        {
            OverlayTextStyle deltaStyle = OverlayStyles.Delta(settings, delta, row.UseCompletedDeltaGradient, attached, palette);
            if (settings.Overlay.ShowSegmentBestDeltaHighlight && status.IsCompleted &&
                presentation.Highlights.TryGetValue(row.StatusIndex, out SegmentHighlight highlight))
            {
                deltaStyle = deltaStyle with
                {
                    Fill = OverlayStyles.SegmentBestHighlight(deltaStyle.Fill, highlight.Style,
                        Math.Max(0, (presentation.SampleTimestamp - highlight.StartedAt) / (double)Stopwatch.Frequency))
                };
            }

            text.Draw(context, SplitRenderData.FormatSplitDelta(settings, row.Comparison), difference, scale * emphasis,
                OverlayLayout.ToRect(deltaRect), GetColumnContentAlignment(settings, UiColumnDescriptors.Delta), deltaStyle);
        }
    }

    private void DrawTimer(DrawingContext context, TimeSpan elapsed, double scale)
    {
        var columns = settings.Overlay.Columns;
        if (!columns.Timer.Show && !columns.TimerMilliseconds.Show) return;

        FontMetrics Ink(UiColumnSettings column) =>
            column.Show ? text.GetTimerMetrics(column, scale).Ink : default;

        var bounds = SplitLayoutCalculator.GetTimerTextBounds(settings, layout.Layout.TimerRect);
        var line = TimerTextLayout.Place(bounds, Ink(columns.Timer), Ink(columns.TimerMilliseconds));
        double right = bounds.Left;
        if (columns.Timer.Show)
        {
            right = text.DrawTimerText(context, SplitTimerFormatter.FormatWithoutMilliseconds(elapsed), columns.Timer,
                scale, right, line.Baseline, TimerStyle(false));
            right += TimerTextLayout.Gap(settings);
        }
        if (columns.TimerMilliseconds.Show)
        {
            right = text.DrawTimerText(context, SplitTimerFormatter.FormatMilliseconds(elapsed), columns.TimerMilliseconds,
                scale, right, line.Baseline, TimerStyle(true));
        }

        var filter = CheatFilterIndicator.Max(CheatFilterIndicator.Resolve(settings.Automation.AutoCreate), raceFilterIndicator);
        var indicators = line.Indicators(settings, (float)right, mouseClickThrough, filter);
        DrawIndicator(indicators.Mouse);
        DrawIndicator(indicators.Filter);

        void DrawIndicator(TimerIndicator indicator)
        {
            if (indicator.Bounds.IsEmpty) return;
            var dot = indicator.Bounds;
            var color = indicator.Color;
            using var alpha = context.PushOpacity(indicator.Opacity);
            context.DrawEllipse(new SolidColorBrush(Color.FromArgb(color.A, color.R, color.G, color.B)),
                null, new Rect(dot.X, dot.Y, dot.Width, dot.Height));
        }

        OverlayTextStyle TimerStyle(bool milliseconds)
        {
            OverlayTextStyle style = OverlayStyles.Timer(settings, snapshot, elapsed, milliseconds, palette);
            return raceTimerFill is Color fill ? style with { Fill = fill } : style;
        }
    }

    private void DrawIcons(DrawingContext context, ListPresentation presentation, SplitStatusSnapshot status, Rectangle cell,
        UiColumnSettings column, bool current, float emphasis)
    {
        AppSettings settings = presentation.Settings;
        var iconContext = new SplitIconContext(settings, presentation.Snapshot.TimerPhase, presentation.Facts ?? TerrariaGameFacts.Unknown);
        if (!iconDrawOrders.TryGetValue(status, out var indices))
        {
            indices = SplitIconRules.GetIconDrawOrder(iconContext, status, status.Definition);
            iconDrawOrders[status] = indices;
        }
        float opacity = OverlayTextStyles.GetIconOpacity(settings, status.Definition.IsAttached);
        if (indices.Count == 0 || opacity <= 0) return;
        using var imageOpacity = context.PushOpacity(opacity);
        Rectangle slot = GetFirstIconRect(settings, cell, column, emphasis, indices.Count,
            GetColumnContentAlignment(settings, UiColumnDescriptors.Icon));
        int size = slot.Width;
        int step = size + OverlayLayout.ScaleInt(settings, 6);
        ImageRenderStyle effects = OverlayTextStyles.GetIconImageStyle(settings, presentation.Palette, status.Definition.IsAttached);
        foreach (int index in indices)
        {
            bool lit = SplitIconRules.IsIconLit(iconContext, status, status.Definition, index);
            Bitmap? image = icons.Get(status.Definition, index, lit, current, presentation.NowUtc);
            if (image is not null)
            {
                double fit = Math.Min(size / image.Size.Width, size / image.Size.Height);
                Size imageSize = image.Size * fit;
                double renderScale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
                double imageX = slot.X + (size - imageSize.Width) / 2;
                double imageY = slot.Y + (slot.Height - imageSize.Height) / 2;
                Rect imageRect = new(
                    Math.Round(imageX * renderScale) / renderScale,
                    Math.Round(imageY * renderScale) / renderScale,
                    Math.Max(1, Math.Round(imageSize.Width * renderScale)) / renderScale,
                    Math.Max(1, Math.Round(imageSize.Height * renderScale)) / renderScale);
                OverlayImageEffects.Draw(context, image, imageRect, size, OverlayStyles.ToColor(effects.Shadow),
                    OverlayStyles.ToColor(effects.Outline), effects.ShadowPercent, effects.OutlineThicknessPercent);
                context.DrawImage(image, imageRect);
            }

            slot.Offset(step, 0);
        }
    }

    private void StartCompletionAnimation(int completedIndex)
    {
        var animation = SplitCompletionAnimationFactory.Create(settings, snapshot.Statuses, completedIndex, DateTime.UtcNow);
        if (animation is null)
        {
            ClearCompletionAnimation();
            return;
        }

        bool replacing = completion is not null;
        if (!replacing || !lastRenderedOutgoingList)
        {
            outgoingList = lastListPresentation;
        }

        Rect bounds = replacing ? completion!.Bounds : lastListPresentation?.AnimationBounds ?? GetNaturalCompletionBounds();
        if (!replacing)
        {
            completionCenter = lastListPresentation?.AnimationCenter ?? GetCompletionCenter(Scale);
        }
        completion = new OverlayCompletionAnimation(settings, animation, bounds, replacing ? lastPresentedListOpacity : 1);
        sampledCompletionSeconds = 0;
        completionLayoutHandedOff = false;
    }

    private void ClearCompletionAnimation()
    {
        completion = null;
        sampledCompletionSeconds = 0;
        outgoingList = null;
        completionLayoutHandedOff = false;
        RebuildLayout();
    }

    private void TrackSegmentHighlight(int completedIndex)
    {
        segmentHighlights.Remove(completedIndex);
        if (SplitCompletionAnimationFactory.GetHighlightStyle(settings, snapshot.Statuses, completedIndex) is string style)
        {
            segmentHighlights[completedIndex] = new SegmentHighlight(style, Stopwatch.GetTimestamp());
        }
    }

    private ListPresentation CaptureCurrentList(TimeSpan elapsed, DateTime nowUtc, long timestamp)
    {
        var input = new OverlayFrameInput(settings, snapshot.Statuses, snapshot.CurrentSplitIndex, snapshot.TimerPhase, elapsed);
        return new ListPresentation(settings, palette, snapshot, facts, rows, OverlayFrameBuilder.Build(input, rows), layout,
            new Dictionary<int, SegmentHighlight>(segmentHighlights), GetNaturalCompletionBounds(), GetCompletionCenter(Scale, elapsed),
            nowUtc, timestamp);
    }

    private static bool SameDisplayStatuses(IReadOnlyList<SplitStatusSnapshot> left, IReadOnlyList<SplitStatusSnapshot> right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left.Count != right.Count) return false;
        for (int index = 0; index < left.Count; index++)
        {
            SplitStatusSnapshot previous = left[index];
            SplitStatusSnapshot next = right[index];
            if (ReferenceEquals(previous, next)) continue;
            if (!ReferenceEquals(previous.Definition, next.Definition) || previous.Time != next.Time || previous.IsSkipped != next.IsSkipped ||
                previous.IsManuallyCompleted != next.IsManuallyCompleted || !previous.CompletedFactKeys.SequenceEqual(next.CompletedFactKeys, StringComparer.OrdinalIgnoreCase))
                return false;
            int previousCount = previous.FactCompletionTimes?.Count ?? 0;
            if (previousCount != (next.FactCompletionTimes?.Count ?? 0)) return false;
            if (previousCount == 0) continue;
            foreach ((string key, TimeSpan value) in previous.FactCompletionTimes!)
                if (!next.TryGetFactCompletionTime(key, out TimeSpan time) || value != time) return false;
        }
        return true;
    }

    private double GetCompletionCenter(double scale, TimeSpan? elapsed = null)
    {
        var columns = settings.Overlay.Columns;
        var bounds = SplitLayoutCalculator.GetTimerTextBounds(settings, layout.Layout.TimerRect);
        double width = TimerTextLayout.Gap(settings);
        if (TimerTextLayout.AnchorsToTimer(settings))
        {
            if (columns.Timer.Show)
                width += text.MeasureTimerWidth(SplitTimerFormatter.FormatWithoutMilliseconds(elapsed ?? snapshot.ElapsedNow()), columns.Timer, scale);
            if (columns.TimerMilliseconds.Show)
                width += text.MeasureTimerWidth(".00", columns.TimerMilliseconds, scale);
        }
        return TimerTextLayout.CompletionCenter(settings, layout.Layout.FirstRowRect, bounds, (float)width);
    }

    private readonly record struct SegmentHighlight(string Style, long StartedAt);
    private sealed record ListPresentation(AppSettings Settings, UiPalette Palette, RuntimeRunSnapshot Snapshot, TerrariaGameFacts? Facts,
        IReadOnlyList<SplitDisplayRow> Rows, OverlayFrame Frame, OverlayLayout Layout,
        IReadOnlyDictionary<int, SegmentHighlight> Highlights, Rect AnimationBounds, double AnimationCenter, DateTime NowUtc, long SampleTimestamp);
}
