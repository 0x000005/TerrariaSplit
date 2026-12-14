using System.Diagnostics;

namespace TerrariaSplit.Client;

internal static class UserDataFolder
{
    public const string Title = "Data files";
    public const string OpenLabel = "Open data folder";
    public const string OpenFailure = "Could not open the data folder.";

    public static bool TryOpen()
    {
        try
        {
            string path = AppContextRuntimeDataPaths.Default.UserDataRoot;
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            AppLog.Failure("Settings", "settings.data-folder.open.failed", OpenFailure, ex.Message, ex);
            return false;
        }
    }
}
