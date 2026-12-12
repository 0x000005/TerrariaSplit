using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using TerrariaSplit.Configuration;
using TerrariaSplit.Race.Contracts;

namespace TerrariaSplit.Desktop.Race;

internal sealed class RaceLeaderboardWindow : Window
{
    private const int ResizeBorder = 8;
    private readonly Func<AppSettings> getSettings;
    private readonly Action<System.Drawing.Point> savePosition;
    private readonly RaceLeaderboardControl leaderboard;
    private readonly DispatcherTimer positionSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private bool mouseClickThrough;
    private bool ready;
    private bool adjustingBounds;
    private bool closed;

    public RaceLeaderboardWindow(Func<AppSettings> getSettings, Func<string, string> localize,
        Func<string?> getNickname, Action<System.Drawing.Point> savePosition)
    {
        ArgumentNullException.ThrowIfNull(getSettings);
        ArgumentNullException.ThrowIfNull(localize);
        ArgumentNullException.ThrowIfNull(getNickname);
        ArgumentNullException.ThrowIfNull(savePosition);
        this.getSettings = getSettings;
        this.savePosition = savePosition;
        leaderboard = new RaceLeaderboardControl(getSettings(), getNickname);
        Title = "TerrariaSplit - Race Leaderboard";
        ShowInTaskbar = false;
        SystemDecorations = SystemDecorations.None;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;
        CanResize = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        MinWidth = RaceLeaderboardLayout.MinimumSize.Width;
        MinHeight = RaceLeaderboardLayout.MinimumSize.Height;
        Content = leaderboard;
        ApplyPreferredSize();
        Opened += (_, _) =>
        {
            ApplyPreferredSize();
            RestoreWindowPosition();
            ready = true;
            Screens.Changed += OnScreensChanged;
            RequestWindowMode();
        };
        ScalingChanged += (_, _) => { if (ready) ApplyPreferredSize(); };
        PropertyChanged += (_, args) => { if (ready && args.Property == TopmostProperty) RequestWindowMode(); };
        PositionChanged += (_, _) =>
        {
            if (!ready || adjustingBounds || closed) return;
            positionSaveTimer.Stop();
            positionSaveTimer.Start();
        };
        positionSaveTimer.Tick += (_, _) => SavePosition();
        PointerPressed += OnPointerPressed;
        PointerMoved += (_, args) =>
        {
            if (!mouseClickThrough) Cursor = new Cursor(CursorFor(GetResizeEdge(args.GetPosition(this))));
        };
        PointerReleased += (_, _) => { if (ready && !mouseClickThrough) SavePosition(); };
        Closing += (_, _) => SavePosition();
        Closed += (_, _) =>
        {
            closed = true;
            ready = false;
            positionSaveTimer.Stop();
            Screens.Changed -= OnScreensChanged;
            leaderboard.Dispose();
        };
    }

    public event Action<Window, bool>? MouseClickThroughRequested;

    public void ApplySettings()
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(ApplySettings); return; }
        if (closed) return;
        leaderboard.ApplySettings(getSettings());
        ApplyPreferredSize();
    }

    public void UpdateState(RaceRoomState? state)
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => UpdateState(state)); return; }
        if (closed) return;
        leaderboard.UpdateState(state);
        ApplyPreferredSize();
    }

    public void ApplyMouseClickThrough(bool enabled)
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => ApplyMouseClickThrough(enabled)); return; }
        if (closed) return;
        mouseClickThrough = enabled;
        if (enabled) Cursor = new Cursor(StandardCursorType.Arrow);
        if (ready) RequestWindowMode();
    }

    private void RequestWindowMode() => MouseClickThroughRequested?.Invoke(this, mouseClickThrough);

    private void OnPointerPressed(object? sender, PointerPressedEventArgs args)
    {
        if (mouseClickThrough || !args.GetCurrentPoint(this).Properties.IsLeftButtonPressed || WindowState != WindowState.Normal) return;
        if (GetResizeEdge(args.GetPosition(this)) is WindowEdge edge) BeginResizeDrag(edge, args);
        else BeginMoveDrag(args);
        args.Handled = true;
    }

    private WindowEdge? GetResizeEdge(Point point)
    {
        bool left = point.X <= ResizeBorder;
        bool right = point.X >= ClientSize.Width - ResizeBorder;
        bool top = point.Y <= ResizeBorder;
        bool bottom = point.Y >= ClientSize.Height - ResizeBorder;
        return (left, right, top, bottom) switch
        {
            (true, _, true, _) => WindowEdge.NorthWest,
            (_, true, true, _) => WindowEdge.NorthEast,
            (true, _, _, true) => WindowEdge.SouthWest,
            (_, true, _, true) => WindowEdge.SouthEast,
            (true, _, _, _) => WindowEdge.West,
            (_, true, _, _) => WindowEdge.East,
            (_, _, true, _) => WindowEdge.North,
            (_, _, _, true) => WindowEdge.South,
            _ => null
        };
    }

    private static StandardCursorType CursorFor(WindowEdge? edge) => edge switch
    {
        WindowEdge.North or WindowEdge.South => StandardCursorType.SizeNorthSouth,
        WindowEdge.West or WindowEdge.East => StandardCursorType.SizeWestEast,
        WindowEdge.NorthWest or WindowEdge.SouthEast => StandardCursorType.TopLeftCorner,
        WindowEdge.NorthEast or WindowEdge.SouthWest => StandardCursorType.TopRightCorner,
        _ => StandardCursorType.Arrow
    };

    private void ApplyPreferredSize()
    {
        if (closed) return;
        Size preferred = leaderboard.PreferredSize;
        Screen? screen = Screens.ScreenFromWindow(this) ?? Screens.ScreenFromPoint(Position) ?? Screens.Primary;
        double scaling = screen?.Scaling ?? RenderScaling;
        double maximumWidth = screen is null ? preferred.Width : Math.Max(MinWidth, screen.WorkingArea.Width / scaling);
        double maximumHeight = screen is null ? preferred.Height : Math.Max(MinHeight, screen.WorkingArea.Height / scaling);
        adjustingBounds = true;
        try
        {
            Width = Math.Clamp(preferred.Width, MinWidth, maximumWidth);
            Height = Math.Clamp(preferred.Height, MinHeight, maximumHeight);
            if (ready) KeepWithinWorkingArea(screen);
        }
        finally { adjustingBounds = false; }
    }

    private void RestoreWindowPosition()
    {
        RaceLeaderboardSettings saved = getSettings().Race?.Leaderboard ?? new();
        PixelSize pixels = PixelSize.FromSize(new Size(Width, Height), RenderScaling);
        if (saved.WindowPositionX is int x && saved.WindowPositionY is int y && x <= int.MaxValue - pixels.Width && y <= int.MaxValue - pixels.Height)
        {
            var bounds = new PixelRect(x, y, pixels.Width, pixels.Height);
            if (Screens.All.Any(screen =>
                Math.Min(bounds.Right, screen.WorkingArea.Right) - Math.Max(bounds.X, screen.WorkingArea.X) >= Math.Min(48, pixels.Width) &&
                Math.Min(bounds.Bottom, screen.WorkingArea.Bottom) - Math.Max(bounds.Y, screen.WorkingArea.Y) >= Math.Min(48, pixels.Height)))
            {
                Position = new PixelPoint(x, y);
                return;
            }
        }
        if (Screens.Primary is Screen primary)
            Position = new PixelPoint(primary.WorkingArea.X + Math.Max(0, (primary.WorkingArea.Width - pixels.Width) / 2),
                primary.WorkingArea.Y + Math.Max(0, (primary.WorkingArea.Height - pixels.Height) / 2));
    }

    private void KeepWithinWorkingArea(Screen? screen)
    {
        if (screen is null || WindowState != WindowState.Normal) return;
        PixelRect area = screen.WorkingArea;
        PixelSize pixels = PixelSize.FromSize(new Size(Width, Height), RenderScaling);
        Position = new PixelPoint(pixels.Width >= area.Width ? area.X : Math.Clamp(Position.X, area.X, area.Right - pixels.Width),
            pixels.Height >= area.Height ? area.Y : Math.Clamp(Position.Y, area.Y, area.Bottom - pixels.Height));
    }

    private void OnScreensChanged(object? sender, EventArgs args) => ApplyPreferredSize();

    private void SavePosition()
    {
        positionSaveTimer.Stop();
        if (!ready || closed) return;
        savePosition(new System.Drawing.Point(Position.X, Position.Y));
    }
}
