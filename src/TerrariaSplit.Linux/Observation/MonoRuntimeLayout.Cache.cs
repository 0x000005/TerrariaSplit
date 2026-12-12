namespace TerrariaSplit.Linux.Observation;

internal sealed partial class MonoRuntimeLayout
{
    // A process can be discovered independently by the watcher, menu and generation observers.
    // Key by value (including the kernel start time and both paths), never just by PID.
    private static readonly Dictionary<LinuxTerrariaProcessInfo, Entry> Entries = [];
    private static readonly Lock EntriesGate = new();

    private sealed class Entry
    {
        public readonly Lock Gate = new();
        public MonoRuntimeLayout? Current;
    }

    private readonly record struct FileStamp(long Length, DateTime ModifiedUtc, DateTime CreatedUtc)
    {
        public static FileStamp Read(string path)
        {
            var file = new FileInfo(path);
            return new(file.Length, file.LastWriteTimeUtc, file.CreationTimeUtc);
        }
    }

    private readonly FileStamp assemblyStamp;
    private readonly Entry entry;

    private static Entry GetEntry(LinuxTerrariaProcessInfo process)
    {
        lock (EntriesGate)
        {
            if (Entries.TryGetValue(process, out Entry? existing)) return existing;
            foreach (var key in Entries.Keys.ToArray())
            {
                if (!LinuxTerrariaProcessDiscovery.IsCurrent(key)) Entries.Remove(key);
            }
            var entry = new Entry();
            Entries.Add(process, entry);
            return entry;
        }
    }

    public static MonoRuntimeLayout Resolve(LinuxTerrariaProcessInfo process, LinuxProcessMemoryReader memory,
        IReadOnlyCollection<string>? additionalTypeNames = null)
    {
        if (process != memory.Process || !LinuxTerrariaProcessDiscovery.IsCurrent(process))
            throw new InvalidDataException("Native game process does not match the memory reader.");

        using IDisposable readBatch = memory.BeginReadBatch();
        Entry entry = GetEntry(process);
        lock (entry.Gate)
        {
            MonoRuntimeLayout? current = entry.Current;
            if (current is not null && !current.IsBound(memory))
            {
                Volatile.Write(ref entry.Current, null);
                current = null;
            }

            IEnumerable<string> requested = FactTypes.Concat(additionalTypeNames ?? []);
            MonoRuntimeLayout result;
            if (current is null)
            {
                result = ProbeRuntime(process, memory, entry);
            }
            else
            {
                string[] missing = requested.Where(current.NeedsResolution).ToArray();
                if (missing.Length == 0) return current;
                requested = missing;
                result = new MonoRuntimeLayout(current);
            }

            result.ResolveTypes(memory, requested);
            if (!result.IsBound(memory) || !LinuxTerrariaProcessDiscovery.IsCurrent(process))
                throw new InvalidDataException("Native game process or Mono image changed during layout resolution.");
            Volatile.Write(ref entry.Current, result);
            return result;
        }
    }

    public MonoRuntimeLayout? Latest(LinuxProcessMemoryReader memory)
    {
        MonoRuntimeLayout? current = Volatile.Read(ref entry.Current);
        // A supplement keeps the metadata index. A fresh probe must rebind every observer.
        return current is not null && ReferenceEquals(definitions, current.definitions) && current.IsBound(memory)
            ? current : null;
    }

    public void Invalidate()
    {
        lock (entry.Gate)
        {
            if (ReferenceEquals(entry.Current, this)) Volatile.Write(ref entry.Current, null);
        }
    }

    private bool IsBound(LinuxProcessMemoryReader memory)
    {
        if (owner != memory.Process ||
            !memory.TryReadPointer(domainAddress, out ulong currentDomain) || domain != currentDomain ||
            !classAddresses.TryGetValue("Terraria.Main", out ulong main) ||
            !memory.TryReadPointer(main + 0x38, out ulong image) || image != gameImage ||
            memory.ReadBoolean(Field("Main", "gameMenu")!.StaticAddress) is null) return false;
        try
        {
            return FileStamp.Read(owner.ManagedAssemblyPath) == assemblyStamp;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private bool HasFields(string type) =>
        classes.TryGetValue(type, out var fields) && !fields.Values.Any(field => field is { IsStatic: true, StaticAddress: 0 });

    private bool NeedsResolution(string type)
    {
        if (!definitions.ContainsKey(type)) return false;
        for (int depth = 0; depth < 64; depth++)
        {
            if (!HasFields(type)) return true;
            if (!baseTypes.TryGetValue(type, out string? parent)) return false;
            type = parent;
        }
        return false;
    }
}
