using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using TerrariaSplit.Application;
using TerrariaSplit.Configuration;
using TerrariaSplit.Linux.Desktop;

static void Assert(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException("FAIL: " + label);
    Console.WriteLine("PASS: " + label);
}

AppSettings settings = new();
settings.Hotkeys.PauseResumeKey = "F8";
settings.Hotkeys.ResetKey = "F6";
settings.Hotkeys.MouseClickThroughKey = "F9";
settings.Hotkeys.CreateWorldKey = "F10";
settings.Hotkeys.PracticeWorldKey = "F11";
settings.Hotkeys.ManualSplitKey = "F12";
settings.Advanced.EnableManualSplit = true;
if (args.Contains("--hotkey-rules"))
{
    Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", "x11");
    Environment.SetEnvironmentVariable("DISPLAY", null);
    using var offline = LinuxDesktopIntegration.Create(action => action());
    Assert(offline.RegisterConfiguredHotkeys(settings).Select(warning => warning.Action).SequenceEqual(
        [HotkeyAction.PauseResume, HotkeyAction.Reset, HotkeyAction.MouseClickThrough, HotkeyAction.CreateWorld,
            HotkeyAction.PracticeWorld, HotkeyAction.ManualSplit]), "all enabled actions retain registration priority");
    settings.Hotkeys.PauseResumeKey = "Ctrl + Shift + Enter";
    settings.Hotkeys.ResetKey = "Return, Shift, Control";
    settings.Hotkeys.MouseClickThroughKey = " 0 ";
    settings.Hotkeys.CreateWorldKey = "None";
    settings.Hotkeys.PracticeWorldKey = "Control, F25";
    settings.Advanced.EnableManualSplit = false;
    var warnings = offline.RegisterConfiguredHotkeys(settings);
    Assert(warnings is [
        { Action: HotkeyAction.PauseResume, Kind: DesktopHotkeyWarningKind.Unavailable },
        { Action: HotkeyAction.Reset, Kind: DesktopHotkeyWarningKind.Duplicate },
        { Action: HotkeyAction.PracticeWorld, Kind: DesktopHotkeyWarningKind.Invalid }
    ], "native aliases collide, unsupported keys warn, and cleared or disabled bindings are omitted");
    Assert(HotkeyGesture.Parse("K, Alt, Control, Shift")?.Format() == "Ctrl + Alt + Shift + K" &&
        HotkeyGesture.Parse("Ctrl + Alt + Shift + K")?.ToSettingsValue() == "K, Control, Alt, Shift",
        "display and settings modifier order round-trip");
    return;
}
if (args.Contains("--wayland-unavailable"))
{
    Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", "wayland");
    Environment.SetEnvironmentVariable("DISPLAY", null);
    using LinuxDesktopIntegration unavailable = LinuxDesktopIntegration.Create(action => action());
    Assert(unavailable.Capabilities.Backend.StartsWith("Wayland"), "Wayland detected");
    Assert(!unavailable.Capabilities.AlwaysOnTop.IsSupported && !unavailable.Capabilities.MouseClickThrough.IsSupported, "Wayland window limitations explicit");
    Assert(!unavailable.Capabilities.GlobalHotkeys.IsSupported, "missing portal not misreported");
    Assert(unavailable.RegisterConfiguredHotkeys(settings).Count == 6, "all unavailable keys reported");
    return;
}

if (args.Contains("--portal"))
{
    Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", "wayland");
    using LinuxDesktopIntegration portal = LinuxDesktopIntegration.Create(action => action());
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(portal.Capabilities));
    Assert(portal.Capabilities.GlobalHotkeys.IsSupported, "portal available");
    Assert(portal.Capabilities.HotkeyScope == DesktopHotkeyScope.Desktop, "portal shortcuts have desktop scope");
    Assert(portal.RegisterConfiguredHotkeys(settings).Count == 6, "no automatic portal authorization");
    string? portalMode = Environment.GetEnvironmentVariable("FAKE_PORTAL_MODE");
    if (portalMode is "cancel" or "revoke-pending" or "unregister-pending")
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        using var pendingRevoked = new ManualResetEventSlim();
        portal.BackendFailure += _ => pendingRevoked.Set();
        bool canceled = false;
        Task<IReadOnlyList<DesktopHotkeyRegistrationWarning>> pending = portal.RequestGlobalHotkeyPermissionAsync(settings, cancellationToken: cancellation.Token);
        if (portalMode != "revoke-pending")
        {
            await Task.Delay(300);
            if (portalMode == "cancel") cancellation.Cancel();
            else portal.UnregisterHotkeys();
        }
        else
        {
            Assert(await Task.WhenAny(pending, Task.Delay(1500)) == pending, "pending-session revocation cancels before timeout");
            Assert(pendingRevoked.Wait(TimeSpan.FromSeconds(1)), "pending-session revocation reported");
        }
        try { await pending; }
        catch (OperationCanceledException) { canceled = true; }
        Assert(canceled, "portal authorization can be canceled");
        Assert(portal.GlobalHotkeyBindings.Count == 0, "canceled authorization enables no shortcuts");
        return;
    }

    using var revoked = new ManualResetEventSlim();
    using var changed = new ManualResetEventSlim();
    portal.BackendFailure += _ => revoked.Set();
    portal.HotkeyRegistrationChanged += _ => changed.Set();
    Task<IReadOnlyList<DesktopHotkeyRegistrationWarning>> permission = portal.RequestGlobalHotkeyPermissionAsync(settings);
    await Task.Delay(100);
    Assert(portal.RegisterConfiguredHotkeys(settings).Count == 6, "same configuration while authorization pending preserves request");
    IReadOnlyList<DesktopHotkeyRegistrationWarning> result = await permission;
    foreach (var warning in result) Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(warning));
    if (portalMode == "deny")
    {
        Assert(result.Count == 6, "denied shortcuts individually reported");
        Assert(portal.GlobalHotkeyBindings.Count == 0, "denied authorization enables no shortcuts");
        Assert(portal.RegisterConfiguredHotkeys(settings).Count == 6, "denied authorization is not remembered as success");
        return;
    }

    int expectedBindings = portalMode == "subset" ? 3 : 6;
    Assert(result.Count == 6 - expectedBindings, "portal returns only actually granted shortcuts");
    Assert(portal.GlobalHotkeyBindings.Count == expectedBindings, "actual portal bindings returned");
    Assert(portal.GlobalHotkeyBindings.All(binding => binding.TriggerDescription.StartsWith("Desktop-")), "desktop-selected triggers not replaced with requested keys");
    Assert(portal.RegisterConfiguredHotkeys(settings).Count == 6 - expectedBindings, "authorized bindings stay active");
    if (portalMode == "revoke")
    {
        Assert(revoked.Wait(TimeSpan.FromSeconds(5)), "desktop revocation reported");
        Assert(portal.GlobalHotkeyBindings.Count == 0 && !portal.Capabilities.GlobalHotkeys.IsSupported, "revocation clears bindings and capability");
        Assert(portal.ResumeHotkeys(settings).Count == 6, "revoked settings require authorization again");
        return;
    }
    if (portalMode == "change")
    {
        Assert(changed.Wait(TimeSpan.FromSeconds(5)), "desktop shortcut changes reported");
        Assert(portal.GlobalHotkeyBindings.Count == 1 && portal.GlobalHotkeyBindings[0].TriggerDescription == "Desktop-Changed", "changed bindings reflect actual desktop grant");
        Assert(portal.RegisterConfiguredHotkeys(settings).Count == 5, "removed desktop bindings individually reported");
        return;
    }

    using var activated = new ManualResetEventSlim();
    portal.HotkeyPressed += action => { if (action == HotkeyAction.Reset) activated.Set(); };
    portal.SuspendHotkeys();
    Assert(portal.GlobalHotkeyBindings.Count == expectedBindings, "settings suspension preserves portal authorization");
    await Task.Delay(450);
    Assert(!activated.IsSet, "portal activations suppressed during settings capture");
    Assert(portal.ResumeHotkeys(settings).Count == 6 - expectedBindings, "settings close restores authorized bindings without prompting");
    Console.WriteLine("READY_FOR_PORTAL_ACTIVATION");
    Assert(activated.Wait(TimeSpan.FromSeconds(10)), "portal activation routed");
    portal.SuspendHotkeys();
    settings.Hotkeys.ResetKey = "F7";
    Assert(portal.ResumeHotkeys(settings).Count == 6, "changed settings invalidate old portal registration");
    Assert(portal.GlobalHotkeyBindings.Count == 0, "changed settings do not claim old keys remain authorized");
    Assert((await portal.RequestGlobalHotkeyPermissionAsync(settings)).Count == 6 - expectedBindings, "changed settings can be explicitly reauthorized");
    Assert(portal.GlobalHotkeyBindings.Single(binding => binding.Action == HotkeyAction.Reset).ConfiguredKeys == "F7", "reauthorized bindings reflect updated settings");
    portal.UnregisterHotkeys();
    Assert(portal.GlobalHotkeyBindings.Count == 0, "portal session unregistered");
    activated.Reset();
    await Task.Delay(300);
    Assert(!activated.IsSet, "old portal activations ignored after unregister");
    Assert(portal.ResumeHotkeys(settings).Count == 6, "unregister does not retain an authorization claim");
    return;
}

if (!args.Contains("--x11-isolated") || Environment.GetEnvironmentVariable("TERRARIA_SPLIT_ISOLATED_X11") != "1")
    throw new InvalidOperationException("X11 input tests require run-x11.sh and its isolated Xvfb display.");

Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", "x11");
var events = new ConcurrentQueue<HotkeyAction>();
using LinuxDesktopIntegration desktop = LinuxDesktopIntegration.Create(action => action());
Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(desktop.Capabilities));
Assert(desktop.Capabilities.GlobalHotkeys.IsSupported, "X11 global hotkeys available");
Assert(desktop.Capabilities.MouseClickThrough.IsSupported, "SHAPE 1.1 available");
Assert(desktop.RegisterConfiguredHotkeys(settings).Count == 0, "six distinct hotkeys registered");
Assert(desktop.Capabilities.HotkeyScope == DesktopHotkeyScope.Desktop, "X11 session shortcuts have desktop scope");
desktop.HotkeyPressed += events.Enqueue;
using (LinuxDesktopIntegration conflict = LinuxDesktopIntegration.Create(action => action()))
{
    var warnings = conflict.RegisterConfiguredHotkeys(settings);
    Assert(warnings.Count == 6 && warnings.All(warning => warning.Kind == DesktopHotkeyWarningKind.SystemRegistrationFailed), "X11 server conflicts detected for all six keys");
}
settings.Hotkeys.ResetKey = "F8";
Assert(desktop.RegisterConfiguredHotkeys(settings).Single().Kind == DesktopHotkeyWarningKind.Duplicate, "duplicate hotkey rejected");
settings.Hotkeys.ResetKey = "F6";
settings.Hotkeys.CreateWorldKey = "ControlKey";
Assert(desktop.RegisterConfiguredHotkeys(settings).Single().Kind == DesktopHotkeyWarningKind.Invalid, "modifier-only key rejected");
settings.Hotkeys.CreateWorldKey = "F10";
settings.Advanced.EnableManualSplit = false;
Assert(desktop.RegisterConfiguredHotkeys(settings).Count == 0, "manual split disabled without warning");
using (LinuxDesktopIntegration manual = LinuxDesktopIntegration.Create(action => action()))
{
    AppSettings onlyManual = new();
    onlyManual.Hotkeys.PauseResumeKey = "None";
    onlyManual.Hotkeys.ResetKey = "None";
    onlyManual.Hotkeys.MouseClickThroughKey = "None";
    onlyManual.Hotkeys.ManualSplitKey = "F12";
    onlyManual.Advanced.EnableManualSplit = true;
    Assert(manual.RegisterConfiguredHotkeys(onlyManual).Count == 0, "disabled manual split is not grabbed");
}
settings.Advanced.EnableManualSplit = true;
Assert(desktop.RegisterConfiguredHotkeys(settings).Count == 0, "six hotkeys restored");
desktop.SuspendHotkeys();
using (LinuxDesktopIntegration suspended = LinuxDesktopIntegration.Create(action => action()))
{
    Assert(suspended.RegisterConfiguredHotkeys(settings).Count == 0, "settings suspension releases X11 grabs");
}
settings.Hotkeys.ResetKey = "F7";
Assert(desktop.ResumeHotkeys(settings).Count == 0, "resume registers updated settings");
settings.Hotkeys.ResetKey = "F6";
Assert(desktop.RegisterConfiguredHotkeys(settings).Count == 0, "original settings restored");

IntPtr display = Native.XOpenDisplay(null);
Assert(display != IntPtr.Zero, "test window display opened");
nuint root = Native.XDefaultRootWindow(display);
nuint window = Native.XCreateSimpleWindow(display, root, 20, 20, 200, 100, 0, 0, 0);
Native.XMapWindow(display, window);
Native.XSync(display, 0);
try
{
    Assert(desktop.ApplyOverlayWindow(window, true, true).ClickThrough.Succeeded, "empty input region applied");
    IntPtr shape = Native.XShapeGetRectangles(display, window, 2, out int count, out _);
    Native.XFree(shape);
    Assert(count == 0, "server confirms zero hit-test rectangles");
    Assert(desktop.ApplyOverlayWindow(window, false, false).ClickThrough.Succeeded, "input region restored");
    shape = Native.XShapeGetRectangles(display, window, 2, out count, out _);
    Native.XFree(shape);
    Assert(count > 0, "server confirms restored hit-test region");
    Native.XResizeWindow(display, window, 250, 140);
    Native.XSync(display, 0);
    shape = Native.XShapeGetRectangles(display, window, 2, out count, out _);
    Assert(count == 1 && Marshal.ReadInt16(shape, 4) == 250 && Marshal.ReadInt16(shape, 6) == 140, "restored input region follows resize");
    Native.XFree(shape);
    Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", null);
    Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", "isolated-wayland-marker");
    using (LinuxDesktopIntegration xwayland = LinuxDesktopIntegration.Create(action => action()))
    {
        Assert(xwayland.Capabilities.Backend.StartsWith("Wayland"), "Wayland inferred when session type is absent");
        Assert(xwayland.Capabilities.MouseClickThrough.IsSupported, "XWayland overlay SHAPE detected independently of session type");
        Assert(xwayland.Capabilities.HotkeyScope == DesktopHotkeyScope.X11Applications, "portal-free Wayland shortcuts explicitly limited to X11 applications");
        Assert(xwayland.ApplyOverlayWindow(window, false, true).ClickThrough.Succeeded, "XWayland-marked session accepts real XID passthrough");
        shape = Native.XShapeGetRectangles(display, window, 2, out count, out _);
        Native.XFree(shape);
        Assert(count == 0, "XWayland-marked session actually clears server input shape");
        Assert(xwayland.ApplyOverlayWindow(window, false, false).ClickThrough.Succeeded, "XWayland-marked session restores server input shape");
    }
    Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", null);
    Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", "x11");
    var invalid = desktop.ApplyOverlayWindow(0, true, true);
    Assert(!invalid.Topmost.Succeeded && !invalid.ClickThrough.Succeeded, "invalid window not reported as successful");

    byte f8 = Native.XKeysymToKeycode(display, 0xffc5);
    Native.XTestFakeKeyEvent(display, f8, 1, 0);
    Native.XFlush(display);
    await Task.Delay(1000);
    Assert(events.Count(action => action == HotkeyAction.PauseResume) == 1, "held hotkey fires only once across autorepeat");
    Native.XTestFakeKeyEvent(display, f8, 0, 0);
    Native.XSync(display, 0);
    await Task.Delay(100);
    Native.XTestFakeKeyEvent(display, f8, 1, 0);
    Native.XTestFakeKeyEvent(display, f8, 0, 0);
    Native.XSync(display, 0);
    await Task.Delay(100);
    Assert(events.Count(action => action == HotkeyAction.PauseResume) == 2, "hotkey fires again after release");

    byte caps = Native.XKeysymToKeycode(display, 0xffe5);
    Native.XTestFakeKeyEvent(display, caps, 1, 0);
    Native.XTestFakeKeyEvent(display, caps, 0, 0);
    Native.XTestFakeKeyEvent(display, f8, 1, 0);
    Native.XTestFakeKeyEvent(display, f8, 0, 0);
    Native.XSync(display, 0);
    await Task.Delay(100);
    Assert(events.Count(action => action == HotkeyAction.PauseResume) == 3, "Caps Lock does not block hotkeys");
    byte num = Native.XKeysymToKeycode(display, 0xff7f);
    Native.XTestFakeKeyEvent(display, num, 1, 0);
    Native.XTestFakeKeyEvent(display, num, 0, 0);
    Native.XTestFakeKeyEvent(display, f8, 1, 0);
    Native.XTestFakeKeyEvent(display, f8, 0, 0);
    Native.XSync(display, 0);
    await Task.Delay(100);
    Assert(events.Count(action => action == HotkeyAction.PauseResume) == 4, "Caps Lock plus Num Lock does not block hotkeys");

    Native.XTestFakeKeyEvent(display, f8, 1, 0);
    Native.XTestFakeKeyEvent(display, f8, 0, 0);
    Native.XTestFakeKeyEvent(display, f8, 1, 5);
    Native.XTestFakeKeyEvent(display, f8, 0, 0);
    Native.XSync(display, 0);
    await Task.Delay(100);
    Assert(events.Count(action => action == HotkeyAction.PauseResume) == 6, "quick real release and re-press are preserved");
    Native.XTestFakeButtonEvent(display, 1, 1, 0);
    Native.XTestFakeKeyEvent(display, f8, 1, 5);
    Native.XTestFakeKeyEvent(display, f8, 0, 0);
    Native.XTestFakeButtonEvent(display, 1, 0, 0);
    Native.XSync(display, 0);
    await Task.Delay(100);
    Assert(events.Count(action => action == HotkeyAction.PauseResume) == 7, "held mouse button does not prevent keyboard hotkey");
}
finally
{
    Native.XDestroyWindow(display, window);
    Native.XSync(display, 0);
    Assert(!desktop.ApplyOverlayWindow(window, true, true).ClickThrough.Succeeded, "destroyed window fails safely");
    Native.XCloseDisplay(display);
}
desktop.UnregisterHotkeys();
using LinuxDesktopIntegration recovered = LinuxDesktopIntegration.Create(action => action());
Assert(recovered.RegisterConfiguredHotkeys(settings).Count == 0, "all six grabs released on unregister");

display = Native.XOpenDisplay(null);
root = Native.XDefaultRootWindow(display);
window = Native.XCreateSimpleWindow(display, root, 30, 30, 100, 80, 0, 0, 0);
nuint supportedAtom = Native.XInternAtom(display, "_NET_SUPPORTED", 0);
nuint stateAtom = Native.XInternAtom(display, "_NET_WM_STATE", 0);
nuint aboveAtom = Native.XInternAtom(display, "_NET_WM_STATE_ABOVE", 0);
IntPtr atoms = Marshal.AllocHGlobal(IntPtr.Size * 2);
try
{
    Marshal.WriteIntPtr(atoms, (nint)stateAtom);
    Marshal.WriteIntPtr(atoms, IntPtr.Size, (nint)aboveAtom);
    Native.XChangeProperty(display, root, supportedAtom, 4, 32, 0, atoms, 2);
    Native.XSelectInput(display, root, (nint)((1 << 19) | (1 << 20)));
    Native.XSync(display, 0);
    using LinuxDesktopIntegration ewmh = LinuxDesktopIntegration.Create(action => action());
    Assert(ewmh.Capabilities.AlwaysOnTop.IsSupported, "EWMH capability advertised by test manager");
    Assert(ewmh.ApplyOverlayWindow(window, true, false).Topmost.Succeeded, "topmost request accepted");
    Native.XSync(display, 0);
    byte[] nativeMessage = new byte[192];
    Assert(Native.XCheckTypedEvent(display, 33, nativeMessage) != 0 && BitConverter.ToInt64(nativeMessage, 56) == 1 && (nuint)BitConverter.ToInt64(nativeMessage, 64) == aboveAtom, "EWMH add-above message sent to manager");
    Assert(ewmh.ApplyOverlayWindow(window, false, false).Topmost.Succeeded, "topmost clear request accepted");
    Native.XSync(display, 0);
    Assert(Native.XCheckTypedEvent(display, 33, nativeMessage) != 0 && BitConverter.ToInt64(nativeMessage, 56) == 0, "EWMH remove-above message sent to manager");
}
finally
{
    Marshal.FreeHGlobal(atoms);
    Native.XDestroyWindow(display, window);
    Native.XCloseDisplay(display);
}

static class Native
{
    [DllImport("libX11.so.6")] internal static extern IntPtr XOpenDisplay(string? display);
    [DllImport("libX11.so.6")] internal static extern nuint XDefaultRootWindow(IntPtr display);
    [DllImport("libX11.so.6")] internal static extern nuint XCreateSimpleWindow(IntPtr display, nuint parent, int x, int y, uint width, uint height, uint border, nuint borderPixel, nuint backgroundPixel);
    [DllImport("libX11.so.6")] internal static extern int XMapWindow(IntPtr display, nuint window);
    [DllImport("libX11.so.6")] internal static extern int XResizeWindow(IntPtr display, nuint window, uint width, uint height);
    [DllImport("libX11.so.6")] internal static extern int XDestroyWindow(IntPtr display, nuint window);
    [DllImport("libX11.so.6")] internal static extern int XCloseDisplay(IntPtr display);
    [DllImport("libX11.so.6")] internal static extern int XSync(IntPtr display, int discard);
    [DllImport("libX11.so.6")] internal static extern int XFlush(IntPtr display);
    [DllImport("libX11.so.6")] internal static extern int XFree(IntPtr data);
    [DllImport("libX11.so.6")] internal static extern nuint XInternAtom(IntPtr display, string name, int onlyIfExists);
    [DllImport("libX11.so.6")] internal static extern int XChangeProperty(IntPtr display, nuint window, nuint property, nuint type, int format, int mode, IntPtr data, int count);
    [DllImport("libX11.so.6")] internal static extern int XSelectInput(IntPtr display, nuint window, nint mask);
    [DllImport("libX11.so.6")] internal static extern int XCheckTypedEvent(IntPtr display, int type, [Out] byte[] message);
    [DllImport("libX11.so.6")] internal static extern byte XKeysymToKeycode(IntPtr display, nuint symbol);
    [DllImport("libXext.so.6")] internal static extern IntPtr XShapeGetRectangles(IntPtr display, nuint window, int kind, out int count, out int ordering);
    [DllImport("libXtst.so.6")] internal static extern int XTestFakeKeyEvent(IntPtr display, uint keyCode, int pressed, nuint delay);
    [DllImport("libXtst.so.6")] internal static extern int XTestFakeButtonEvent(IntPtr display, uint button, int pressed, nuint delay);
}
