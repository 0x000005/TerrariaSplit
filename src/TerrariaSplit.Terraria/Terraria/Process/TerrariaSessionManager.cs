using System.ComponentModel;
using System.Diagnostics;
using TerrariaSplit.Compatibility;
using TerrariaSplit.Terraria.Memory;

namespace TerrariaSplit.Terraria.Processes;

internal sealed record TerrariaSessionMetadata(string? ExecutablePath, string? Version, string? ReadError = null, bool? Is64Bit = null);

internal sealed record TerrariaGameSession(TerrariaProcessIdentity Identity, TerrariaSessionMetadata Metadata, CancellationToken Lifetime)
{
    public Process OpenProcess()
    {
        Lifetime.ThrowIfCancellationRequested();
        Process process = Process.GetProcessById(Identity.ProcessId);
        try
        {
            if (process.HasExited || TerrariaProcessIdentity.FromProcess(process) != Identity)
                throw new InvalidOperationException("The Terraria game session has ended.");
            return process;
        }
        catch { process.Dispose(); throw; }
    }
}

// Owns one selected game identity. Consumers own their individual Process handles, not selection policy.
internal sealed class TerrariaSessionManager : IDisposable
{
    public static TerrariaSessionManager Shared { get; } = new(Discover, IsAlive, ReadMetadata);
    private readonly object gate = new();
    private readonly Func<TerrariaProcessIdentity?> discover;
    private readonly Func<TerrariaProcessIdentity, bool> isAlive;
    private readonly Func<TerrariaProcessIdentity, TerrariaSessionMetadata> readMetadata;
    private TerrariaGameSession? current;
    private CancellationTokenSource? lifetime;

    internal TerrariaSessionManager(Func<TerrariaProcessIdentity?> discover, Func<TerrariaProcessIdentity, bool> isAlive,
        Func<TerrariaProcessIdentity, TerrariaSessionMetadata> readMetadata)
    {
        this.discover = discover;
        this.isAlive = isAlive;
        this.readMetadata = readMetadata;
    }

    public TerrariaGameSession? GetCurrent()
    {
        lock (gate)
        {
            if (current is not null && isAlive(current.Identity)) return current;
            EndCurrent();
            if (discover() is not { } identity) return null;
            TerrariaSessionMetadata metadata = readMetadata(identity);
            lifetime = new CancellationTokenSource();
            current = new(identity, metadata, lifetime.Token);
            AppLog.Event(LogLevel.Information, "Memory", "game.session.selected", new
            {
                identity.ProcessId, identity.StartTimeUtcTicks, current.Metadata.ExecutablePath,
                current.Metadata.Version, current.Metadata.ReadError, current.Metadata.Is64Bit
            });
            return current;
        }
    }

    public CancellationToken GetLifetime(TerrariaProcessIdentity identity)
    {
        TerrariaGameSession? session = GetCurrent();
        return session?.Identity == identity ? session.Lifetime : new CancellationToken(canceled: true);
    }

    public void UpdateVersion(TerrariaProcessIdentity identity, string? version)
    {
        if (!TerrariaFeatureCatalog.TryParseVersion(version, out Version parsed)) return;
        lock (gate)
        {
            if (current?.Identity == identity)
                current = current with { Metadata = current.Metadata with { Version = parsed.ToString() } };
        }
    }

    public void Invalidate(TerrariaProcessIdentity identity)
    {
        lock (gate) { if (current?.Identity == identity) EndCurrent(); }
    }

    public void Dispose() { lock (gate) EndCurrent(); }

    private void EndCurrent()
    {
        if (current is null) return;
        AppLog.Event(LogLevel.Information, "Memory", "game.session.ended", new { current.Identity.ProcessId, current.Identity.StartTimeUtcTicks });
        current = null;
        lifetime!.Cancel();
        lifetime.Dispose();
        lifetime = null;
    }

    private static TerrariaProcessIdentity? Discover()
    {
        Process[] processes = Process.GetProcessesByName("Terraria");
        try
        {
            TerrariaProcessIdentity? newest = null;
            foreach (Process process in processes)
            {
                try
                {
                    if (process.HasExited) continue;
                    TerrariaProcessIdentity candidate = TerrariaProcessIdentity.FromProcess(process);
                    if (newest is null || candidate.StartTimeUtcTicks > newest.Value.StartTimeUtcTicks) newest = candidate;
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
            }
            return newest;
        }
        finally { foreach (Process process in processes) process.Dispose(); }
    }

    private static bool IsAlive(TerrariaProcessIdentity identity)
    {
        try
        {
            using Process process = Process.GetProcessById(identity.ProcessId);
            return !process.HasExited && TerrariaProcessIdentity.FromProcess(process) == identity;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException) { return false; }
    }

    private static TerrariaSessionMetadata ReadMetadata(TerrariaProcessIdentity identity)
    {
        try
        {
            using Process process = Process.GetProcessById(identity.ProcessId);
            if (TerrariaProcessIdentity.FromProcess(process) != identity)
                throw new InvalidOperationException("Terraria changed during session metadata discovery.");
            ProcessModule? module = process.MainModule;
            string? version = module?.FileVersionInfo.FileVersion;
            return new(module?.FileName, version, module is null ? "The game main module is unavailable." : null, new ProcessMemoryReader(process).Is64Bit);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
        {
            return new(null, null, ex.ToString());
        }
    }
}
