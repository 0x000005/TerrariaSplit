using TerrariaSplit.Application;
using TerrariaSplit.Application.Diagnostics;
using TerrariaSplit.Application.Ports;
using TerrariaSplit.Compatibility;
using TerrariaSplit.Models;
using TerrariaSplit.Terraria.Memory;

namespace TerrariaSplit.Linux.Observation;

/// <summary>
/// Reads a real native Linux client's verified Mono fields. Unresolved fields remain
/// Unknown; save files, logs, process names, and window titles are never game-state inputs.
/// </summary>
public sealed class LinuxTerrariaWorldWatcher : ITerrariaWorldWatcher
{
    private LinuxTerrariaProcessInfo? process;
    private string? selectedRaceExecutable;
    private string? discoveryTarget;
    private const int RetryThreshold = 3;
    private bool supported;
    private int failedProbes;
    private LinuxProcessMemoryReader? memory;
    private MonoRuntimeLayout? layout;
    private MonoGameFactReader factReader = new();
    private TerrariaFactReadPlan readPlan = TerrariaFactReadPlan.ReadAll;
    private bool? previousGameMenu;
    private DateTime nextDiscoveryUtc;
    private DateTime nextReadProbeUtc;
    private bool disposed;
    private string stage = "waiting for process";
    private string status = "waiting for native Linux Terraria";
    private string compatibilityHint = "Waiting for a native Linux Terraria client.";
    private TerrariaLayoutProbeDiagnostics probe = TerrariaLayoutProbeDiagnostics.Empty;

    public LinuxTerrariaProcessInfo? CurrentProcess => System.Threading.Volatile.Read(ref process);

    // Switch subscriptions on the polling thread, never while a snapshot is being built.
    public void SelectRaceClient(string? privateExecutable) => Volatile.Write(ref selectedRaceExecutable, privateExecutable);

    private static bool MatchesSession(LinuxTerrariaProcessInfo candidate, string? selectedRace) =>
        selectedRace is null ? !candidate.IsRaceClient :
            candidate.IsRaceClient && candidate.ExecutablePath == selectedRace;

    private static bool CanObserve(LinuxTerrariaProcessInfo candidate) =>
        candidate is { Is64Bit: true, Architecture: "x64" } &&
        LinuxGameSupport.CanAttempt(TerrariaFeature.GameStateDetection, candidate.GameVersion);

    internal static LinuxTerrariaProcessInfo? SelectClient(
        IEnumerable<LinuxTerrariaProcessInfo> candidates, string? raceExecutable,
        LinuxTerrariaProcessInfo? current, int failures, Func<LinuxTerrariaProcessInfo, bool> readable)
    {
        if (current is not null && !MatchesSession(current, raceExecutable)) current = null;
        bool retryUnreadable = current is not null && CanObserve(current);
        if (retryUnreadable && failures < RetryThreshold) return current;

        var matches = candidates.Where(candidate => MatchesSession(candidate, raceExecutable))
            .OrderByDescending(candidate => candidate.StartTimeClockTicks)
            .ThenByDescending(candidate => candidate.ProcessId).ToArray();
        foreach (var candidate in matches)
        {
            if (!CanObserve(candidate) || candidate == current) continue;
            if (!retryUnreadable || readable(candidate)) return candidate;
        }
        return current ?? matches.FirstOrDefault();
    }

    private void Bind(LinuxTerrariaProcessInfo? candidate)
    {
        Volatile.Write(ref process, candidate);
        supported = candidate is not null && CanObserve(candidate);
        memory = null;
        layout = null;
        previousGameMenu = null;
        factReader = new MonoGameFactReader();
        probe = TerrariaLayoutProbeDiagnostics.Empty;
        failedProbes = 0;
        nextDiscoveryUtc = DateTime.MinValue;
        nextReadProbeUtc = DateTime.MinValue;
    }

    public TerrariaWatchSnapshot Poll()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!OperatingSystem.IsLinux())
        {
            stage = "unsupported operating system";
            status = "native Linux Terraria observation requires Linux";
            compatibilityHint = "Run this client on Linux to observe a native Linux game process.";
            return Snapshot();
        }

        var selectedRace = Volatile.Read(ref selectedRaceExecutable);
        if (discoveryTarget != selectedRace ||
            (process is not null && !LinuxTerrariaProcessDiscovery.IsCurrent(process)))
        {
            discoveryTarget = selectedRace;
            Bind(null);
        }

        DateTime now = DateTime.UtcNow;
        if ((!supported || failedProbes >= RetryThreshold) && now >= nextDiscoveryUtc)
        {
            var selected = SelectClient(LinuxTerrariaProcessDiscovery.Discover(), selectedRace, process, failedProbes,
                HasReadableLayout);
            if (selected != process) Bind(selected);
            nextDiscoveryUtc = now.AddSeconds(failedProbes >= RetryThreshold ? 5 : 1);
            if (process is null)
            {
                stage = "waiting for process";
                status = "waiting for native Linux Terraria";
                compatibilityHint = "Waiting for a native Linux Terraria client; dedicated servers and Wine/Proton are excluded.";
            }
        }

        if (process is not null && !supported)
        {
            stage = "unsupported game version or architecture";
            status = $"unsupported native Terraria {process.GameVersion} ({process.Architecture})";
            compatibilityHint = $"Linux observation supports native x64 Terraria {LinuxGameSupport.Family}.";
            return Snapshot();
        }

        if (process is not null && layout?.HasCompleteFactLayout != true && now >= nextReadProbeUtc)
        {
            nextReadProbeUtc = now.AddSeconds(2);
            ProbeReadAccess(now);
        }

        if (layout is null || memory is null) return Snapshot();
        using IDisposable readBatch = memory.BeginReadBatch();
        layout = layout.Latest(memory);
        if (layout is null)
        {
            previousGameMenu = null;
            factReader = new MonoGameFactReader();
            failedProbes++;
            nextReadProbeUtc = now.AddSeconds(2);
            stage = "runtime layout invalidated";
            status = $"attached to native Terraria PID {process!.ProcessId}; rescanning live Mono layout";
            return Snapshot();
        }
        MonoRuntimeField? splash = layout.Field("Main", "showSplash");
        MonoRuntimeField? engine = layout.Field("Main", "IsEngineLoaded");
        if (splash is { StaticAddress: > 0 } && engine is { StaticAddress: > 0 } &&
            (memory.ReadBoolean(splash.StaticAddress) != false || memory.ReadBoolean(engine.StaticAddress) != true))
        {
            previousGameMenu = null;
            failedProbes = 0;
            stage = "waiting for game engine";
            status = $"attached to native Terraria PID {process!.ProcessId}; waiting for game engine";
            return Snapshot();
        }
        bool? isMenu = memory.ReadBoolean(layout.Field("Main", "gameMenu")!.StaticAddress);
        if (isMenu is null)
        {
            layout.Invalidate();
            layout = null;
            previousGameMenu = null;
            factReader = new MonoGameFactReader();
            failedProbes++;
            nextReadProbeUtc = now.AddSeconds(2);
            stage = "menu state pointer lost";
            status = $"attached to native Terraria PID {process!.ProcessId}; rescanning live Mono layout";
            return Snapshot();
        }
        failedProbes = 0;
        bool enteredWorld = previousGameMenu == true && isMenu == false;
        if (previousGameMenu == false && isMenu == true) factReader = new MonoGameFactReader();
        previousGameMenu = isMenu;
        TerrariaGameFacts facts = isMenu.Value ? TerrariaGameFacts.Unknown :
            factReader.ReadPlan(memory, layout, Volatile.Read(ref readPlan));
        if (!MatchesSession(process!, Volatile.Read(ref selectedRaceExecutable)) || !LinuxTerrariaProcessDiscovery.IsCurrent(process!))
        {
            layout = null;
            previousGameMenu = null;
            return new TerrariaWatchSnapshot(false, null, false, null, TerrariaGameFacts.Unknown,
                TerrariaWorldGenerationState.Unknown, false, "native Terraria process ended");
        }
        stage = "ready";
        status = $"attached to native Terraria PID {process!.ProcessId}";
        return new TerrariaWatchSnapshot(true, process.ProcessId, true, isMenu, facts,
            TerrariaWorldGenerationState.Unknown, enteredWorld, status, process.ProcessStartTimeUtcTicks);
    }

    public void SetObservedFactKeys(IReadOnlySet<string> factKeys)
    {
        Volatile.Write(ref readPlan, TerrariaFactReadPlan.FromObservedFactKeys(factKeys));
    }

    public TerrariaWatcherDiagnostics GetDiagnostics()
    {
        return TerrariaWatcherDiagnosticsDefaults.Empty with
        {
            Stage = stage,
            LayoutStatus = layout is not null ? "verified native Mono x64 layout" : "unavailable",
            IsProcess64Bit = process?.Is64Bit,
            ProcessArchitecture = process?.Architecture ?? "Unknown",
            ProcessPath = process?.ExecutablePath,
            ProcessVersion = process?.GameVersion,
            LayoutProbe = probe,
            GameMenuAddress = (IntPtr)(long)(layout?.Field("Main", "gameMenu")?.StaticAddress ?? 0),
            HardmodeAddress = (IntPtr)(long)(layout?.Field("Main", "hardMode")?.StaticAddress ?? 0),
            CompatibilityHint = compatibilityHint
        };
    }

    public void Dispose()
    {
        disposed = true;
        process = null;
        memory = null;
        layout = null;
    }

    private TerrariaWatchSnapshot Snapshot() => new(
        IsAttached: process is not null,
        ProcessId: process?.ProcessId,
        IsReady: false,
        IsGameMenu: null,
        Facts: TerrariaGameFacts.Unknown,
        WorldGeneration: TerrariaWorldGenerationState.Unknown,
        EnteredWorld: false,
        Status: status,
        ProcessStartTimeUtcTicks: process?.ProcessStartTimeUtcTicks);

    private static bool IsProbeFailure(Exception error) => error is IOException or InvalidDataException or
        UnauthorizedAccessException or BadImageFormatException or ArgumentException or OverflowException or InvalidOperationException;

    private static bool HasReadableLayout(LinuxTerrariaProcessInfo candidate)
    {
        try
        {
            var reader = new LinuxProcessMemoryReader(candidate);
            return reader.ProbeExecutableReadAccess() &&
                MonoRuntimeLayout.Resolve(candidate, reader).Field("Main", "gameMenu") is { StaticAddress: > 0 } menu &&
                reader.ReadBoolean(menu.StaticAddress).HasValue;
        }
        catch (Exception error) when (IsProbeFailure(error)) { return false; }
    }

    private void ProbeReadAccess(DateTime now)
    {
        memory ??= new LinuxProcessMemoryReader(process!);
        bool canRead = memory.ProbeExecutableReadAccess();
        string? error = null;
        if (canRead)
        {
            stage = "native runtime layout unavailable";
            status = $"attached to native Terraria PID {process!.ProcessId}; live Mono layout unresolved";
            try
            {
                layout = MonoRuntimeLayout.Resolve(process, memory);
                stage = "ready";
                status = $"attached to native Terraria PID {process.ProcessId}";
                compatibilityHint = "Verified embedded Mono x64 layout; live fields are read without target writes or injected code.";
            }
            catch (Exception exception) when (IsProbeFailure(exception))
            {
                error = exception.Message;
                compatibilityHint = $"Live Mono layout could not be verified: {error} Unresolved facts remain Unknown.";
            }
        }
        else
        {
            stage = "cannot read process memory";
            status = $"found native Terraria PID {process!.ProcessId}; live memory read unavailable";
            error = memory.LastError is 1 or 13
                ? $"Read-only process memory access was denied by the kernel (errno {memory.LastError})."
                : $"The native executable mapping could not be read (errno {memory.LastError}).";
            compatibilityHint = $"{error} Kernel ptrace restrictions are left unchanged. Live game facts remain Unknown.";
        }

        if (layout is null) failedProbes++;
        probe = new TerrariaLayoutProbeDiagnostics(
            Attempts: probe.Attempts + 1,
            LastAttemptUtc: now,
            LastSuccessUtc: layout is not null ? now : probe.LastSuccessUtc,
            Status: layout is not null ? "verified native Mono x64 layout" : canRead ? "memory readable; layout unresolved" : "memory inaccessible",
            LastExitCode: null,
            LastError: error,
            ResolvedFieldCount: layout?.FieldCount ?? 0);
    }
}
