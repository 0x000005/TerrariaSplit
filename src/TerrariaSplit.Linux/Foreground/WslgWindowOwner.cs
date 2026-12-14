using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace TerrariaSplit.Linux.Foreground;

internal static class WslgWindowOwner
{
    // X-Resource reports the PID visible to Xwayland. Read that process's
    // namespace and PID chain from the same proc directory in the system distro.
    public static bool Matches(int gamePid, int serverPid)
    {
        try
        {
            string? gameNamespace = new FileInfo($"/proc/{gamePid}/ns/pid").LinkTarget;
            if (string.IsNullOrEmpty(gameNamespace)) return false;
            var start = new ProcessStartInfo("/mnt/c/Windows/System32/wsl.exe")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                ArgumentList =
                {
                    "--system", "--exec", "/bin/sh", "-c",
                    "cd /proc/$1 && readlink ns/pid && grep ^NStgid: status",
                    "wslg-owner", serverPid.ToString(CultureInfo.InvariantCulture)
                }
            };
            using var probe = Process.Start(start) ?? throw new InvalidOperationException("Could not start WSLg identity check.");
            if (!probe.WaitForExit(3000))
            {
                if (!probe.HasExited) probe.Kill();
                throw new InvalidOperationException("The WSLg window identity check timed out.");
            }
            if (probe.ExitCode != 0)
                throw new InvalidOperationException($"Could not read the WSLg owner of X11 PID {serverPid}: {probe.StandardError.ReadToEnd().Trim()}");
            return MatchesIdentity(gamePid, serverPid, gameNamespace, probe.StandardOutput.ReadToEnd());
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("Unable to verify the WSLg game PID. Check WSL interop and /mnt/c.", ex);
        }
    }

    internal static bool MatchesIdentity(int gamePid, int serverPid, string gameNamespace, string identity)
    {
        string[] lines = identity.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length != 2 || lines[0] != gameNamespace) return false;
        string[] fields = lines[1].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return fields.Length >= 3 && fields[0] == "NStgid:" &&
            fields[1] == serverPid.ToString(CultureInfo.InvariantCulture) &&
            fields[^1] == gamePid.ToString(CultureInfo.InvariantCulture);
    }
}
