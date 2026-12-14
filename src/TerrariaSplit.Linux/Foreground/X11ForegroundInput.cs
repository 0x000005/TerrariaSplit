using System.Drawing;
using TerrariaSplit.Linux.Observation;
using TerrariaSplit.Terraria.Automation;

namespace TerrariaSplit.Linux.Foreground;

/// <summary>Coordinates reported by the X server, in physical root/client pixels.</summary>
public sealed record LinuxForegroundWindow(uint WindowId, uint RootWindowId, int ProcessId,
    Point ClientOrigin, Size ClientSize, Size ScreenSize)
{
    public Point ToScreen(Point clientPoint) => new(checked(ClientOrigin.X + clientPoint.X), checked(ClientOrigin.Y + clientPoint.Y));
}

/// <summary>
/// System input for one verified, already focused native X11 Terraria window.
/// No activation, target writes, hooks, synthetic SendEvent, or keyboard-map changes.
/// </summary>
public sealed class X11ForegroundInput : IDisposable
{
    private readonly object gate = new();
    private readonly X11InputConnection connection;
    private readonly int processId;
    private readonly Func<bool> isCurrentProcess;
    private readonly Dictionary<uint, byte> ownedKeys = [];
    private uint boundRoot;
    private bool ownedLeftMouse;
    private bool stopped;
    private bool disposed;
    private uint boundWindow;
    private Point? positionedPoint;

    public X11ForegroundInput(LinuxTerrariaProcessInfo process)
        : this(process.ProcessId, () => LinuxTerrariaProcessDiscovery.IsCurrent(process))
    {
        LinuxTerrariaProcessInfo? inspected = LinuxTerrariaProcessDiscovery.TryInspect(process.ProcessId);
        if (inspected is null || inspected.StartTimeClockTicks != process.StartTimeClockTicks ||
            inspected.ManagedAssemblyPath != process.ManagedAssemblyPath)
        {
            Dispose();
            throw new InvalidOperationException("The requested process is not the current native Terraria client.");
        }
    }

    // The fixture binds its own process identity; production always uses the verified game constructor.
    internal X11ForegroundInput(int processId, Func<bool> isCurrentProcess)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("X11 foreground input requires Linux.");
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(processId);
        ArgumentNullException.ThrowIfNull(isCurrentProcess);
        this.processId = processId;
        this.isCurrentProcess = isCurrentProcess;
        connection = new X11InputConnection();
    }

    public bool IsForeground => TryGetForeground(out _, out _);
    public bool HasUnreleasedInput { get { lock (gate) return ownedLeftMouse || ownedKeys.Count > 0; } }

    public bool TryGetForeground(out LinuxForegroundWindow? window, out string detail)
    {
        lock (gate)
        {
            LinuxForegroundWindow? result = null;
            bool success = Execute(() => result = ValidateTarget(), out detail);
            window = result;
            return success;
        }
    }

    public bool TryPositionClient(Point point, Size observedGameScreen, out string detail)
        => TryPositionClient(point, observedGameScreen, out detail, out _);

    // A motion request can complete before the compositor has acknowledged its
    // coordinates. Retry only the motion, never a button press or a lost session.
    internal async Task PositionMenuPointerAsync(Point point, Size screen, string targetName, CancellationToken token)
    {
        for (int attempt = 1; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            if (TryPositionClient(point, screen, out string detail, out bool missed)) return;
            if (!missed || attempt == AutomationRetryPolicy.MaxAttempts)
            {
                var error = new InvalidOperationException($"{targetName} pointer placement (attempt {attempt}): {detail}");
                error.Data["AutomationStage"] = targetName + " pointer placement";
                throw error;
            }
            // Outside the server grab. The next attempt revalidates focus,
            // window identity, dimensions and point ownership before moving.
            await Task.Delay(AutomationRetryPolicy.Delay, token).ConfigureAwait(false);
        }
    }

    private bool TryPositionClient(Point point, Size observedGameScreen, out string detail, out bool missed)
    {
        lock (gate)
        {
            positionedPoint = null;
            string? mismatch = null;
            bool sent = Execute(() =>
            {
                LinuxForegroundWindow target = ValidateTarget();
                // Scaling an unverified game viewport to a window is unsafe. Require a 1:1 viewport.
                if (observedGameScreen != target.ClientSize)
                    throw new InvalidOperationException($"Observed game screen {observedGameScreen} differs from the X11 client {target.ClientSize}.");
                if (point.X < 0 || point.Y < 0 || point.X >= target.ClientSize.Width || point.Y >= target.ClientSize.Height)
                    throw new InvalidOperationException("The requested point is outside the verified client area.");
                Point screen = target.ToScreen(point);
                if (screen.X < 0 || screen.Y < 0 || screen.X >= target.ScreenSize.Width || screen.Y >= target.ScreenSize.Height ||
                    screen.X > short.MaxValue || screen.Y > short.MaxValue)
                    throw new InvalidOperationException("The requested client point is not on the current X11 screen.");
                connection.RequirePointTarget(target.WindowId, target.RootWindowId, screen);
                connection.FakeInput(6, 0, target.RootWindowId, (short)screen.X, (short)screen.Y);
                if (!connection.PointerAtTarget(target.WindowId, screen, out Point actual))
                {
                    mismatch = $"The pointer did not reach the requested position. Client={point}, origin={target.ClientOrigin}, " +
                        $"expected screen={screen}, actual={actual}, desktop={target.ScreenSize}, window=0x{target.WindowId:x}.";
                    return;
                }
                positionedPoint = screen;
            }, out detail);
            missed = sent && mismatch is not null;
            if (missed) detail = mismatch!;
            return sent && !missed;
        }
    }

    public bool TrySetLeftMouse(bool down, out string detail)
    {
        lock (gate)
        {
            if (!down && !ownedLeftMouse) { detail = "No mouse press is owned by this session."; return true; }
            return Execute(() =>
            {
                if (down)
                {
                    LinuxForegroundWindow target = ValidateTarget();
                    if (ownedLeftMouse) return;
                    if (positionedPoint is not { } point) throw new InvalidOperationException("Position the pointer on a verified game target before pressing.");
                    connection.RequirePointerTarget(target.WindowId, point);
                    connection.RequireNoModifiers();
                    if ((connection.PointerMask(target.RootWindowId) & 0x1F00) != 0)
                        throw new InvalidOperationException("A physical mouse button is already held.");
                }
                connection.FakeInput(down ? (byte)4 : (byte)5, 1, boundRoot);
                ownedLeftMouse = down;
            }, out detail, allowStopped: !down);
        }
    }

    public bool TryScroll(int direction, out string detail)
    {
        lock (gate)
        {
            return Execute(() =>
            {
                if (direction is not (-1 or 1)) throw new InvalidOperationException("A scroll request must be one verified wheel step.");
                LinuxForegroundWindow target = ValidateTarget();
                if (positionedPoint is not { } point) throw new InvalidOperationException("Position the pointer on the verified save list before scrolling.");
                connection.RequirePointerTarget(target.WindowId, point);
                connection.RequireNoModifiers();
                if ((connection.PointerMask(target.RootWindowId) & 0x1F00) != 0)
                    throw new InvalidOperationException("A physical mouse button is already held.");
                byte button = direction < 0 ? (byte)4 : (byte)5;
                try { connection.FakeInput(4, button, target.RootWindowId); }
                finally { connection.FakeInput(5, button, target.RootWindowId); }
            }, out detail);
        }
    }

    /// <summary>Uses an existing unshifted X11 keysym; modifier keys must be sent explicitly.</summary>
    public bool TrySetKey(uint keySym, bool down, out string detail)
    {
        lock (gate)
        {
            return Execute(() =>
            {
                if (!down)
                {
                    ReleaseKey(keySym);
                    return;
                }
                ValidateTarget();
                if (ownedKeys.ContainsKey(keySym)) return;
                byte keyCode = connection.ResolveUnshiftedKey(keySym);
                if (connection.KeyPressed(keyCode))
                    throw new InvalidOperationException("The requested key is already physically held.");
                connection.FakeInput(2, keyCode, boundRoot);
                ownedKeys.Add(keySym, keyCode);
            }, out detail, allowStopped: !down);
        }
    }

    /// <summary>Types characters represented by the current X11 keyboard layout, without remapping it.</summary>
    public Task TypeTextAsync(string text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        cancellationToken.ThrowIfCancellationRequested();
        (uint Symbol, bool Shift)[] keys;
        lock (gate)
        {
            List<(uint Symbol, bool Shift)> resolved = [];
            if (!Execute(() =>
            {
                _ = ValidateTarget();
                connection.RequireNoModifiers();
                foreach (char value in text)
                {
                    if (char.IsControl(value) || char.IsSurrogate(value))
                        throw new InvalidDataException("Text contains a control character or unsupported surrogate.");
                    resolved.Add(connection.ResolveCharacter(value));
                }
            }, out string detail)) throw new InvalidOperationException(detail);
            keys = resolved.ToArray();
        }
        foreach ((uint symbol, bool shift) in keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (shift) SetKey(0xFFE1, true);
                cancellationToken.ThrowIfCancellationRequested();
                SetKey(symbol, true);
                cancellationToken.ThrowIfCancellationRequested();
            }
            finally
            {
                try { SetKey(symbol, false); }
                finally { if (shift) SetKey(0xFFE1, false); }
            }
        }
        return Task.CompletedTask;
    }

    public bool TryReleaseOwnedInput(out string detail)
    {
        lock (gate)
        {
            if (!ownedLeftMouse && ownedKeys.Count == 0) { detail = "No input is owned by this session."; return true; }
            return Execute(ReleaseOwnedInput, out detail, allowStopped: true);
        }
    }

    // XTEST state belongs to the server, not the focused window. Balance only our
    // successful presses, using the original codes even if the keyboard map changed.
    private void ReleaseKey(uint symbol)
    {
        if (!ownedKeys.TryGetValue(symbol, out byte code)) return;
        connection.FakeInput(3, code, boundRoot);
        ownedKeys.Remove(symbol);
    }

    private void ReleaseOwnedInput()
    {
        if (ownedLeftMouse)
        {
            connection.FakeInput(5, 1, boundRoot);
            ownedLeftMouse = false;
        }
        foreach (uint symbol in ownedKeys.Keys.Reverse().ToArray()) ReleaseKey(symbol);
    }

    private void SetKey(uint symbol, bool down)
    {
        if (!TrySetKey(symbol, down, out string detail)) throw new InvalidOperationException(detail);
    }

    private LinuxForegroundWindow ValidateTarget()
    {
        if (!isCurrentProcess()) throw new InvalidOperationException("The bound native Terraria process ended or changed identity.");
        LinuxForegroundWindow target = connection.ReadFocusedWindow(processId);
        if (boundWindow != 0 && target.WindowId != boundWindow)
            throw new InvalidOperationException("The focused window changed; the foreground session stopped.");
        boundWindow = target.WindowId;
        boundRoot = target.RootWindowId;
        return target;
    }

    private bool Execute(Action action, out string detail, bool allowStopped = false)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (stopped && !allowStopped) { detail = "This foreground session stopped after losing its verified target."; return false; }
        bool grabbed = false;
        try
        {
            // Bound validation and one input request are serialized by the server, closing
            // the focus-change race between checking the target and dispatching system input.
            connection.GrabServer(processId);
            grabbed = true;
            action();
            detail = allowStopped ? "Released session-owned input." :
                "Verified X11 focus, X-Resource client PID, process identity, and live client geometry.";
            return true;
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or InvalidDataException or OverflowException)
        {
            stopped = true;
            detail = exception.Message;
            if (grabbed && !allowStopped && (ownedLeftMouse || ownedKeys.Count > 0))
            {
                try { ReleaseOwnedInput(); }
                catch (InvalidOperationException release) { detail += " Input release failed: " + release.Message; }
            }
            if (ownedLeftMouse || ownedKeys.Count > 0)
                detail += " Session-owned input remains held; physically release the affected input.";
            return false;
        }
        finally { if (grabbed) connection.UngrabServer(); }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            try { TryReleaseOwnedInput(out _); }
            finally { disposed = true; connection.Dispose(); }
        }
    }
}
