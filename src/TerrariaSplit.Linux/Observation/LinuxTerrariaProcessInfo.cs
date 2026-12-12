namespace TerrariaSplit.Linux.Observation;

/// <summary>A native Linux game process, identified by both PID and kernel start time.</summary>
public sealed record LinuxTerrariaProcessInfo(
    int ProcessId,
    ulong StartTimeClockTicks,
    long? ProcessStartTimeUtcTicks,
    string ExecutablePath,
    string ManagedAssemblyPath,
    string GameVersion,
    string Architecture,
    bool Is64Bit,
    string Runtime)
{
    internal const string RaceExecutable = "TerrariaSplit.RaceHost.bin.x86_64";
    public bool IsRaceClient => Path.GetFileName(ExecutablePath) == RaceExecutable;
}
