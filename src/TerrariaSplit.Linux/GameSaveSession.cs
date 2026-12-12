using System.Runtime.InteropServices;
using TerrariaSplit.Linux.Automation;
using TerrariaSplit.Linux.Foreground;
using TerrariaSplit.Linux.Observation;
using TerrariaSplit.Terraria.Automation;

namespace TerrariaSplit.Linux;

/// <summary>Bind each save operation to the actual game instance, not just to a menu flag from a previous poll.</summary>
public static class GameSaveSession
{
    public static LinuxSaveService Open(LinuxTerrariaProcessInfo client)
    {
        var observer = new LinuxMenuObserver(client);
        LinuxSaveObservation Observe()
        {
            var before = observer.Read();
            GameSavePaths paths = observer.ReadSavePaths();
            var after = observer.Read();
            return new(before is { Page: TerrariaMenuPage.Main, Ready: true } &&
                after is { Page: TerrariaMenuPage.Main, Ready: true }, paths);
        }
        return Open(client, () => LinuxTerrariaProcessDiscovery.IsCurrent(client), Observe,
            LinuxTerrariaLocator.DefaultSaveRoots(), ProbeDirectory);
    }

    public static string PrepareFolder(LinuxTerrariaProcessInfo? client, bool backup)
    {
        if (client is null)
            return GameSavePaths.PrepareFolder(LinuxTerrariaLocator.Discover().SaveRoot, backup);
        if (client.IsRaceClient)
            throw new InvalidOperationException("The private Race client does not use ordinary saves.");

        var observer = new LinuxMenuObserver(client);
        GameSavePaths paths = observer.ReadSavePaths();
        string root = ResolveLocalRoot(client, paths, LinuxTerrariaLocator.DefaultSaveRoots(), ProbeDirectory);
        if (observer.ReadSavePaths() != paths)
            throw new IOException("The bound Terraria save paths changed.");
        return GameSavePaths.PrepareFolder(root, backup);
    }

    internal static string ResolveLocalRoot(LinuxTerrariaProcessInfo client, GameSavePaths paths,
        IReadOnlyList<string> candidates, Func<string, LinuxSaveDirectoryProbe> probe)
    {
        var directory = probe(TargetPath(client.ProcessId, paths.SaveRoot)).Identity
            ?? throw new IOException("The bound Terraria save directory could not be identified.");
        return candidates.Prepend(paths.SaveRoot).Select(GameSavePaths.NormalizePath).Distinct(PathComparer)
            .FirstOrDefault(root => probe(root).Identity == directory)
            ?? throw new IOException("No local directory matches the bound Terraria save directory.");
    }

    internal static LinuxSaveService Open(LinuxTerrariaProcessInfo client, Func<bool> isCurrent,
        Func<LinuxSaveObservation> observe, IReadOnlyList<string> candidateRoots,
        Func<string, LinuxSaveDirectoryProbe> probeDirectory, Action<string>? createDirectory = null)
    {
        if (client.IsRaceClient)
            throw new InvalidOperationException("Ordinary save operations cannot target a private Race client.");
        GameSavePaths ReadCurrentPaths()
        {
            if (!isCurrent()) throw new InvalidOperationException("The bound Terraria process ended before save verification.");
            LinuxSaveObservation current = observe();
            if (!current.ReadyMainMenu)
                throw new InvalidOperationException("Open the Terraria main menu before changing saves.");
            GameSavePaths paths = current.Paths.Normalize();
            if (!isCurrent()) throw new InvalidOperationException("The bound Terraria process changed during save verification.");
            return paths;
        }

        GameSavePaths boundPaths = ReadCurrentPaths();
        LinuxSaveDirectoryProbe[] boundDirectories = ReadDirectories(boundPaths, inTargetNamespace: true);
        string saveRoot = ResolveLocalRoot(client, boundPaths, candidateRoots, probeDirectory);

        void ValidateSession()
        {
            if (ReadCurrentPaths() != boundPaths || !DirectoriesMatch(boundPaths, inTargetNamespace: true) ||
                !DirectoriesMatch(new(saveRoot, Path.Combine(saveRoot, "Players"), Path.Combine(saveRoot, "Worlds")), inTargetNamespace: false) ||
                !isCurrent())
                throw new IOException("The bound Terraria save paths or directory identities changed. Save changes were stopped.");
        }
        bool CanModify(int pid)
        {
            if (pid != client.ProcessId) return false;
            ValidateSession();
            return true;
        }
        ValidateSession();
        string[] localDirectories = [saveRoot, Path.Combine(saveRoot, "Players"), Path.Combine(saveRoot, "Worlds")];
        string[] targetDirectories = [boundPaths.SaveRoot, boundPaths.PlayerPath, boundPaths.WorldPath];
        for (int index = 1; index < boundDirectories.Length; index++)
        {
            if (!boundDirectories[index].IsMissing) continue;
            ValidateSession();
            GameSaveFiles.EnsureNoLink(localDirectories[index]);
            if (createDirectory is null) Directory.CreateDirectory(localDirectories[index]);
            else createDirectory(localDirectories[index]);
            LinuxSaveDirectoryProbe target = probeDirectory(TargetPath(client.ProcessId, targetDirectories[index]));
            LinuxSaveDirectoryProbe local = probeDirectory(localDirectories[index]);
            if (target.Identity is null || local.Identity is null || target != local)
                throw new IOException("A newly created save directory could not be verified in both filesystem views.");
            boundDirectories[index] = target;
            ValidateSession();
        }
        // Cancellation and process exit must not prevent a rollback, but replacing a local directory must.
        void ValidateRollbackRoot()
        {
            if (!DirectoriesMatch(new(saveRoot, localDirectories[1], localDirectories[2]), inTargetNamespace: false))
                throw new IOException("The local save directory changed. The backup was retained.");
        }
        return new LinuxSaveService(saveRoot, CanModify, ValidateSession, ValidateRollbackRoot);

        LinuxSaveDirectoryProbe[] ReadDirectories(GameSavePaths paths, bool inTargetNamespace)
        {
            string[] directories = [paths.SaveRoot, paths.PlayerPath, paths.WorldPath];
            return directories.Select((path, index) =>
            {
                LinuxSaveDirectoryProbe probe = probeDirectory(inTargetNamespace ? TargetPath(client.ProcessId, path) : path);
                if (probe.Identity is null && (index == 0 || !probe.IsMissing))
                    throw new IOException("A bound Terraria save directory could not be identified: " + path);
                return probe;
            }).ToArray();
        }

        bool DirectoriesMatch(GameSavePaths paths, bool inTargetNamespace)
        {
            string[] directories = [paths.SaveRoot, paths.PlayerPath, paths.WorldPath];
            for (int index = 0; index < directories.Length; index++)
            {
                string path = inTargetNamespace ? TargetPath(client.ProcessId, directories[index]) : directories[index];
                if (probeDirectory(path) != boundDirectories[index]) return false;
            }
            return true;
        }
    }

    internal static string TargetPath(int processId, string path) =>
        $"/proc/{processId}/root/" + path.TrimStart(Path.DirectorySeparatorChar);

    internal static LinuxSaveDirectoryIdentity? ReadDirectoryIdentity(string path) => ProbeDirectory(path).Identity;

    internal static LinuxSaveDirectoryProbe ProbeDirectory(string path)
    {
        if (!OperatingSystem.IsLinux()) return default;
        try
        {
            const uint requiredMask = 0x101; // STATX_TYPE | STATX_INO
            // Do not classify dangling final symlinks or access-denied paths as absent.
            if (Statx(-100, path, 0x100, requiredMask, out LinuxStatx value) != 0)
                return new(null, Marshal.GetLastPInvokeError() == 2); // ENOENT only
            if ((value.Mask & requiredMask) != requiredMask || (value.Mode & 0xF000) != 0x4000)
                return default;
            return new(new(value.DeviceMajor, value.DeviceMinor, value.Inode), false);
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return default;
        }
    }

    private static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct LinuxStatx
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(136)] public uint DeviceMajor;
        [FieldOffset(140)] public uint DeviceMinor;
    }

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int Statx(int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        int flags, uint mask, out LinuxStatx value);
}

internal readonly record struct LinuxSaveObservation(bool ReadyMainMenu, GameSavePaths Paths);
internal readonly record struct LinuxSaveDirectoryIdentity(uint DeviceMajor, uint DeviceMinor, ulong Inode);
internal readonly record struct LinuxSaveDirectoryProbe(LinuxSaveDirectoryIdentity? Identity, bool IsMissing);
