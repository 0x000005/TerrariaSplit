using System.Drawing;
using System.Runtime.InteropServices;
using TerrariaSplit.Configuration;
using TerrariaSplit.Linux.Foreground;
using TerrariaSplit.Linux.Zenith;

internal static class X11FixtureChecks
{
    public static async Task RunAsync()
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("TERRARIA_SPLIT_ISOLATED_X11") != "1" ||
            Environment.GetEnvironmentVariable("DISPLAY") is not { } display || !display.StartsWith(':') ||
            !int.TryParse(display.AsSpan(1), out int number) || number < 151)
            throw new InvalidOperationException("Run this fixture only on its isolated Xvfb display.");
        Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", null);
        Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", "x11");
        using var target = new FixtureWindow(20, 30);
        var settings = new AutoCreateWorldSettings
        {
            EnableZenithStarCatch = true,
            SpecialSeeds = AutoCreateSpecialWorldSeed.Zenith,
            ZenithStarCatchStopStage = AutoCreateZenithStarCatchStage.Pots
        };
        target.Focus();
        using (var input = new X11ForegroundInput(Environment.ProcessId, () => true))
        {
            var session = new FixtureSession(input);
            await LinuxZenithStarCatchAutomation.RunCoreAsync(settings, session, default);
            Check(session.Motions == 13 && target.Pointer() == new Point(8, 8), "real XTest sweeps reach the fixture and rest inside the verified client");
            Check(target.DrainButtonEvents() == 0 && !input.HasUnreleasedInput, "catching stars sends no buttons, keys, or held input");
        }
        using var other = new FixtureWindow(500, 30);
        target.Focus();
        using (var input = new X11ForegroundInput(Environment.ProcessId, () => true))
        {
            var session = new FixtureSession(input) { AfterDelay = elapsed => { if (elapsed == TimeSpan.FromMilliseconds(20)) other.Focus(); } };
            await ExpectFailureAsync<InvalidOperationException>(() => LinuxZenithStarCatchAutomation.RunCoreAsync(settings, session, default));
            Check(session.Motions == 4 && other.DrainMotionEvents() == 0 && other.DrainButtonEvents() == 0,
                "focus loss sends no subsequent pointer motion or cleanup to the other X11 window");
        }
        target.Focus();
        using (var input = new X11ForegroundInput(Environment.ProcessId, () => true))
        {
            var session = new FixtureSession(input) { Screen = new Size(640, 480) };
            await ExpectFailureAsync<InvalidOperationException>(() => LinuxZenithStarCatchAutomation.RunCoreAsync(settings, session, default));
            Check(session.Motions == 0, "observed viewport mismatch is rejected before any X11 sweep");
        }
        target.Focus();
        using (var input = new X11ForegroundInput(Environment.ProcessId, () => true))
        using (var cancellation = new CancellationTokenSource())
        {
            var session = new FixtureSession(input) { AfterDelay = elapsed => { if (elapsed == TimeSpan.FromMilliseconds(20)) cancellation.Cancel(); } };
            await ExpectFailureAsync<OperationCanceledException>(() => LinuxZenithStarCatchAutomation.RunCoreAsync(settings, session, cancellation.Token));
            Check(session.Motions == 5 && target.Pointer() == new Point(8, 8) && !input.HasUnreleasedInput,
                "cancellation leaves the real pointer at a verified in-client rest point");
        }
        Console.WriteLine("PASS: isolated X11 Zenith fixture checks completed; no game or real desktop was used.");
    }

    private static async Task ExpectFailureAsync<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected exception: " + typeof(T).Name);
    }

    private static void Check(bool value, string label)
    {
        if (!value) throw new InvalidOperationException("FAIL: " + label);
        Console.WriteLine("PASS: " + label);
    }

    private sealed class FixtureSession(X11ForegroundInput input) : ILinuxZenithStarCatchSession
    {
        public TimeSpan Elapsed { get; private set; }
        public int Motions { get; private set; }
        public Size Screen { get; init; } = new(320, 220);
        public Action<TimeSpan>? AfterDelay { get; init; }
        public void RequireForeground()
        {
            if (!input.TryGetForeground(out _, out string detail)) throw new InvalidOperationException(detail);
        }
        public LinuxZenithGenerationSnapshot Read() => new(true, true, Screen, Elapsed < TimeSpan.FromMilliseconds(60) ? "Pots" : "Hellforge");
        public void Move(Point point, Size screen)
        {
            if (!input.TryPositionClient(point, screen, out string detail)) throw new InvalidOperationException(detail);
            Motions++;
        }
        public async Task DelayAsync(TimeSpan delay, CancellationToken token)
        {
            await Task.Delay(delay, token);
            Elapsed += delay;
            AfterDelay?.Invoke(Elapsed);
            token.ThrowIfCancellationRequested();
        }
    }

    private sealed class FixtureWindow : IDisposable
    {
        private readonly nint display = Native.XOpenDisplay(null);
        private readonly nuint window;
        public FixtureWindow(int x, int y)
        {
            if (display == 0) throw new InvalidOperationException("The isolated X11 fixture display is unavailable.");
            window = Native.XCreateSimpleWindow(display, Native.XDefaultRootWindow(display), x, y, 320, 220, 0, 0, 0);
            nint data = Marshal.AllocHGlobal(nint.Size);
            try
            {
                Marshal.WriteIntPtr(data, Environment.ProcessId);
                Native.XChangeProperty(display, window, Native.XInternAtom(display, "_NET_WM_PID", 0), 6, 32, 0, data, 1);
            }
            finally { Marshal.FreeHGlobal(data); }
            Native.XSelectInput(display, window, (nint)((1 << 2) | (1 << 3) | (1 << 6)));
            Native.XMapWindow(display, window);
            Native.XSync(display, 0);
        }
        public void Focus() { Native.XSetInputFocus(display, window, 1, 0); Native.XSync(display, 0); }
        public Point Pointer()
        {
            if (Native.XQueryPointer(display, window, out _, out _, out _, out _, out int x, out int y, out _) == 0)
                throw new InvalidOperationException("Fixture pointer is unavailable.");
            return new Point(x, y);
        }
        public int DrainButtonEvents() => Drain(4) + Drain(5);
        public int DrainMotionEvents() => Drain(6);
        private int Drain(int type)
        {
            Native.XSync(display, 0);
            byte[] message = new byte[192];
            int count = 0;
            while (Native.XCheckTypedEvent(display, type, message) != 0) count++;
            return count;
        }
        public void Dispose() { Native.XDestroyWindow(display, window); Native.XSync(display, 0); Native.XCloseDisplay(display); }
    }

    private static class Native
    {
        [DllImport("libX11.so.6")] internal static extern nint XOpenDisplay(string? name);
        [DllImport("libX11.so.6")] internal static extern nuint XDefaultRootWindow(nint display);
        [DllImport("libX11.so.6")] internal static extern nuint XCreateSimpleWindow(nint display, nuint parent, int x, int y, uint width, uint height, uint border, nuint borderPixel, nuint backgroundPixel);
        [DllImport("libX11.so.6")] internal static extern int XChangeProperty(nint display, nuint window, nuint property, nuint type, int format, int mode, nint data, int count);
        [DllImport("libX11.so.6")] internal static extern nuint XInternAtom(nint display, string name, int onlyIfExists);
        [DllImport("libX11.so.6")] internal static extern int XSelectInput(nint display, nuint window, nint mask);
        [DllImport("libX11.so.6")] internal static extern int XMapWindow(nint display, nuint window);
        [DllImport("libX11.so.6")] internal static extern int XSetInputFocus(nint display, nuint window, int revertTo, nuint time);
        [DllImport("libX11.so.6")] internal static extern int XSync(nint display, int discard);
        [DllImport("libX11.so.6")] internal static extern int XQueryPointer(nint display, nuint window, out nuint root, out nuint child, out int rootX, out int rootY, out int clientX, out int clientY, out uint mask);
        [DllImport("libX11.so.6")] internal static extern int XCheckTypedEvent(nint display, int type, [Out] byte[] message);
        [DllImport("libX11.so.6")] internal static extern int XDestroyWindow(nint display, nuint window);
        [DllImport("libX11.so.6")] internal static extern int XCloseDisplay(nint display);
    }
}
