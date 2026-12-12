using System.Drawing;
using TerrariaSplit.Linux.Foreground;
using TerrariaSplit.Linux.Observation;

internal static class GameMotionProbe
{
    public static void Run(int pid)
    {
        var game = LinuxTerrariaProcessDiscovery.TryInspect(pid) ??
            throw new InvalidOperationException("No matching native game process.");
        using var input = new X11ForegroundInput(game);
        if (!input.TryGetForeground(out var window, out var detail) || window is null)
            throw new InvalidOperationException(detail);
        nint display = Native.XOpenDisplay(null);
        if (display == 0) throw new InvalidOperationException("No X11 display.");
        try
        {
            Point Read()
            {
                if (Native.XQueryPointer(display, window.WindowId, out _, out _, out int rx, out int ry,
                    out int x, out int y, out uint mask) == 0 || (mask & 0x1f00) != 0 ||
                    window.ToScreen(new Point(x, y)) != new Point(rx, ry))
                    throw new InvalidOperationException("Pointer buttons or window geometry changed.");
                return new Point(x, y);
            }
            var initial = Read();
            var safe = new Rectangle(Point.Empty, window.ClientSize);
            safe.Inflate(-24, -24);
            if (!safe.Contains(initial)) throw new InvalidOperationException("Place the pointer inside the focused game.");
            Console.WriteLine($"Initial client={initial}, origin={window.ClientOrigin}, screen={window.ScreenSize}");
            try
            {
                foreach (Size delta in new[] { new Size(13, -11), new Size(-9, 11), new Size(5, 7) })
                {
                    Point expected = initial + delta;
                    bool ok = input.TryPositionClient(expected, window.ClientSize, out detail);
                    Point actual = Read();
                    Console.WriteLine($"Expected client={expected}, actual={actual}, detail={detail}");
                    if (!ok || actual != expected) throw new InvalidOperationException("Motion was not acknowledged.");
                }
            }
            finally
            {
                var current = Read();
                if (Math.Abs(current.X - initial.X) <= 24 && Math.Abs(current.Y - initial.Y) <= 24 &&
                    current != initial && input.IsForeground)
                {
                    using var restore = new X11ForegroundInput(game);
                    if (!restore.TryGetForeground(out var focused, out _) || focused != window ||
                        !restore.TryPositionClient(initial, window.ClientSize, out detail) || Read() != initial)
                        throw new InvalidOperationException("Could not restore the initial point: " + detail);
                    Console.WriteLine("PASS: initial pointer position restored.");
                }
            }
        }
        finally { Native.XCloseDisplay(display); }
    }
}
