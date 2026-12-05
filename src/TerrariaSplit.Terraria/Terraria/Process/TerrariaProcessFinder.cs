using System.ComponentModel;
using System.Diagnostics;

namespace TerrariaSplit.Terraria.Processes;

internal static class TerrariaProcessFinder
{
    public static Process? FindCurrent() => FindCurrent(out _);

    public static Process? FindCurrent(out TerrariaGameSession? session)
    {
        session = TerrariaSessionManager.Shared.GetCurrent();
        if (session is null) return null;
        try { return session.OpenProcess(); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException or OperationCanceledException)
        {
            TerrariaSessionManager.Shared.Invalidate(session.Identity);
            AppLog.ForSource().LogDebug(ex, "The selected Terraria session ended before it could be opened.");
            return null;
        }
    }
}
