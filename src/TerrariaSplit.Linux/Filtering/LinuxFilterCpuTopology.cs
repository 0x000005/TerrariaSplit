using Microsoft.Extensions.Logging;
using TerrariaSplit.Infrastructure;

namespace TerrariaSplit.Linux.Filtering;

internal static class LinuxFilterCpuTopology
{
    public static int AvailablePhysicalCoreCount()
    {
        try
        {
            const string prefix = "Cpus_allowed_list:";
            string? line = File.ReadLines("/proc/thread-self/status")
                .FirstOrDefault(value => value.StartsWith(prefix, StringComparison.Ordinal));
            if (line is null) throw new InvalidDataException("Missing CPU affinity list.");
            return CountPhysicalCores(line[prefix.Length..], cpu =>
                File.ReadAllText($"/sys/devices/system/cpu/cpu{cpu}/topology/thread_siblings_list").Trim());
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            AppLog.Event(LogLevel.Warning, "Filter", "native.cpu-topology-unavailable", exception: ex);
            return 1;
        }
    }

    internal static int CountPhysicalCores(string allowedList, Func<int, string> siblingList)
    {
        // Siblings share one topology identifier, even if only one SMT thread is allowed.
        var cores = new HashSet<string>(StringComparer.Ordinal);
        foreach (string range in allowedList.Split(',', StringSplitOptions.TrimEntries))
        {
            string[] bounds = range.Split('-', 2);
            if (!int.TryParse(bounds[0], out int first) || !int.TryParse(bounds[^1], out int last) ||
                first < 0 || last < first || last == int.MaxValue)
                throw new InvalidDataException("Invalid CPU affinity range.");
            for (int cpu = first; cpu <= last; cpu++)
            {
                string siblings = siblingList(cpu);
                if (string.IsNullOrWhiteSpace(siblings))
                    throw new InvalidDataException("Missing CPU sibling information.");
                cores.Add(siblings);
            }
        }
        return cores.Count;
    }
}
