using System.Diagnostics;
using System.Drawing;
using TerrariaSplit.Linux.Observation;

namespace TerrariaSplit.Linux.Foreground;

public static class LinuxForegroundWindowActivation
{
    public static bool TryGetGameClientBounds(LinuxTerrariaProcessInfo process, out Rectangle bounds, out string diagnostic)
    {
        bounds = default;
        try
        {
            RequireCurrent(process);
            using var connection = new X11InputConnection();
            LinuxForegroundWindow window = connection.FindProcessWindow(process.ProcessId);
            RequireCurrent(process);
            bounds = new Rectangle(window.ClientOrigin, window.ClientSize);
            diagnostic = "Verified native X11 game client bounds in physical screen pixels.";
            return true;
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or PlatformNotSupportedException or DllNotFoundException or EntryPointNotFoundException)
        {
            diagnostic = exception.Message;
            return false;
        }
    }

    internal static async Task ActivateAsync(LinuxTerrariaProcessInfo process, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        RequireCurrent(process);
        using var connection = new X11InputConnection();
        try { _ = connection.ReadFocusedWindow(process.ProcessId); return; }
        catch (InvalidOperationException) { }
        LinuxForegroundWindow target = connection.FindProcessWindow(process.ProcessId);
        RequireCurrent(process);
        connection.RequestActivation(target);
        var clock = Stopwatch.StartNew();
        string diagnostic = "The game has not received X11 focus.";
        while (clock.Elapsed < TimeSpan.FromSeconds(2))
        {
            token.ThrowIfCancellationRequested();
            RequireCurrent(process);
            try
            {
                LinuxForegroundWindow focused = connection.ReadFocusedWindow(process.ProcessId);
                if (focused.WindowId != target.WindowId) throw new IOException("A different game window received focus during activation.");
                return;
            }
            catch (InvalidOperationException exception) { diagnostic = exception.Message; }
            await Task.Delay(100, token).ConfigureAwait(false);
        }
        throw new InvalidOperationException("The native Terraria window did not activate within two seconds. " + diagnostic);
    }

    private static void RequireCurrent(LinuxTerrariaProcessInfo process)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Native game window activation requires Linux X11.");
        ArgumentNullException.ThrowIfNull(process);
        if (!LinuxTerrariaProcessDiscovery.IsCurrent(process)) throw new InvalidOperationException("The bound native Terraria process ended or changed identity.");
    }
}
