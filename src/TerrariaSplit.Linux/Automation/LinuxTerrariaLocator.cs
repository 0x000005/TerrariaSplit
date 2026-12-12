using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;
using TerrariaSplit.Linux.Observation;

namespace TerrariaSplit.Linux.Automation;

public sealed record LinuxTerrariaInstallation(
    string Directory,
    string? GamePath,
    string? ServerPath,
    string? Version);

public sealed record LinuxTerrariaDiscovery(
    string SaveRoot,
    IReadOnlyList<LinuxTerrariaInstallation> Installations,
    IReadOnlyList<string> SaveRoots,
    IReadOnlyList<string> Diagnostics)
{
    public LinuxTerrariaInstallation? PreferredInstallation =>
        Installations.FirstOrDefault(static item => item.ServerPath is not null) ?? Installations.FirstOrDefault();
}

public static class LinuxTerrariaLocator
{
    private static readonly string[] GameNames = ["Terraria.bin.x86_64", "Terraria"];
    private static readonly string[] ServerNames = ["TerrariaServer.bin.x86_64", "TerrariaServer"];
    private static readonly Regex VdfPair = new(
        "\"(?<key>(?:\\\\.|[^\"\\\\])*)\"\\s*\"(?<value>(?:\\\\.|[^\"\\\\])*)\"",
        RegexOptions.CultureInvariant);

    public static LinuxTerrariaDiscovery Discover(
        string? gameDirectory = null,
        string? saveRoot = null,
        string? homeDirectory = null)
    {
        string home = Path.GetFullPath(homeDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        var directories = new HashSet<string>(StringComparer.Ordinal);
        var libraries = new HashSet<string>(StringComparer.Ordinal);
        var diagnostics = new List<string>();
        var runningSaveRoots = new List<string>();
        AddDirectory(directories, gameDirectory);
        if (OperatingSystem.IsLinux())
            FindRunningDirectories(directories, runningSaveRoots, diagnostics);

        string[] steamRoots =
        [
            Path.Combine(home, ".steam", "steam"),
            Path.Combine(home, ".steam", "root"),
            Path.Combine(home, ".local", "share", "Steam"),
            Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam")
        ];
        foreach (string steamRoot in steamRoots)
        {
            if (!System.IO.Directory.Exists(steamRoot)) continue;
            libraries.Add(steamRoot);
            string libraryFile = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
            try
            {
                if (!File.Exists(libraryFile)) continue;
                foreach ((string key, string value) in ReadVdfPairs(libraryFile))
                {
                    if (key == "path" || int.TryParse(key, out _) && Path.IsPathRooted(value))
                        AddDirectory(libraries, value);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                diagnostics.Add($"Could not read Steam libraries: {libraryFile}: {exception.Message}");
            }
        }

        foreach (string library in libraries)
        {
            string steamApps = Path.Combine(library, "steamapps");
            string manifest = Path.Combine(steamApps, "appmanifest_105600.acf");
            try
            {
                string? installName = File.Exists(manifest)
                    ? ReadVdfPairs(manifest).FirstOrDefault(static pair => pair.Key == "installdir").Value
                    : null;
                // The manifest value is a directory name, not an arbitrary path.
                if (!string.IsNullOrWhiteSpace(installName) && Path.GetFileName(installName) == installName)
                    AddDirectory(directories, Path.Combine(steamApps, "common", installName));
                AddDirectory(directories, Path.Combine(steamApps, "common", "Terraria"));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                diagnostics.Add($"Could not read Terraria Steam manifest: {manifest}: {exception.Message}");
            }
        }

        var installations = directories.Select(CreateInstallation).Where(static item => item is not null)
            .Select(static item => item!).ToArray();
        if (installations.Length == 0)
            diagnostics.Add("No native Linux Terraria installation was found. Select the game or official server directory.");

        string[] defaults = DefaultSaveRoots(homeDirectory);
        var saveRoots = new List<string>();
        if (!string.IsNullOrWhiteSpace(saveRoot)) saveRoots.Add(Path.GetFullPath(saveRoot));
        saveRoots.AddRange(runningSaveRoots);
        saveRoots.AddRange(defaults);
        string[] distinctSaveRoots = saveRoots.Distinct(StringComparer.Ordinal).ToArray();
        string selectedRoot = !string.IsNullOrWhiteSpace(saveRoot) ? Path.GetFullPath(saveRoot)
            : runningSaveRoots.FirstOrDefault() ?? distinctSaveRoots.FirstOrDefault(Directory.Exists) ?? defaults[0];
        return new(selectedRoot, installations, distinctSaveRoots, diagnostics);
    }

    internal static string[] DefaultSaveRoots(string? homeDirectory = null)
    {
        string home = Path.GetFullPath(homeDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        string? dataHome = homeDirectory is null ? Environment.GetEnvironmentVariable("XDG_DATA_HOME") : null;
        if (string.IsNullOrWhiteSpace(dataHome) || !Path.IsPathFullyQualified(dataHome))
            dataHome = Path.Combine(home, ".local", "share");
        return
        [
            Path.Combine(dataHome, "Terraria"),
            Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Terraria")
        ];
    }

    public static string? ReadServerVersion(string serverPath)
    {
        string? directory = Path.GetDirectoryName(Path.GetFullPath(serverPath));
        if (directory is null) return null;
        foreach (string name in new[] { "TerrariaServer.exe", "Terraria.exe" })
        {
            string assemblyPath = Path.Combine(directory, name);
            if (!File.Exists(assemblyPath)) continue;
            try { return AssemblyName.GetAssemblyName(assemblyPath).Version?.ToString(); }
            catch (Exception exception) when (exception is IOException or BadImageFormatException or UnauthorizedAccessException) { }
        }
        return null;
    }

    private static LinuxTerrariaInstallation? CreateInstallation(string directory)
    {
        string? game = GameNames.Select(name => Path.Combine(directory, name)).FirstOrDefault(File.Exists);
        string? server = ServerNames.Select(name => Path.Combine(directory, name)).FirstOrDefault(File.Exists);
        return game is null && server is null ? null : new(directory, game, server, ReadServerVersion(server ?? game!));
    }

    private static void AddDirectory(HashSet<string> directories, string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !Path.IsPathRooted(value)) return;
        directories.Add(Path.GetFullPath(value));
    }

    private static IEnumerable<KeyValuePair<string, string>> ReadVdfPairs(string path)
    {
        foreach (Match match in VdfPair.Matches(File.ReadAllText(path)))
            yield return new(Unescape(match.Groups["key"].Value), Unescape(match.Groups["value"].Value));
    }

    private static string Unescape(string value) => value.Replace("\\\"", "\"").Replace("\\\\", "\\");

    internal static bool IsNativeClientProcess(Process process)
    {
        string name = process.ProcessName;
        if (name is "mono" or "mono-sgen" or "mono-boehm")
            return LinuxTerrariaProcessDiscovery.TryInspect(process.Id) is not null;
        if (!name.StartsWith("Terraria", StringComparison.Ordinal)) return false;
        // Process names can be truncated by Linux. Identify the executable itself,
        // not a prefix shared by TerrariaSplit.Desktop or TerrariaServer.
        string? executableName = Path.GetFileName(process.MainModule?.FileName);
        return executableName is "Terraria.bin.x86_64" or "Terraria.bin.x86" or "Terraria";
    }

    private static void FindRunningDirectories(HashSet<string> directories, List<string> saveRoots, List<string> diagnostics)
    {
        // Read only our own user's native Terraria processes. Steam Cloud's remote saves
        // and Proton's Windows prefix deliberately do not become native save targets.
        foreach (Process process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (!IsNativeClientProcess(process)) continue;
                    string? executable = process.MainModule?.FileName;
                    if (executable is null || executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                    string? gamePath = Path.GetFileName(executable) is "mono" or "mono-sgen" or "mono-boehm"
                        ? LinuxTerrariaProcessDiscovery.TryInspect(process.Id)?.ManagedAssemblyPath
                        : executable;
                    AddDirectory(directories, Path.GetDirectoryName(gamePath));
                    string[] arguments = File.ReadAllText($"/proc/{process.Id}/cmdline").Split('\0', StringSplitOptions.RemoveEmptyEntries);
                    for (int index = 0; index + 1 < arguments.Length; index++)
                    {
                        if (arguments[index].Equals("-savedirectory", StringComparison.OrdinalIgnoreCase) && Path.IsPathRooted(arguments[index + 1]))
                            saveRoots.Add(Path.GetFullPath(arguments[index + 1]));
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    diagnostics.Add($"Could not inspect a running Terraria process: {exception.Message}");
                }
            }
        }
    }
}
