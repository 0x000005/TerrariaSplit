using System.Buffers.Binary;
using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text;

namespace TerrariaSplit.Linux.Observation;

/// <summary>Discovers the native client, excluding dedicated servers and Wine/Proton processes.</summary>
public static class LinuxTerrariaProcessDiscovery
{
    public static IReadOnlyList<LinuxTerrariaProcessInfo> Discover()
    {
        if (!OperatingSystem.IsLinux())
        {
            return [];
        }

        var result = new List<LinuxTerrariaProcessInfo>();
        try
        {
            foreach (string directory in Directory.EnumerateDirectories("/proc"))
            {
                if (int.TryParse(Path.GetFileName(directory), CultureInfo.InvariantCulture, out int processId) &&
                    TryInspect(processId) is { } process)
                {
                    result.Add(process);
                }
            }
        }
        catch (IOException)
        {
            // A disappearing procfs mount is equivalent to no observable processes.
        }
        catch (UnauthorizedAccessException)
        {
        }

        return result.OrderBy(process => process.StartTimeClockTicks)
            .ThenBy(process => process.ProcessId)
            .ToArray();
    }

    public static LinuxTerrariaProcessInfo? TryInspect(int processId)
    {
        if (!OperatingSystem.IsLinux() || processId <= 0)
        {
            return null;
        }

        try
        {
            string processDirectory = $"/proc/{processId}";
            if (!TryReadStartTime(processId, out ulong startTime))
            {
                return null;
            }

            string? executablePath = File.ResolveLinkTarget($"{processDirectory}/exe", true)?.FullName;
            if (executablePath is null) return null;
            string executableName = Path.GetFileName(executablePath);
            bool isKickstart = executableName is "Terraria.bin.x86_64" or "Terraria.bin.x86" or LinuxTerrariaProcessInfo.RaceExecutable;
            bool isMono = executableName is "mono" or "mono-sgen" or "mono-boehm";
            if ((!isKickstart && !isMono) ||
                !TryReadElfArchitecture(executablePath, out string architecture, out bool is64Bit))
            {
                return null;
            }

            string? managedAssemblyPath = isKickstart
                ? Path.Combine(Path.GetDirectoryName(executablePath)!, "Terraria.exe")
                : FindManagedAssembly(processDirectory);
            if (managedAssemblyPath is null || !TryReadGameVersion(managedAssemblyPath, out string version))
            {
                return null;
            }

            // The executable alone is insufficient: verify the loaded runtime and reject Wine.
            string maps = File.ReadAllText($"{processDirectory}/maps");
            if (maps.Contains("/wine", StringComparison.OrdinalIgnoreCase) ||
                maps.Contains("ntdll.dll", StringComparison.OrdinalIgnoreCase) ||
                (isMono && !maps.Contains(managedAssemblyPath, StringComparison.Ordinal)))
            {
                return null;
            }

            bool hasMono = maps.Contains("libmonosgen", StringComparison.Ordinal) ||
                maps.Contains("libmonoboehm", StringComparison.Ordinal) ||
                maps.Contains("libmono-2.0", StringComparison.Ordinal) || isMono;
            if (!hasMono && isKickstart && is64Bit && architecture == "x64")
            {
                var embeddedRuntime = new Elf64Image(executablePath);
                hasMono = embeddedRuntime.Symbol("mono_get_root_domain") != 0 &&
                    embeddedRuntime.Symbol("mono_class_get_fields") != 0;
            }
            if (!hasMono)
            {
                return null;
            }

            // Do not publish a process whose PID was reused during inspection.
            if (!TryReadStartTime(processId, out ulong currentStartTime) || startTime != currentStartTime)
            {
                return null;
            }

            return new LinuxTerrariaProcessInfo(
                processId,
                startTime,
                ReadStartTimeUtcTicks(startTime),
                executablePath,
                managedAssemblyPath,
                version,
                architecture,
                is64Bit,
                "Mono");
        }
        catch (Exception exception) when (IsInspectionFailure(exception))
        {
            return null;
        }
    }

    public static bool IsCurrent(LinuxTerrariaProcessInfo process)
    {
        try
        {
            return OperatingSystem.IsLinux() &&
                TryReadStartTime(process.ProcessId, out ulong startTime) &&
                startTime == process.StartTimeClockTicks &&
                File.ResolveLinkTarget($"/proc/{process.ProcessId}/exe", true)?.FullName == process.ExecutablePath;
        }
        catch (Exception exception) when (IsInspectionFailure(exception))
        {
            return false;
        }
    }

    internal static bool TryReadStartTime(int processId, out ulong startTime)
    {
        startTime = 0;
        try
        {
            string stat = File.ReadAllText($"/proc/{processId}/stat");
            // comm is parenthesized and can itself contain spaces and parentheses.
            int nameEnd = stat.LastIndexOf(')');
            if (nameEnd < 0 || nameEnd + 2 >= stat.Length)
            {
                return false;
            }

            string[] fields = stat[(nameEnd + 2)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return fields.Length > 19 && fields[0] is not ("Z" or "X") &&
                ulong.TryParse(fields[19], CultureInfo.InvariantCulture, out startTime);
        }
        catch (Exception exception) when (IsInspectionFailure(exception))
        {
            return false;
        }
    }

    private static string? FindManagedAssembly(string processDirectory)
    {
        string[] arguments = Encoding.UTF8.GetString(File.ReadAllBytes($"{processDirectory}/cmdline"))
            .Split('\0', StringSplitOptions.RemoveEmptyEntries);
        string? workingDirectory = null;
        foreach (string argument in arguments.Skip(1))
        {
            if (!string.Equals(Path.GetFileName(argument), "Terraria.exe", StringComparison.Ordinal))
            {
                continue;
            }

            if (Path.IsPathFullyQualified(argument))
            {
                return argument;
            }

            workingDirectory ??= Directory.ResolveLinkTarget($"{processDirectory}/cwd", true)?.FullName;
            return workingDirectory is null ? null : Path.GetFullPath(argument, workingDirectory);
        }

        return null;
    }

    private static bool TryReadGameVersion(string assemblyPath, out string version)
    {
        version = string.Empty;
        using FileStream stream = File.OpenRead(assemblyPath);
        using var pe = new PEReader(stream);
        if (!pe.HasMetadata)
        {
            return false;
        }

        MetadataReader metadata = pe.GetMetadataReader();
        if (!metadata.IsAssembly)
        {
            return false;
        }

        AssemblyDefinition assembly = metadata.GetAssemblyDefinition();
        if (metadata.GetString(assembly.Name) != "Terraria")
        {
            return false;
        }

        bool hasMain = metadata.TypeDefinitions.Any(handle =>
        {
            TypeDefinition type = metadata.GetTypeDefinition(handle);
            return metadata.GetString(type.Namespace) == "Terraria" && metadata.GetString(type.Name) == "Main";
        });
        version = assembly.Version.ToString();
        return hasMain;
    }

    private static bool TryReadElfArchitecture(string path, out string architecture, out bool is64Bit)
    {
        architecture = "Unknown";
        is64Bit = false;
        Span<byte> header = stackalloc byte[20];
        using FileStream stream = File.OpenRead(path);
        if (stream.Read(header) != header.Length ||
            !header[..4].SequenceEqual(new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F' }) ||
            header[5] != 1 || header[4] is not (1 or 2))
        {
            return false;
        }

        is64Bit = header[4] == 2;
        architecture = BinaryPrimitives.ReadUInt16LittleEndian(header[18..]) switch
        {
            3 when !is64Bit => "x86",
            62 when is64Bit => "x64",
            183 when is64Bit => "arm64",
            _ => "Unknown"
        };
        return architecture != "Unknown";
    }

    private static long? ReadStartTimeUtcTicks(ulong startTime)
    {
        const int ClockTicksPerSecond = 2; // Linux sysconf(_SC_CLK_TCK).
        long clockTicksPerSecond = Sysconf(ClockTicksPerSecond);
        if (clockTicksPerSecond <= 0)
        {
            return null;
        }

        string? bootTimeLine = File.ReadLines("/proc/stat")
            .FirstOrDefault(line => line.StartsWith("btime ", StringComparison.Ordinal));
        if (bootTimeLine is null ||
            !long.TryParse(bootTimeLine.AsSpan(6), CultureInfo.InvariantCulture, out long bootTimeSeconds))
        {
            return null;
        }

        return checked(DateTime.UnixEpoch.Ticks + bootTimeSeconds * TimeSpan.TicksPerSecond +
            (long)(startTime / (ulong)clockTicksPerSecond) * TimeSpan.TicksPerSecond +
            (long)(startTime % (ulong)clockTicksPerSecond) * TimeSpan.TicksPerSecond / clockTicksPerSecond);
    }

    private static bool IsInspectionFailure(Exception exception) =>
        exception is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or
            BadImageFormatException or InvalidOperationException or OverflowException or
            DllNotFoundException or EntryPointNotFoundException;

    [DllImport("libc", EntryPoint = "sysconf")]
    private static extern long Sysconf(int name);
}
