using System.Runtime.InteropServices;
using TerrariaSplit.Application;
using TerrariaSplit.Configuration;

namespace TerrariaSplit.Linux.Desktop;

public sealed class LinuxDesktopIntegration : IDisposable
{
    private readonly object gate = new();
    private readonly Action<Action> dispatch;
    private readonly XcbConnection? connection;
    private readonly WaylandGlobalShortcutsPortal? portal;
    private readonly ManualResetEventSlim stop = new();
    private readonly Dictionary<NativeChord, HotkeyAction> actions = new();
    private readonly List<NativeChord> grabs = new();
    private readonly HashSet<byte> pressedKeys = new();
    private readonly Dictionary<byte, uint> releasedAt = new();
    private readonly Thread? eventThread;
    private HotkeyBinding<DesktopHotkeyChord>[] definitions = [];
    private LinuxDesktopCapabilities capabilities;
    private ushort ignoredLockModifiers;
    private int registrationGeneration;
    private bool hotkeysSuspended;
    private volatile bool disposed;

    private LinuxDesktopIntegration(
        Action<Action> dispatch,
        XcbConnection? connection,
        LinuxDesktopCapabilities capabilities,
        WaylandGlobalShortcutsPortal? portal = null)
    {
        this.dispatch = dispatch;
        this.connection = connection;
        this.portal = portal;
        this.capabilities = capabilities;
        if (portal is not null)
        {
            portal.Activated += action => Post(registrationGeneration, () => HotkeyPressed?.Invoke(action), isHotkey: true);
            portal.Changed += warnings => Post(registrationGeneration, () => HotkeyRegistrationChanged?.Invoke(warnings));
            portal.Failed += reason =>
            {
                int generation;
                lock (gate)
                {
                    generation = ++registrationGeneration;
                    Volatile.Write(ref this.capabilities, Capabilities with
                    {
                        GlobalHotkeys = DesktopCapability.Unavailable(reason), HotkeyScope = DesktopHotkeyScope.None
                    });
                }

                Post(generation, () => BackendFailure?.Invoke(reason));
            };
        }
        if (connection is not null)
        {
            eventThread = new Thread(PumpEvents)
            {
                IsBackground = true,
                Name = "TerrariaSplit Linux desktop input"
            };
            eventThread.Start();
        }
    }

    public LinuxDesktopCapabilities Capabilities => Volatile.Read(ref capabilities);
    public IReadOnlyList<DesktopHotkeyBinding> GlobalHotkeyBindings => portal?.Bindings ?? [];
    public bool RequiresGlobalHotkeyAuthorization => portal is not null;

    // Callbacks are posted through the dispatcher supplied by the UI shell.
    public event Action<HotkeyAction>? HotkeyPressed;
    public event Action<IReadOnlyList<DesktopHotkeyRegistrationWarning>>? HotkeyRegistrationChanged;
    public event Action<string>? BackendFailure;

    public static LinuxDesktopIntegration Create(Action<Action> dispatch)
    {
        ArgumentNullException.ThrowIfNull(dispatch);
        if (!OperatingSystem.IsLinux())
        {
            return Unavailable("Unavailable", "Linux desktop integration requires Linux.");
        }

        string? sessionType = Environment.GetEnvironmentVariable("XDG_SESSION_TYPE");
        bool isWayland = string.Equals(sessionType, "wayland", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(sessionType, "x11", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        XcbConnection? connection = null;
        string? x11Failure = null;
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY")))
        {
            try
            {
                connection = new XcbConnection();
            }
            catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
            {
                x11Failure = exception.Message;
            }
        }

        WaylandGlobalShortcutsPortal? portal = null;
        string? portalFailure = null;
        if (isWayland)
        {
            try { portal = new WaylandGlobalShortcutsPortal(); }
            catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
            {
                portalFailure = exception.Message;
            }
        }

        try
        {
            DesktopCapability windowUnavailable = DesktopCapability.Unavailable(x11Failure ??
                (isWayland ? "No X11 display is available for this toolkit's overlay window." : "No X11 DISPLAY is configured."));
            var capabilities = new LinuxDesktopCapabilities(
                isWayland ? (portal is not null ? "Wayland (XDG portal; X11 overlay)" : "Wayland (X11 shortcuts and overlay)") : "X11",
                portal is not null || connection is not null
                    ? DesktopCapability.Supported
                    : DesktopCapability.Unavailable(portalFailure ?? windowUnavailable.UnavailableReason!),
                connection is null ? windowUnavailable : connection.SupportsTopmost()
                    ? DesktopCapability.Supported : DesktopCapability.Unavailable("The X11 window manager does not advertise _NET_WM_STATE_ABOVE."),
                connection is null ? windowUnavailable : connection.SupportsInputShape()
                    ? DesktopCapability.Supported : DesktopCapability.Unavailable("The X11 server does not support SHAPE 1.1 input regions."),
                connection is null ? windowUnavailable : connection.HasCompositor()
                    ? DesktopCapability.Supported : DesktopCapability.Unavailable("No X11 compositing manager is advertised; per-pixel overlay transparency is unavailable."))
            {
                HotkeyScope = portal is not null ? DesktopHotkeyScope.Desktop : connection is null
                    ? DesktopHotkeyScope.None : isWayland ? DesktopHotkeyScope.X11Applications : DesktopHotkeyScope.Desktop
            };
            return new LinuxDesktopIntegration(dispatch, connection, capabilities, portal);
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        {
            connection?.Dispose();
            portal?.Dispose();
            return Unavailable("Unavailable", exception.Message);
        }

        LinuxDesktopIntegration Unavailable(string backend, string reason)
        {
            DesktopCapability unsupported = DesktopCapability.Unavailable(reason);
            return new LinuxDesktopIntegration(dispatch, null, new LinuxDesktopCapabilities(
                backend, unsupported, unsupported, unsupported, unsupported));
        }
    }

    public IReadOnlyList<DesktopHotkeyRegistrationWarning> RegisterConfiguredHotkeys(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (portal is not null)
            {
                registrationGeneration++;
                return portal.Register(settings);
            }

            definitions = HotkeyBindings.Resolve(settings, DesktopHotkeyChord.Parse);
            return RegisterCore();
        }
    }

    // Invoke only from an explicit user action. BindShortcuts can show a desktop
    // authorization dialog and the desktop may grant different key bindings.
    public async Task<IReadOnlyList<DesktopHotkeyRegistrationWarning>> RequestGlobalHotkeyPermissionAsync(
        AppSettings settings, string parentWindow = "", CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Task<IReadOnlyList<DesktopHotkeyRegistrationWarning>> request;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (portal is null) return RegisterConfiguredHotkeys(settings);
            registrationGeneration++;
            request = portal.RequestPermissionAsync(settings, parentWindow, cancellationToken);
        }

        IReadOnlyList<DesktopHotkeyRegistrationWarning> warnings = await request.ConfigureAwait(false);
        if (portal.Bindings.Count > 0)
            Volatile.Write(ref capabilities, Capabilities with
            {
                GlobalHotkeys = DesktopCapability.Supported, HotkeyScope = DesktopHotkeyScope.Desktop
            });
        return warnings;
    }

    public void UnregisterHotkeys()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            definitions = [];
            UnregisterCore();
            portal?.Unregister();
        }
    }

    // Settings capture suspends delivery, not the desktop's authorization.
    // Closing a portal session here would require a new authorization dialog.
    public void SuspendHotkeys()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            hotkeysSuspended = true;
            UnregisterCore();
        }
    }

    public IReadOnlyList<DesktopHotkeyRegistrationWarning> ResumeHotkeys(AppSettings settings)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            hotkeysSuspended = false;
            return RegisterConfiguredHotkeys(settings);
        }
    }

    // Pass the toolkit's realized X11 XID, not its GtkWidget/GdkWindow pointer.
    // Topmost success means the EWMH request was accepted by the X server; the
    // window manager remains responsible for its final stacking policy.
    public DesktopWindowApplyResult ApplyOverlayWindow(nuint x11WindowId, bool alwaysOnTop, bool clickThrough)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (connection is null || !connection.IsConnected)
            {
                return new DesktopWindowApplyResult(
                    DesktopOperationResult.Unavailable(Capabilities.AlwaysOnTop),
                    DesktopOperationResult.Unavailable(Capabilities.MouseClickThrough));
            }

            if (x11WindowId == 0 || x11WindowId > uint.MaxValue)
            {
                var invalid = new DesktopOperationResult(false, "A valid X11 window ID is required.");
                return new DesktopWindowApplyResult(invalid, invalid);
            }

            uint window = (uint)x11WindowId;
            if (connection.ValidateWindow(window) is string error)
            {
                var invalid = new DesktopOperationResult(false, error);
                return new DesktopWindowApplyResult(invalid, invalid);
            }

            DesktopOperationResult topmost = Capabilities.AlwaysOnTop.IsSupported
                ? connection.SetTopmost(window, alwaysOnTop)
                : DesktopOperationResult.Unavailable(Capabilities.AlwaysOnTop);
            DesktopOperationResult passthrough = Capabilities.MouseClickThrough.IsSupported
                ? connection.SetClickThrough(window, clickThrough)
                : DesktopOperationResult.Unavailable(Capabilities.MouseClickThrough);
            connection.Flush();
            return new DesktopWindowApplyResult(topmost, passthrough);
        }
    }

    private IReadOnlyList<DesktopHotkeyRegistrationWarning> RegisterCore()
    {
        UnregisterCore();
        var warnings = new List<DesktopHotkeyRegistrationWarning>();
        Dictionary<uint, List<byte>>? keyMap = null;
        ushort altMask = 8;
        if (!hotkeysSuspended && connection is not null && connection.IsConnected)
        {
            keyMap = connection.ReadKeyboardMap();
            (altMask, ignoredLockModifiers) = connection.ReadModifierMasks(keyMap);
        }

        foreach (var definition in definitions)
        {
            if (hotkeysSuspended || !DesktopHotkeyChord.TryGetChord(definition, warnings, out var chord)) continue;

            if (!Capabilities.GlobalHotkeys.IsSupported || connection is null || keyMap is null)
            {
                Warn(DesktopHotkeyWarningKind.Unavailable, Capabilities.GlobalHotkeys.UnavailableReason ?? "The X11 connection was closed.");
                continue;
            }

            if (!keyMap.TryGetValue(chord.KeySym, out List<byte>? keyCodes))
            {
                Warn(DesktopHotkeyWarningKind.SystemRegistrationFailed, "The configured key is not present in the current X11 keyboard map.");
                continue;
            }

            ushort modifiers = (ushort)((chord.Shift ? 1 : 0) | (chord.Control ? 4 : 0) | (chord.Alt ? altMask : 0));
            if (keyCodes.Any(keyCode => actions.ContainsKey(new NativeChord(keyCode, modifiers))))
            {
                Warn(DesktopHotkeyWarningKind.Duplicate, "The current keyboard map assigns this key to an already registered hotkey.");
                continue;
            }

            var actionGrabs = new List<NativeChord>();
            string? failure = null;
            foreach (byte keyCode in keyCodes)
            {
                foreach (ushort lockedModifiers in EnumerateLockVariants(modifiers, ignoredLockModifiers))
                {
                    failure = connection.GrabKey(keyCode, lockedModifiers);
                    if (failure is not null)
                    {
                        break;
                    }

                    actionGrabs.Add(new NativeChord(keyCode, lockedModifiers));
                }

                if (failure is not null)
                {
                    break;
                }
            }

            if (failure is not null)
            {
                foreach (NativeChord grab in actionGrabs)
                {
                    connection.UngrabKey(grab.KeyCode, grab.Modifiers);
                }

                Warn(DesktopHotkeyWarningKind.SystemRegistrationFailed, failure);
                continue;
            }

            grabs.AddRange(actionGrabs);
            foreach (byte keyCode in keyCodes)
            {
                actions.Add(new NativeChord(keyCode, modifiers), definition.Action);
            }

            void Warn(DesktopHotkeyWarningKind kind, string detail) =>
                warnings.Add(new DesktopHotkeyRegistrationWarning(definition.Action, definition.Keys, kind, detail));
        }

        connection?.Flush();
        return warnings.ToArray();
    }

    private void UnregisterCore()
    {
        registrationGeneration++;
        if (connection is not null && connection.IsConnected)
        {
            foreach (NativeChord grab in grabs)
            {
                connection.UngrabKey(grab.KeyCode, grab.Modifiers);
            }

            connection.Flush();
        }

        grabs.Clear();
        actions.Clear();
        pressedKeys.Clear();
        releasedAt.Clear();
    }

    private void PumpEvents()
    {
        try
        {
            while (!disposed && !stop.Wait(8))
            {
                var received = new List<HotkeyAction>();
                IReadOnlyList<DesktopHotkeyRegistrationWarning>? mappingWarnings = null;
                int generation;
                lock (gate)
                {
                    if (disposed)
                    {
                        return;
                    }

                    if (connection is null || !connection.IsConnected)
                    {
                        throw new InvalidOperationException("The X11 desktop connection was closed.");
                    }

                    IntPtr nativeEvent;
                    while ((nativeEvent = connection.PollEvent()) != IntPtr.Zero)
                    {
                        try
                        {
                            byte responseType = Marshal.ReadByte(nativeEvent);
                            if ((responseType & 0x80) != 0)
                            {
                                continue; // Ignore synthetic SendEvent messages.
                            }

                            byte keyCode = Marshal.ReadByte(nativeEvent, 1);
                            if (responseType == 2)
                            {
                                uint timestamp = unchecked((uint)Marshal.ReadInt32(nativeEvent, 4));
                                if (releasedAt.Remove(keyCode, out uint releasedTimestamp) && releasedTimestamp != timestamp)
                                {
                                    pressedKeys.Remove(keyCode);
                                }

                                ushort modifiers = unchecked((ushort)Marshal.ReadInt16(nativeEvent, 28));
                                // The event state also contains held mouse buttons.
                                // XGrabKey's modifier matching only uses keyboard bits.
                                modifiers &= (ushort)(0xff & ~ignoredLockModifiers);
                                if (actions.TryGetValue(new NativeChord(keyCode, modifiers), out HotkeyAction action) &&
                                    pressedKeys.Add(keyCode))
                                {
                                    received.Add(action);
                                }
                            }
                            else if (responseType == 3 && pressedKeys.Contains(keyCode))
                            {
                                // Legacy X11 autorepeat emits a release/press pair
                                // with an identical timestamp. Retaining its release
                                // time also preserves quick real release/press pairs.
                                releasedAt[keyCode] = unchecked((uint)Marshal.ReadInt32(nativeEvent, 4));
                            }
                            else if (responseType == 34 && Marshal.ReadByte(nativeEvent, 4) != 2)
                            {
                                received.Clear();
                                if (portal is null) mappingWarnings = RegisterCore();
                            }
                        }
                        finally
                        {
                            XcbConnection.FreeEvent(nativeEvent);
                        }
                    }

                    generation = registrationGeneration;
                }

                foreach (HotkeyAction action in received)
                {
                    Post(generation, () => HotkeyPressed?.Invoke(action), isHotkey: true);
                }

                if (mappingWarnings is not null)
                {
                    Post(generation, () => HotkeyRegistrationChanged?.Invoke(mappingWarnings));
                }
            }
        }
        catch (InvalidOperationException exception)
        {
            if (!disposed)
            {
                DesktopCapability unavailable = DesktopCapability.Unavailable(exception.Message);
                Volatile.Write(ref capabilities, Capabilities with
                {
                    GlobalHotkeys = portal is null ? unavailable : Capabilities.GlobalHotkeys,
                    HotkeyScope = portal is null ? DesktopHotkeyScope.None : Capabilities.HotkeyScope,
                    AlwaysOnTop = unavailable, MouseClickThrough = unavailable, Transparency = unavailable
                });
                Post(registrationGeneration, () => BackendFailure?.Invoke(exception.Message));
            }
        }
    }

    private void Post(int generation, Action callback, bool isHotkey = false)
    {
        dispatch(() =>
        {
            lock (gate)
            {
                if (disposed || isHotkey && hotkeysSuspended || generation != registrationGeneration)
                {
                    return;
                }
            }

            callback();
        });
    }

    private static IEnumerable<ushort> EnumerateLockVariants(ushort modifiers, ushort ignoredLocks)
    {
        // Enumerate only subsets of the lock masks, including no locks.
        ushort subset = ignoredLocks;
        while (true)
        {
            yield return (ushort)(modifiers | subset);
            if (subset == 0)
            {
                yield break;
            }

            subset = (ushort)((subset - 1) & ignoredLocks);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            UnregisterCore();
            stop.Set();
        }

        if (eventThread is not null && eventThread != Thread.CurrentThread)
        {
            eventThread.Join();
        }

        lock (gate)
        {
            connection?.Dispose();
            stop.Dispose();
        }

        portal?.Dispose();
    }

    private readonly record struct NativeChord(byte KeyCode, ushort Modifiers);
}
