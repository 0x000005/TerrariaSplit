using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using TerrariaSplit.Desktop.Overlay;
using TerrariaSplit.UI.Rendering;

namespace TerrariaSplit.Desktop;

internal sealed partial class OverlayWindow
{
    private const double OverlayResizeBorder = 8;
    private const int MinimumVisibleOverlayLength = 48;
    private static readonly Cursor HorizontalResizeCursor = new(StandardCursorType.SizeWestEast);
    private static readonly Cursor VerticalResizeCursor = new(StandardCursorType.SizeNorthSouth);
    private static readonly Cursor NorthWestResizeCursor = new(StandardCursorType.TopLeftCorner);
    private static readonly Cursor NorthEastResizeCursor = new(StandardCursorType.TopRightCorner);
    private static readonly Cursor SouthWestResizeCursor = new(StandardCursorType.BottomLeftCorner);
    private static readonly Cursor SouthEastResizeCursor = new(StandardCursorType.BottomRightCorner);
    private readonly DispatcherTimer windowPositionSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private Size? requestedOverlaySize;
    private Size previousDefaultOverlaySize;
    private int previousOverlayScale;
    private int previousReservedRows;
    private double previousOverlayRowHeight;
    private double overlayTopCrop;
    private double overlayWindowFit = 1;
    private Point displayedTimerOffset;
    private double displayedRenderScaling = 1;
    private bool hasDisplayedOverlayLayout;
    private bool applyingOverlayBounds;
    private bool overlayPlacementInitialized;
    private bool resizeAnimationCleared;
    private WindowEdge? activeResizeEdge;
    private PixelPoint? resizeTimerAnchor;

    private void InitializeOverlayResizing()
    {
        CanResize = true;
        PointerPressed += OnOverlayPointerPressed;
        PointerMoved += OnOverlayPointerMoved;
        PointerReleased += (_, args) =>
        {
            if (args.InitialPressMouseButton != MouseButton.Left) return;
            activeResizeEdge = null;
            resizeTimerAnchor = null;
            resizeAnimationCleared = false;
            QueueOverlayWindowPositionSave();
        };
        PointerExited += (_, _) => Cursor = null;
        Resized += OnOverlayResized;
        PositionChanged += (_, _) => QueueOverlayWindowPositionSave();
        ScalingChanged += (_, _) => ResizeToOverlay();
        overlay.PreferredSizeChanged += (_, _) => ResizeToOverlay();
        windowPositionSaveTimer.Tick += (_, _) =>
        {
            windowPositionSaveTimer.Stop();
            PersistOverlayWindowPosition();
        };
        Screens.Changed += OnScreensChanged;
        Closed += (_, _) =>
        {
            Screens.Changed -= OnScreensChanged;
            windowPositionSaveTimer.Stop();
        };
    }

    private void InitializeOverlayPlacement()
    {
        if (overlayPlacementInitialized) return;
        overlayPlacementInitialized = true;
        ResizeToOverlay(false);
        if ((Screens.ScreenFromWindow(this) ?? Screens.Primary) is not { } screen) return;

        var saved = session.CurrentSettings.Overlay;
        var location = saved.WindowPositionX is int x && saved.WindowPositionY is int y
            ? AddPixelOffset(new PixelPoint(x, y), 0, overlayTopCrop * overlayWindowFit * RenderScaling)
            : (PixelPoint?)null;
        if (location.HasValue && Screens.All.Any(candidate => HasUsefulOverlayArea(location.Value, candidate.WorkingArea)))
        {
            Position = location.Value;
        }
        else
        {
            Position = CenterOverlay(screen.WorkingArea);
        }
    }

    private void OnOverlayPointerPressed(object? sender, PointerPressedEventArgs args)
    {
        if (passThrough || !args.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (management is not null and not Management.SettingsWindow)
        {
            management.Activate();
            args.Handled = true;
            return;
        }

        activeResizeEdge = ResolveOverlayResizeEdge(args.GetPosition(this), ClientSize);
        resizeTimerAnchor = null;
        resizeAnimationCleared = false;
        args.Handled = true;
        if (activeResizeEdge is { } edge)
        {
            // The Windows status surface keeps the timer fixed while its edges
            // resize. Edges alongside/below the timer resize the timer surface.
            if (args.GetPosition(this).Y < displayedTimerOffset.Y)
                resizeTimerAnchor = GetDisplayedTimerScreenPosition();
            BeginResizeDrag(edge, args);
        }
        else
        {
            BeginMoveDrag(args);
        }
    }

    private void OnOverlayPointerMoved(object? sender, PointerEventArgs args)
    {
        if (management is not null || passThrough)
        {
            Cursor = null;
            return;
        }

        Cursor = ResolveOverlayResizeEdge(args.GetPosition(this), ClientSize) switch
        {
            WindowEdge.West or WindowEdge.East => HorizontalResizeCursor,
            WindowEdge.North or WindowEdge.South => VerticalResizeCursor,
            WindowEdge.NorthWest => NorthWestResizeCursor,
            WindowEdge.NorthEast => NorthEastResizeCursor,
            WindowEdge.SouthWest => SouthWestResizeCursor,
            WindowEdge.SouthEast => SouthEastResizeCursor,
            _ => null
        };
    }

    private static WindowEdge? ResolveOverlayResizeEdge(Point point, Size size)
    {
        bool left = point.X <= OverlayResizeBorder;
        bool right = point.X >= size.Width - OverlayResizeBorder;
        bool top = point.Y <= OverlayResizeBorder;
        bool bottom = point.Y >= size.Height - OverlayResizeBorder;
        if (left && top) return WindowEdge.NorthWest;
        if (right && top) return WindowEdge.NorthEast;
        if (left && bottom) return WindowEdge.SouthWest;
        if (right && bottom) return WindowEdge.SouthEast;
        if (left) return WindowEdge.West;
        if (right) return WindowEdge.East;
        if (top) return WindowEdge.North;
        if (bottom) return WindowEdge.South;
        return null;
    }

    private void OnOverlayResized(object? sender, WindowResizedEventArgs args)
    {
        if (!ready || !overlayPlacementInitialized || applyingOverlayBounds || management is not null) return;
        if (args.Reason != WindowResizeReason.User &&
            !(args.Reason == WindowResizeReason.Unspecified && activeResizeEdge.HasValue)) return;

        applyingOverlayBounds = true;
        try
        {
            if (!resizeAnimationCleared)
            {
                overlay.ApplyEffect(new ClearOverlayAnimationEffect());
                resizeAnimationCleared = true;
            }
            // The Viewbox only fits an oversized layout to a small monitor.
            // Interactive resizing changes layout geometry, not font/icon scale.
            requestedOverlaySize = new Size(
                Math.Max(1, args.ClientSize.Width / overlayWindowFit),
                Math.Max(1, args.ClientSize.Height / overlayWindowFit + overlayTopCrop));
            overlay.SetLayoutSize(requestedOverlaySize);
            requestedOverlaySize = overlay.PreferredSize;
            ApplyOverlayBounds(resizeTimerAnchor);
            RememberOverlayLayoutContext();
        }
        finally
        {
            applyingOverlayBounds = false;
        }
        QueueOverlayWindowPositionSave();
    }

    private void OnScreensChanged(object? sender, EventArgs args) => ResizeToOverlay();

    private void ResizeToOverlay(bool anchorTimer = true)
    {
        if (applyingOverlayBounds) return;
        PixelPoint? timerAnchor = anchorTimer && hasDisplayedOverlayLayout
            ? GetDisplayedTimerScreenPosition() : null;
        applyingOverlayBounds = true;
        try
        {
            UpdateRequestedOverlaySize();
            overlay.SetLayoutSize(requestedOverlaySize);
            requestedOverlaySize = overlay.PreferredSize;
            ApplyOverlayBounds(timerAnchor);
            RememberOverlayLayoutContext();
        }
        finally
        {
            applyingOverlayBounds = false;
        }
    }

    private void UpdateRequestedOverlaySize()
    {
        Size defaults = overlay.DefaultLayoutSize;
        int scale = Math.Clamp(session.CurrentSettings.Overlay.Columns.ScalePercent, 25, 300);
        int rows = GetReservedOverlayRows();
        if (requestedOverlaySize is not { } requested)
        {
            requestedOverlaySize = defaults;
            return;
        }
        if (previousOverlayScale == 0) return;

        double ratio = scale / (double)previousOverlayScale;
        double width = Math.Round(requested.Width * ratio, MidpointRounding.AwayFromZero) + defaults.Width -
            Math.Round(previousDefaultOverlaySize.Width * ratio, MidpointRounding.AwayFromZero);
        double height = Math.Round(requested.Height * ratio, MidpointRounding.AwayFromZero);
        if (rows > previousReservedRows && previousOverlayRowHeight > 0)
        {
            double targetRowHeight = Math.Round(previousOverlayRowHeight * ratio, MidpointRounding.AwayFromZero);
            // Match the existing Windows row-growth rule: retain the previous
            // row height when a route starts reserving additional rows.
            int low = Math.Max(1, (int)Math.Ceiling(height));
            int high = Math.Max(low, Math.Min(10000,
                low + (int)Math.Ceiling((rows - previousReservedRows) * (targetRowHeight + OverlayLayout.ScaleInt(session.CurrentSettings, OverlayLayout.BaseRowGap)))));
            while (high < 10000 && GetOverlayRowHeight(high, rows) < targetRowHeight)
                high = Math.Min(10000, high + Math.Max(1, (int)Math.Ceiling(targetRowHeight)));
            if (GetOverlayRowHeight(high, rows) >= targetRowHeight)
            {
                while (low + 1 < high)
                {
                    int middle = low + (high - low) / 2;
                    if (GetOverlayRowHeight(middle, rows) >= targetRowHeight) high = middle;
                    else low = middle;
                }
                height = high;
            }
        }
        requestedOverlaySize = new Size(Math.Max(1, width), Math.Max(1, height));
    }

    private double GetOverlayRowHeight(int height, int rows)
    {
        int S(int value) => OverlayLayout.ScaleInt(session.CurrentSettings, value);
        int contentHeight = height - S(12) * 2;
        int timerHeight = Math.Clamp((int)(contentHeight * 0.17), S(82), S(110));
        return Math.Clamp((contentHeight - timerHeight - S(10) - (rows - 1) * S(OverlayLayout.BaseRowGap)) / rows, S(42), S(58));
    }

    private void RememberOverlayLayoutContext()
    {
        previousDefaultOverlaySize = overlay.DefaultLayoutSize;
        previousOverlayScale = Math.Clamp(session.CurrentSettings.Overlay.Columns.ScalePercent, 25, 300);
        previousReservedRows = GetReservedOverlayRows();
        int gap = OverlayLayout.ScaleInt(session.CurrentSettings, OverlayLayout.BaseRowGap);
        previousOverlayRowHeight = (overlay.TimerBounds.Top - OverlayLayout.ScaleInt(session.CurrentSettings, 12) -
            (previousReservedRows - 1) * gap - OverlayLayout.ScaleInt(session.CurrentSettings, 2)) / previousReservedRows;
    }

    private int GetReservedOverlayRows() => Math.Max(OverlayLayout.AnimationRows,
        SplitDisplayRows.GetReservedRowCount(session.CurrentSettings, session.RuntimeSnapshot.Statuses));

    private void ApplyOverlayBounds(PixelPoint? timerAnchor)
    {
        Size size = overlay.PreferredSize;
        double width = Math.Max(32, size.Width);
        double height = Math.Max(24, size.Height);
        overlay.Width = viewport.Width = width;
        overlay.Height = height;
        var screen = ready ? Screens.ScreenFromWindow(this) ?? Screens.Primary : null;
        double scaling = RenderScaling;
        overlayTopCrop = screen is null ? 0 : Math.Clamp(
            Math.Ceiling(height - screen.WorkingArea.Height / scaling), 0, Math.Min(height - 1, overlay.UnusedTopMargin));
        Canvas.SetTop(overlay, -overlayTopCrop);
        viewport.Height = height - overlayTopCrop;
        overlayWindowFit = screen is null ? 1 : Math.Min(1, Math.Min(
            screen.WorkingArea.Width / (width * scaling), screen.WorkingArea.Height / (viewport.Height * scaling)));
        Size minimum = overlay.MinimumLayoutSize;
        MinWidth = Math.Min(width, minimum.Width) * overlayWindowFit;
        MinHeight = Math.Min(viewport.Height, Math.Max(24, minimum.Height - overlayTopCrop)) * overlayWindowFit;
        Width = Math.Floor(width * overlayWindowFit);
        Height = Math.Floor(viewport.Height * overlayWindowFit);
        displayedTimerOffset = new Point(overlay.TimerBounds.X * overlayWindowFit,
            (overlay.TimerBounds.Y - overlayTopCrop) * overlayWindowFit);
        displayedRenderScaling = scaling;
        hasDisplayedOverlayLayout = true;
        if (timerAnchor.HasValue)
            Position = AddPixelOffset(timerAnchor.Value, -displayedTimerOffset.X * scaling, -displayedTimerOffset.Y * scaling);
        if (overlayPlacementInitialized && screen is not null &&
            !Screens.All.Any(candidate => HasUsefulOverlayArea(Position, candidate.WorkingArea)))
            Position = CenterOverlay(screen.WorkingArea);
    }

    private PixelPoint GetDisplayedTimerScreenPosition() => AddPixelOffset(Position,
        displayedTimerOffset.X * displayedRenderScaling, displayedTimerOffset.Y * displayedRenderScaling);

    private bool HasUsefulOverlayArea(PixelPoint location, PixelRect work)
    {
        long width = Math.Max(1, (long)Math.Ceiling(Width * RenderScaling));
        long height = Math.Max(1, (long)Math.Ceiling(Height * RenderScaling));
        long visibleWidth = Math.Min((long)location.X + width, work.Right) - Math.Max(location.X, work.X);
        long visibleHeight = Math.Min((long)location.Y + height, work.Bottom) - Math.Max(location.Y, work.Y);
        return visibleWidth >= Math.Min(MinimumVisibleOverlayLength, width) &&
            visibleHeight >= Math.Min(MinimumVisibleOverlayLength, height);
    }

    private PixelPoint CenterOverlay(PixelRect work) => AddPixelOffset(new PixelPoint(work.X, work.Y),
        Math.Max(0, (work.Width - Width * RenderScaling) / 2),
        Math.Max(0, (work.Height - Height * RenderScaling) / 2));

    private static PixelPoint AddPixelOffset(PixelPoint location, double x, double y) => new(
        (int)Math.Clamp(Math.Round(location.X + x), int.MinValue, int.MaxValue),
        (int)Math.Clamp(Math.Round(location.Y + y), int.MinValue, int.MaxValue));

    private void QueueOverlayWindowPositionSave()
    {
        if (!ready || !overlayPlacementInitialized || applyingOverlayBounds) return;
        windowPositionSaveTimer.Stop();
        windowPositionSaveTimer.Start();
    }

    private void PersistOverlayWindowPosition()
    {
        if (!overlayPlacementInitialized) return;
        windowPositionSaveTimer.Stop();
        PixelPoint compositePosition = AddPixelOffset(Position, 0, -overlayTopCrop * overlayWindowFit * RenderScaling);
        var saved = session.SaveWindowPosition(compositePosition.X, compositePosition.Y);
        if (saved.Failed)
            AppLog.Failure("Desktop", "desktop.save.failed", saved.Message, "Saving window placement.", saved.Exception);
    }
}
