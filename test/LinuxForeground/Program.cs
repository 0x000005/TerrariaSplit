using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using TerrariaSplit.Configuration;
using TerrariaSplit.Linux.Automation;
using TerrariaSplit.Linux.Desktop;
using TerrariaSplit.Linux.Foreground;
using TerrariaSplit.Linux.Observation;

if (args is ["--probe-game-motion", string motionPid] && int.TryParse(motionPid, out int gamePid))
{
    if (Environment.GetEnvironmentVariable("TERRARIA_SPLIT_TEST_SUITE") != "Native")
        throw new InvalidOperationException("The live motion check requires the Native test suite.");
    GameMotionProbe.Run(gamePid);
    return;
}

if (args is ["--inspect-window", string processId] && int.TryParse(processId, out int pid))
{
    var client = LinuxTerrariaProcessDiscovery.TryInspect(pid) ??
        throw new InvalidOperationException("The supplied PID is not a live native Terraria client.");
    if (!LinuxForegroundWindowActivation.TryGetGameClientBounds(client, out var bounds, out string diagnostic))
        throw new InvalidOperationException(diagnostic);
    Console.WriteLine($"PASS: read-only window discovery: pid={pid}, bounds={bounds}. {diagnostic}");
    return;
}

if (args is ["--verify-wslg-owner"])
{
    if (!File.Exists("/mnt/wslg/versions.txt")) throw new InvalidOperationException("Requires WSLg.");
    using var fixture = new FixtureWindow(0, 0, Environment.ProcessId, map: false);
    using var x11 = new X11InputConnection();
    x11.RequireOwner(fixture.Window, Environment.ProcessId);
    x11.RequireOwner(fixture.Window, Environment.ProcessId);
    using var mismatch = new X11InputConnection();
    bool rejected = false;
    try { mismatch.RequireOwner(fixture.Window, Environment.ProcessId + 1); }
    catch (InvalidOperationException) { rejected = true; }
    Assert(rejected, "unmapped WSLg resource accepts the real process and rejects a different PID");
    return;
}

if (args.Length > 0 && args[0] == "--logic")
{
    ForegroundLogicChecks.Run();
    return;
}

if (args.Length > 0 && args[0] == "--spoof")
{
    using var spoof = new FixtureWindow(60, 70, int.Parse(args[1]));
    spoof.Focus();
    Console.WriteLine(spoof.Window);
    Console.Out.Flush();
    Console.ReadLine();
    return;
}

string? displayName = Environment.GetEnvironmentVariable("DISPLAY");
if (Environment.GetEnvironmentVariable("TERRARIA_SPLIT_ISOLATED_X11") != "1" ||
    displayName is null || !displayName.StartsWith(':') || !int.TryParse(displayName.AsSpan(1), out int displayNumber) || displayNumber < 148)
    throw new InvalidOperationException("Run this smoke only on its isolated Xvfb display.");
Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", null);
Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", "x11");
if (args is ["--wide-desktop"])
{
    using var gameWindow = new FixtureWindow(2996, 834, Environment.ProcessId, 800, 624);
    gameWindow.Focus();
    using var input = new X11ForegroundInput(Environment.ProcessId, () => true);
    Assert(input.TryGetForeground(out var window, out var error) && window!.ScreenSize == new Size(5280, 2160),
        "wide desktop matches the combined 1440 + 3840 layout: " + error);
    foreach (var point in new[] { new Point(674, 369), new Point(400, 312), new Point(1, 1), new Point(798, 622) })
    {
        await input.PositionMenuPointerAsync(point, new Size(800, 624), "WideDesktop", default);
        Assert(gameWindow.QueryPointer() == point, $"verified window-relative position {point} on the second display area");
    }
    return;
}
// Exercise only the private display's clipboard, including restoration and a newer owner.
Type clipboardType = typeof(X11ForegroundInput).Assembly.GetType("TerrariaSplit.Linux.Foreground.X11ClipboardTextScope", true)!;
IDisposable Clipboard(string value) => (IDisposable)Activator.CreateInstance(clipboardType, value)!;
string? PreviousClipboard(IDisposable scope) => (string?)clipboardType.GetField("previousText", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(scope);
using (IDisposable firstClipboard = Clipboard("原来的文本"))
{
    using (IDisposable temporaryClipboard = Clipboard("temporary text"))
        Assert(PreviousClipboard(temporaryClipboard) == "原来的文本", "UTF-8 clipboard backup reads exact original text");
    using (IDisposable restoredClipboard = Clipboard("new user copy"))
    {
        Assert(PreviousClipboard(restoredClipboard) == "原来的文本", "temporary clipboard scope restores original UTF-8 text");
        firstClipboard.Dispose();
        using IDisposable observerClipboard = Clipboard("observer");
        Assert(PreviousClipboard(observerClipboard) == "new user copy", "disposing a superseded owner preserves newer copied text");
    }
}
using var target = new FixtureWindow(20, 30, Environment.ProcessId);
target.Focus();
bool identityValid = true;
X11ForegroundInput Create(int? pid = null) => new(pid ?? Environment.ProcessId, () => identityValid);

await MenuObservationChecks.RunAsync(target, Assert);

using (var blocker = new FixtureWindow(500, 30, Environment.ProcessId))
{
    var desired = new Point(40, 50);
    var viewport = new Size(320, 220);
    target.Drain();
    using (var delayed = Create())
    {
        blocker.ConfinePointer();
        var pending = delayed.PositionMenuPointerAsync(desired, viewport, "SinglePlayer", default);
        Assert(!pending.IsCompleted, "missed movement waits without a button press");
        blocker.ReleasePointer();
        await pending;
        Assert(target.DrainCount(4) == 0 && blocker.DrainCount(4) == 0, "retry never sends a mouse press");
        Assert(delayed.TrySetLeftMouse(true, out _) && delayed.TrySetLeftMouse(false, out _) &&
            target.DrainCount(4) == 1 && target.DrainCount(5) == 1, "verified retry permits exactly one click");
    }
    using (var blocked = Create())
    {
        Assert(blocked.TryPositionClient(desired, viewport, out _), "previous pointer position confirmed");
        blocker.ConfinePointer();
        try
        {
            await blocked.PositionMenuPointerAsync(desired, viewport, "SinglePlayer", default);
            throw new InvalidOperationException("Expected pointer placement to fail.");
        }
        catch (InvalidOperationException ex) when (ex.Data["AutomationStage"] is string stage)
        {
            Assert(stage.Contains("SinglePlayer") && ex.Message.Contains("attempt 3") &&
                ex.Message.Contains("expected screen=") && ex.Message.Contains("actual="), "bounded placement failure reports target and coordinates");
        }
        finally { blocker.ReleasePointer(); }
        Assert(!blocked.TrySetLeftMouse(true, out _) && target.DrainCount(4) == 0 && blocker.DrainCount(4) == 0,
            "a failed move disarms a previous click target");
    }
    using (var drift = Create())
    {
        Assert(drift.TryPositionClient(desired, viewport, out _), "bound before manual pointer drift");
        blocker.ConfinePointer();
        blocker.ReleasePointer();
        Assert(!drift.TrySetLeftMouse(true, out _) && target.DrainCount(4) == 0 && blocker.DrainCount(4) == 0,
            "drift after placement is not retried at button-down");
    }
}

using (X11ForegroundInput input = Create())
{
    Assert(input.TryGetForeground(out LinuxForegroundWindow? window, out string detail), "real focused fixture accepted: " + detail);
    Assert(window!.WindowId == target.Window && window.ClientOrigin == new Point(20, 30) && window.ClientSize == new Size(320, 220), "server-reported XID/client origin/size");
    Assert(window.ScreenSize == new Size(1024, 768), "server-reported current screen");
    Assert(input.TryPositionClient(new Point(40, 50), window.ClientSize, out detail), "verified client-to-screen motion: " + detail);
    Assert(input.TrySetLeftMouse(true, out detail), "system mouse press");
    await Task.Delay(30);
    Assert(input.TrySetLeftMouse(false, out detail), "system mouse release");
    Assert(target.DrainCount(4) == 1 && target.DrainCount(5) == 1, "fixture received exactly one real button press/release");
    target.Drain();
    Assert(input.TryScroll(1, out detail), "verified save-list wheel step: " + detail);
    Assert(target.DrainCount(4) == 1 && target.DrainCount(5) == 1, "wheel step sends one balanced press/release");
    await input.TypeTextAsync("aA1.");
    Assert(target.DrainText() == "aA1.", "fixture received exact lowercase/uppercase/digit/punctuation text");
    string longText = string.Concat(Enumerable.Repeat("Abcd 01|", 80));
    await input.TypeTextAsync(longText);
    Assert(target.DrainText() == longText, "640-character X11 input retains case, separators and every character");
    Assert(!input.HasUnreleasedInput, "all typed input released");
    using var canceled = new CancellationTokenSource();
    canceled.Cancel();
    bool observedCancel = false;
    try { await input.TypeTextAsync("a", canceled.Token); }
    catch (OperationCanceledException) { observedCancel = true; }
    Assert(observedCancel && target.DrainCount(2) == 0 && !input.HasUnreleasedInput, "pre-cancelled typing emits no input");
    using var midCancel = new CancellationTokenSource();
    int checks = 0;
    using var typing = new X11ForegroundInput(Environment.ProcessId, () =>
    {
        // Cancel after the shifted character starts, without calling another X client under the server grab.
        if (++checks == 3) midCancel.Cancel();
        return true;
    });
    observedCancel = false;
    try { await typing.TypeTextAsync("AAAAAAAA", midCancel.Token); }
    catch (OperationCanceledException) { observedCancel = true; }
    Assert(observedCancel && !typing.HasUnreleasedInput, "mid-press cancellation releases owned input");
    target.Drain();
}
using (var desktop = LinuxDesktopIntegration.Create(action => action()))
{
    var settings = AppSettingsDefaults.Create();
    settings.Hotkeys.CreateWorldKey = "F7";
    var pressed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    desktop.HotkeyPressed += _ => pressed.TrySetResult();
    Assert(desktop.RegisterConfiguredHotkeys(settings).Count == 0, "registered real F7 passive grab");
    target.Drain();
    target.SetF7(true);
    bool held = true;
    try
    {
        await pressed.Task.WaitAsync(TimeSpan.FromSeconds(2));
        using var menu = Create();
        Assert(menu.TryGetForeground(out _, out var error), "bound during F7: " + error);
        target.SetF7(false);
        held = false;
        Assert(menu.TryGetForeground(out _, out error), "same target remains focused after F7 release: " + error);
        Assert(menu.TryPositionClient(new Point(40, 50), new Size(320, 220), out error) &&
            menu.TrySetLeftMouse(true, out error) && menu.TrySetLeftMouse(false, out error) &&
            target.DrainCount(4) == 1 && target.DrainCount(5) == 1, "first menu click after hotkey release: " + error);

        using var other = new FixtureWindow(500, 30, Environment.ProcessId);
        target.SetF7(true);
        held = true;
        using var switched = Create();
        Assert(switched.IsForeground, "bound before focus changes during the grab");
        other.Focus();
        target.Focus();
        target.SetF7(false);
        held = false;
        Assert(!switched.TryGetForeground(out _, out error), "real away-and-back during F7 remains blocked: " + error);
    }
    finally { if (held) target.SetF7(false); }
    target.Drain();
}
using (X11ForegroundInput invalidSize = Create())
{
    Assert(!invalidSize.TryPositionClient(new Point(10, 10), new Size(640, 480), out _), "unverified viewport scaling rejected");
    Assert(target.DrainCount(4) == 0 && target.DrainCount(2) == 0, "geometry rejection emits no clicks or keys");
}
using (X11ForegroundInput wrongPid = Create(Environment.ProcessId + 100000))
    Assert(!wrongPid.TryGetForeground(out _, out _), "different requested PID rejected");
using (X11ForegroundInput identity = Create())
{
    Assert(identity.IsForeground, "identity-bound session initially valid");
    identityValid = false;
    Assert(!identity.TrySetKey((uint)'a', true, out _), "changed process-start identity rejects input");
    identityValid = true;
}
using (X11ForegroundInput focus = Create())
using (var other = new FixtureWindow(500, 30, Environment.ProcessId))
{
    Assert(focus.IsForeground, "focus session bound to exact window");
    other.Focus();
    Assert(!focus.TrySetKey((uint)'a', true, out _), "same-PID different focused window stops input");
    Assert(other.DrainCount(2) == 0, "unknown window receives no key");
    target.Focus();
    Assert(!focus.TrySetKey((uint)'a', true, out _), "focus restoration does not silently restart a stopped session");
}
target.Focus();
using (X11ForegroundInput transientFocus = Create())
using (var other = new FixtureWindow(500, 30, Environment.ProcessId))
{
    Assert(transientFocus.IsForeground, "transient-focus session bound");
    other.Focus();
    target.Focus();
    Assert(!transientFocus.TrySetKey((uint)'a', true, out _), "brief away-and-back focus switch is recorded, not missed between polls");
}
target.Focus();
using (X11ForegroundInput ownedRelease = Create())
using (var other = new FixtureWindow(500, 30, Environment.ProcessId))
{
    Assert(ownedRelease.TryPositionClient(new Point(40, 50), new Size(320, 220), out _) &&
        ownedRelease.TrySetLeftMouse(true, out _) && ownedRelease.TrySetKey(0xFFE3, true, out _) &&
        ownedRelease.TrySetKey((uint)'a', true, out _), "session owns a mouse press and a chord");
    other.Focus();
    Assert(!ownedRelease.IsForeground && !ownedRelease.HasUnreleasedInput,
        "focus loss immediately releases all session-owned input");
    Assert(!ownedRelease.TrySetKey((uint)'b', true, out _) && !ownedRelease.TrySetLeftMouse(true, out _) &&
        other.DrainCount(2) == 0 && other.DrainCount(4) == 0, "unknown window receives no new presses");
    target.Focus();
    Assert(!ownedRelease.IsForeground && ownedRelease.TryReleaseOwnedInput(out _), "cleanup is idempotent and cannot restart input");
    using var next = Create();
    Assert(next.TryPositionClient(new Point(40, 50), new Size(320, 220), out _) &&
        next.TrySetLeftMouse(true, out _) && next.TrySetLeftMouse(false, out _) &&
        next.TrySetKey((uint)'a', true, out _) && next.TrySetKey((uint)'a', false, out _),
        "the X server has no residual mouse button, control modifier or letter key");
}
target.Focus();
using (X11ForegroundInput obscured = Create())
using (var overlay = new FixtureWindow(40, 40, Environment.ProcessId))
{
    target.Focus();
    overlay.Drain();
    Assert(!obscured.TryPositionClient(new Point(50, 50), new Size(320, 220), out _), "occluded point rejected before pointer motion");
    Assert(overlay.DrainCount(6) == 0 && overlay.DrainCount(4) == 0, "occluding unknown window receives no motion or click");
}
target.Focus();
using (X11ForegroundInput spoofGuard = Create())
{
    var start = new ProcessStartInfo(Environment.ProcessPath!) { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false };
    start.ArgumentList.Add("--spoof");
    start.ArgumentList.Add(Environment.ProcessId.ToString());
    using Process spoof = Process.Start(start)!;
    try
    {
        Assert(await spoof.StandardOutput.ReadLineAsync() is not null, "separate-client PID-spoof fixture started");
        Assert(!spoofGuard.TryGetForeground(out _, out string detail), "X-Resource rejects spoofed _NET_WM_PID: " + detail);
    }
    finally
    {
        await spoof.StandardInput.WriteLineAsync("exit");
        await spoof.WaitForExitAsync();
    }
}
target.Focus();
using (X11ForegroundInput unsupportedText = Create())
{
    target.Drain();
    bool rejected = false;
    try { await unsupportedText.TypeTextAsync("a中"); }
    catch (InvalidOperationException) { rejected = true; }
    Assert(rejected && target.DrainCount(2) == 0, "unmapped text rejected before partial typing or keymap mutation");
}
Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", "wayland");
Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", "wayland-fixture");
using (X11ForegroundInput xwayland = Create())
    Assert(xwayland.TryGetForeground(out _, out _), "Wayland environment does not reject an independently attested X11 target");
Environment.SetEnvironmentVariable("WAYLAND_DISPLAY", null);
Environment.SetEnvironmentVariable("XDG_SESSION_TYPE", "x11");

// Only active, eligible resource filters require a native filter implementation.
var fakeProcess = new LinuxTerrariaProcessInfo(Environment.ProcessId, 0, null, "fixture", "fixture", "1.4.6.2", "x64", true, "Mono");
var invalidTemplate = new AutoCreateWorldSettings { PlayerTemplateCode = "hijijij" };
var validation = new LinuxForegroundWorldCreator();
var blockedCreation = await validation.CreateAsync(fakeProcess, invalidTemplate, false,
    beforeCreateAtMainMenu: _ => throw new Exception("Invalid template reached cleanup."));
var blockedPool = await validation.PrepareInstalledWorldAsync(fakeProcess, invalidTemplate,
    _ => throw new Exception("Invalid template reached world installation."), false);
Assert(!blockedCreation.Succeeded && !blockedPool.Succeeded && blockedCreation.Diagnostic.StartsWith("Invalid player appearance code.") &&
    blockedPool.Diagnostic == blockedCreation.Diagnostic, "template validation precedes both save preparation and pool installation");
AutoCreateWorldSettings filtered = new() { EnableSeedFiltering = true, EnablePyramidFilter = true, WorldSize = AutoCreateWorldSize.Small, WorldEvil = AutoCreateWorldEvil.Crimson };
LinuxForegroundWorldCreationResult unavailable = await new LinuxForegroundWorldCreator().CreateAsync(fakeProcess, filtered, false);
Assert(!unavailable.Succeeded && unavailable.Diagnostic.Contains("filter is unavailable"), "active filters cannot skip missing native filter");
var rejectingFilter = new RejectingFilter();
LinuxForegroundWorldCreationResult rejectedCandidate = await new LinuxForegroundWorldCreator(rejectingFilter).CreateAsync(fakeProcess, filtered, false);
Assert(!rejectedCandidate.Succeeded && rejectingFilter.Calls == 0,
    "filter is not invoked with an invented seed before actual menu observation");
filtered.FixedSeed = "123";
rejectingFilter = new RejectingFilter();
LinuxForegroundWorldCreationResult unsupportedFilter = await new LinuxForegroundWorldCreator(rejectingFilter).CreateAsync(fakeProcess, filtered, false);
Assert(!unsupportedFilter.Succeeded && rejectingFilter.Calls == 0 && !unsupportedFilter.Diagnostic.Contains("outside the supported"), "fixed seeds leave dormant filter settings inactive");
filtered.FixedSeed = "";
filtered.WorldEvil = AutoCreateWorldEvil.Random;
filtered.RequireCrimsonBetweenDungeonAndSpawn = true;
LinuxForegroundWorldCreationResult randomCrimson = await new LinuxForegroundWorldCreator(rejectingFilter).CreateAsync(fakeProcess, filtered, false);
Assert(!randomCrimson.Succeeded && rejectingFilter.Calls == 0 && !randomCrimson.Diagnostic.Contains("outside the supported"),
    "Random evil retains dormant Crimson-only settings without rejecting the request");

Console.WriteLine("PASS: isolated X11 foreground smoke completed; no real desktop or game was used.");

static void Assert(bool value, string label)
{
    if (!value) throw new InvalidOperationException("FAIL: " + label);
    Console.WriteLine("PASS: " + label);
}

sealed class RejectingFilter : ILinuxWorldSeedFilter
{
    public int Calls { get; private set; }
    public bool SawUnfixedSettings { get; private set; }
    public Task<LinuxSeedFilterResult> EvaluateAsync(AutoCreateWorldSettings settings, TerrariaWorldSeedMetadata metadata, string serverVersion, CancellationToken token)
    {
        Calls++;
        SawUnfixedSettings = string.IsNullOrWhiteSpace(settings.FixedSeed) && AutoCreateAdvancedFilterEligibility.IsEligible(settings);
        return Task.FromResult(new LinuxSeedFilterResult(true, false, "fixture candidate rejected"));
    }
}

sealed class FixtureWindow : IDisposable
{
    private readonly nint display = Native.XOpenDisplay(null);
    public uint Window { get; }
    public FixtureWindow(int x, int y, int advertisedPid, uint width = 320, uint height = 220, bool map = true)
    {
        if (display == 0) throw new InvalidOperationException("No isolated fixture display.");
        Window = checked((uint)Native.XCreateSimpleWindow(display, Native.XDefaultRootWindow(display), x, y, width, height, 0, 0, 0));
        nint data = Marshal.AllocHGlobal(nint.Size);
        try
        {
            Marshal.WriteIntPtr(data, advertisedPid);
            Native.XChangeProperty(display, Window, Native.XInternAtom(display, "_NET_WM_PID", 0), 6, 32, 0, data, 1);
        }
        finally { Marshal.FreeHGlobal(data); }
        Native.XSelectInput(display, Window, (nint)((1 << 0) | (1 << 1) | (1 << 2) | (1 << 3) | (1 << 6)));
        if (map) Native.XMapWindow(display, Window);
        Native.XSync(display, 0);
    }
    public void Focus() { Native.XSetInputFocus(display, Window, 1, 0); Native.XSync(display, 0); }
    public Point QueryPointer()
    {
        if (Native.XQueryPointer(display, Window, out _, out _, out _, out _, out int x, out int y, out _) == 0)
            throw new InvalidOperationException("The test pointer is on another screen.");
        return new Point(x, y);
    }
    public void ConfinePointer()
    {
        if (Native.XGrabPointer(display, Window, 0, 0, 1, 1, Window, 0, 0) != 0)
            throw new InvalidOperationException("The fixture could not confine the test pointer.");
        Native.XSync(display, 0);
    }
    public void ReleasePointer() { Native.XUngrabPointer(display, 0); Native.XSync(display, 0); }
    public void SetF7(bool pressed)
    {
        byte key = Native.XKeysymToKeycode(display, 0xffc4);
        if (key == 0 || Native.XTestFakeKeyEvent(display, key, pressed ? 1 : 0, 0) == 0)
            throw new InvalidOperationException("Unable to send test F7.");
        Native.XSync(display, 0);
    }
    public int DrainCount(int type)
    {
        Native.XSync(display, 0);
        int count = 0;
        byte[] message = new byte[192];
        while (Native.XCheckTypedEvent(display, type, message) != 0) count++;
        return count;
    }
    public string DrainText()
    {
        Native.XSync(display, 0);
        var result = new StringBuilder();
        byte[] message = new byte[192], text = new byte[32];
        while (Native.XCheckTypedEvent(display, 2, message) != 0)
        {
            int count = Native.XLookupString(message, text, text.Length, out _, 0);
            if (count > 0) result.Append(Encoding.UTF8.GetString(text, 0, count));
        }
        return result.ToString();
    }
    public void Drain() { Native.XSync(display, 1); }
    public void Dispose() { Native.XDestroyWindow(display, Window); Native.XSync(display, 0); Native.XCloseDisplay(display); }
}

static class Native
{
    [DllImport("libX11.so.6")] internal static extern nint XOpenDisplay(string? name);
    [DllImport("libX11.so.6")] internal static extern int XGrabPointer(nint display, nuint window, int ownerEvents,
        uint eventMask, int pointerMode, int keyboardMode, nuint confine, nuint cursor, nuint time);
    [DllImport("libX11.so.6")] internal static extern int XUngrabPointer(nint display, nuint time);
    [DllImport("libX11.so.6")] internal static extern int XQueryPointer(nint display, nuint window,
        out nuint root, out nuint child, out int rootX, out int rootY, out int x, out int y, out uint mask);
    [DllImport("libX11.so.6")] internal static extern byte XKeysymToKeycode(nint display, nuint symbol);
    [DllImport("libXtst.so.6")] internal static extern int XTestFakeKeyEvent(nint display, uint keycode, int pressed, nuint delay);
    [DllImport("libX11.so.6")] internal static extern nuint XDefaultRootWindow(nint display);
    [DllImport("libX11.so.6")] internal static extern nuint XCreateSimpleWindow(nint display, nuint parent, int x, int y, uint width, uint height, uint border, nuint borderPixel, nuint backgroundPixel);
    [DllImport("libX11.so.6")] internal static extern int XChangeProperty(nint display, nuint window, nuint property, nuint type, int format, int mode, nint data, int count);
    [DllImport("libX11.so.6")] internal static extern nuint XInternAtom(nint display, string name, int onlyIfExists);
    [DllImport("libX11.so.6")] internal static extern int XSelectInput(nint display, nuint window, nint mask);
    [DllImport("libX11.so.6")] internal static extern int XMapWindow(nint display, nuint window);
    [DllImport("libX11.so.6")] internal static extern int XSetInputFocus(nint display, nuint window, int revert, nuint time);
    [DllImport("libX11.so.6")] internal static extern int XSync(nint display, int discard);
    [DllImport("libX11.so.6")] internal static extern int XCheckTypedEvent(nint display, int type, [Out] byte[] message);
    [DllImport("libX11.so.6")] internal static extern int XLookupString(byte[] message, [Out] byte[] buffer, int maximum, out nuint keysym, nint compose);
    [DllImport("libX11.so.6")] internal static extern int XDestroyWindow(nint display, nuint window);
    [DllImport("libX11.so.6")] internal static extern int XCloseDisplay(nint display);
}
