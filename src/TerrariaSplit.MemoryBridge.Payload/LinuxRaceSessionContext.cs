using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

#pragma warning disable CS8625 // Shared with nullable-enabled tests; net40 uses the Try-pattern's null result.

namespace TerrariaSplit.MemoryBridge.Payload
{
    // Linux x64 only. A private save root and an exact same-UID host identity are mandatory.
    internal sealed class LinuxRaceSessionContext
    {
        private const uint FileTypeMask = 0xf000;
        private const uint DirectoryType = 0x4000;
        private const uint RegularFileType = 0x8000;
        private const uint SymbolicLinkType = 0xa000;
        private readonly uint userId;

        private LinuxRaceSessionContext(int hostId, string hostStartTime, string saveRoot, uint userId)
        {
            HostProcessId = hostId;
            HostStartTime = hostStartTime;
            SaveRoot = saveRoot;
            this.userId = userId;
        }

        internal int HostProcessId { get; private set; }
        internal string HostStartTime { get; private set; }
        internal string SaveRoot { get; private set; }
        internal string PlayerRoot { get { return Path.Combine(SaveRoot, "Players"); } }
        internal string WorldRoot { get { return Path.Combine(SaveRoot, "Worlds"); } }

        internal static bool TryCreate(int hostId, string hostStartTime, string saveRoot, out LinuxRaceSessionContext result)
        {
            result = null;
            try
            {
                ulong ticks;
                if (!IsLinuxX64Process() || !File.Exists("/proc/self/stat") ||
                    hostId <= 0 || !ulong.TryParse(hostStartTime, NumberStyles.None, CultureInfo.InvariantCulture, out ticks) ||
                    ticks == 0 || ticks.ToString(CultureInfo.InvariantCulture) != hostStartTime ||
                    string.IsNullOrWhiteSpace(saveRoot) || saveRoot[0] != '/' ||
                    saveRoot.Length <= 1 || saveRoot != Path.GetFullPath(saveRoot).TrimEnd('/')) return false;
                uint uid = GetEffectiveUserId();
                if (uid == 0) return false;
                var context = new LinuxRaceSessionContext(hostId, hostStartTime, saveRoot, uid);
                if (!context.IsHostAlive() || !context.IsPrivateDirectory(saveRoot) ||
                    !context.IsPrivateDirectory(context.PlayerRoot) || !context.IsPrivateDirectory(context.WorldRoot)) return false;
                result = context;
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                ex is ArgumentException || ex is NotSupportedException || ex is DllNotFoundException || ex is EntryPointNotFoundException)
            {
                return false;
            }
        }

        internal static bool IsLinuxX64Process()
        {
            if (IntPtr.Size != 8 || Path.DirectorySeparatorChar != '/') return false;
            try
            {
                var system = new byte[390]; // Linux utsname: six fixed 65-byte strings.
                return Uname(system) == 0 && Encoding.ASCII.GetString(system, 0, 65).TrimEnd('\0') == "Linux" &&
                    Encoding.ASCII.GetString(system, 260, 65).TrimEnd('\0') == "x86_64";
            }
            catch (DllNotFoundException) { return false; }
            catch (EntryPointNotFoundException) { return false; }
        }

        internal bool IsHostAlive()
        {
            try
            {
                string proc = "/proc/" + HostProcessId.ToString(CultureInfo.InvariantCulture);
                string stat = File.ReadAllText(proc + "/stat");
                string startTime;
                if (!TryReadStartTime(stat, out startTime) || startTime != HostStartTime) return false;
                foreach (string line in File.ReadAllLines(proc + "/status"))
                {
                    if (!line.StartsWith("Uid:", StringComparison.Ordinal)) continue;
                    string[] ids = line.Substring(4).Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    if (ids.Length != 4) return false;
                    foreach (string id in ids)
                    {
                        uint parsed;
                        if (!uint.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out parsed) || parsed != userId)
                            return false;
                    }
                    string confirmedStartTime;
                    return TryReadStartTime(File.ReadAllText(proc + "/stat"), out confirmedStartTime) &&
                        confirmedStartTime == HostStartTime;
                }
                return false;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
            {
                return false;
            }
        }

        internal static bool TryReadStartTime(string stat, out string startTime)
        {
            startTime = null;
            if (string.IsNullOrEmpty(stat)) return false;
            int close = stat.LastIndexOf(')');
            if (close < 0 || close + 2 >= stat.Length) return false;
            string[] fields = stat.Substring(close + 2).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            ulong ticks;
            if (fields.Length <= 19 || fields[0] == "Z" || fields[0] == "X" || fields[0] == "x" ||
                !ulong.TryParse(fields[19], NumberStyles.None, CultureInfo.InvariantCulture, out ticks) || ticks == 0)
                return false;
            startTime = fields[19];
            return true;
        }

        internal bool MatchesSavePaths(string saveRoot, string playerRoot, string worldRoot)
        {
            return SamePath(saveRoot, SaveRoot) && SamePath(playerRoot, PlayerRoot) && SamePath(worldRoot, WorldRoot) &&
                IsPrivateDirectory(SaveRoot) && IsPrivateDirectory(PlayerRoot) && IsPrivateDirectory(WorldRoot);
        }

        internal bool IsAllowedWorld(string path) { return IsAllowedFile(path, WorldRoot, ".wld", true); }
        internal bool IsAllowedPlayer(string path) { return IsAllowedFile(path, PlayerRoot, ".plr", true); }
        internal bool IsPlayerLocation(string path) { return IsAllowedLocation(path, PlayerRoot, ".plr"); }

        internal bool IsNewPlayerPath(string path)
        {
            if (!IsAllowedFile(path, PlayerRoot, ".plr", false)) return false;
            LinuxStat ignored;
            return LStat(path, out ignored) != 0 && Marshal.GetLastWin32Error() == 2 &&
                LStat(path + ".bak", out ignored) != 0 && Marshal.GetLastWin32Error() == 2 &&
                LStat(Path.Combine(PlayerRoot, Path.GetFileNameWithoutExtension(path)), out ignored) != 0 &&
                Marshal.GetLastWin32Error() == 2;
        }

        private bool IsAllowedFile(string path, string directory, string extension, bool requireExisting)
        {
            try
            {
                if (!IsAllowedLocation(path, directory, extension)) return false;
                LinuxStat stat;
                if (LStat(path, out stat) != 0) return !requireExisting && Marshal.GetLastWin32Error() == 2;
                return requireExisting && (stat.Mode & FileTypeMask) == RegularFileType && stat.UserId == userId && stat.LinkCount == 1;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                return false;
            }
        }

        private bool IsAllowedLocation(string path, string directory, string extension)
        {
            try
            {
                return !string.IsNullOrWhiteSpace(path) && path == Path.GetFullPath(path) &&
                    string.Equals(Path.GetDirectoryName(path), directory, StringComparison.Ordinal) &&
                    string.Equals(Path.GetExtension(path), extension, StringComparison.Ordinal) &&
                    IsPrivateDirectory(SaveRoot) && IsPrivateDirectory(directory);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                return false;
            }
        }

        private bool IsPrivateDirectory(string path)
        {
            LinuxStat stat;
            if (!HasNoSymbolicLinkComponents(path) || LStat(path, out stat) != 0) return false;
            return (stat.Mode & FileTypeMask) == DirectoryType && stat.UserId == userId && (stat.Mode & 0x1ff) == 0x1c0;
        }

        private static bool HasNoSymbolicLinkComponents(string path)
        {
            string current = string.Empty;
            foreach (string component in path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries))
            {
                current += "/" + component;
                LinuxStat stat;
                if (LStat(current, out stat) != 0 || (stat.Mode & FileTypeMask) == SymbolicLinkType) return false;
            }
            return true;
        }

        private static bool SamePath(string first, string second)
        {
            return !string.IsNullOrWhiteSpace(first) && string.Equals(first.TrimEnd('/'), second, StringComparison.Ordinal);
        }

        [StructLayout(LayoutKind.Explicit, Size = 144)]
        private struct LinuxStat
        {
            [FieldOffset(16)] internal ulong LinkCount;
            [FieldOffset(24)] internal uint Mode;
            [FieldOffset(28)] internal uint UserId;
        }

        [DllImport("libc", EntryPoint = "geteuid")]
        private static extern uint GetEffectiveUserId();
        [DllImport("libc", EntryPoint = "uname")]
        private static extern int Uname([Out] byte[] system);
        [DllImport("libc", EntryPoint = "lstat", SetLastError = true, CharSet = CharSet.Ansi)]
        private static extern int LStat(string path, out LinuxStat stat);
    }
}

#pragma warning restore CS8625
