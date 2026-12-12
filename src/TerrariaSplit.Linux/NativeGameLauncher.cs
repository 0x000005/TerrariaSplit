using System.Diagnostics;
using TerrariaSplit.Compatibility;
using TerrariaSplit.Linux.Automation;
using TerrariaSplit.Linux.Observation;

namespace TerrariaSplit.Linux;

/// <summary>
/// Start the user's native Steam installation as a child of the timer. This
/// preserves the normal parent/child access policy on restricted desktops.
/// Releasing the Process handle never ends the game.
/// </summary>
public static class NativeGameLauncher
{
    public static Process Start()
    {
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("The native Terraria launcher requires Linux.");
        if (LinuxTerrariaProcessDiscovery.Discover().Count > 0)
            throw new InvalidOperationException("Terraria is already running.");
        var game = LinuxTerrariaLocator.Discover().Installations.FirstOrDefault(installation =>
            installation.GamePath is not null && Path.GetFileName(installation.GamePath) == "Terraria.bin.x86_64" &&
            File.Exists(Path.Combine(installation.Directory, "Terraria.exe")));
        if (game is null)
            throw new FileNotFoundException("The native Linux Steam installation of Terraria was not found.");
        if (!LinuxGameSupport.CanAttempt(TerrariaFeature.GameStateDetection, System.Reflection.AssemblyName.GetAssemblyName(
                Path.Combine(game.Directory, "Terraria.exe")).Version?.ToString()))
            throw new NotSupportedException($"Native Linux game integration requires Terraria {LinuxGameSupport.Family}.");

        return Process.Start(CreateStartInfo(game.GamePath!, game.Directory)) ??
            throw new InvalidOperationException("Could not start native Terraria.");
    }

    internal static ProcessStartInfo CreateStartInfo(string executable, string directory)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory,
            UseShellExecute = false
        };
        start.Environment["MONO_IOMAP"] = "all";
        start.Environment["SteamAppId"] = "105600";
        start.Environment["SteamGameId"] = "105600";
        // Keep the game on the same XWayland input surface as Avalonia. This
        // affects only this child process; honor explicit SDL backend choices.
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) &&
            (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) ||
             Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") == "wayland") &&
            !start.Environment.ContainsKey("SDL_VIDEO_DRIVER") && !start.Environment.ContainsKey("SDL_VIDEODRIVER"))
        {
            start.Environment["SDL_VIDEO_DRIVER"] = "x11";
            start.Environment["SDL_VIDEODRIVER"] = "x11";
        }
        // Keep the game's native dependencies local to the child process.
        var libraries = Path.Combine(directory, "lib64");
        if (Directory.Exists(libraries))
        {
            start.Environment.TryGetValue("LD_LIBRARY_PATH", out var existing);
            start.Environment["LD_LIBRARY_PATH"] = string.IsNullOrEmpty(existing) ? libraries : libraries + ":" + existing;
        }
        return start;
    }
}
