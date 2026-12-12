using System.Diagnostics;
using Process = System.Diagnostics.Process;

namespace TerrariaSplit.Terraria.Memory;

internal sealed class TerrariaClrMemoryResolver
{
    private static readonly TimeSpan ResolveRetryInterval = TimeSpan.FromSeconds(2);
    private readonly TerrariaRuntimeLayoutCache layoutCache;
    private Process? process;
    private TerrariaProcessIdentity? processIdentity;
    private DateTime nextResolveAttemptUtc = DateTime.MinValue;
    private TerrariaRuntimeMemoryLayout? runtimeLayout;
    private TerrariaRuntimeMemoryLayout? invalidatedLayout;
    private Task<TerrariaRuntimeMemoryLayout>? pendingResolution;
    private CancellationTokenSource? resolutionCancellation;
    private int resolveAttempts;
    private DateTime? lastAttemptUtc;
    private DateTime? lastSuccessUtc;
    private int? lastExitCode;
    private string? lastError;

    public TerrariaClrMemoryResolver(TerrariaRuntimeLayoutCache? layoutCache = null)
    {
        this.layoutCache = layoutCache ?? TerrariaRuntimeLayoutCache.Shared;
    }

    public TerrariaLayoutProbeDiagnostics ProbeDiagnostics => new(
        resolveAttempts,
        lastAttemptUtc,
        lastSuccessUtc,
        LayoutStatus,
        lastExitCode,
        lastError,
        runtimeLayout?.ResolvedFieldCount ?? 0);

    public string LayoutStatus
    {
        get
        {
            if (runtimeLayout is null)
            {
                return DateTime.UtcNow < nextResolveAttemptUtc && resolveAttempts > 0
                    ? "retrying"
                    : "unavailable";
            }

            return IsPartial(runtimeLayout) ? "partial" : "resolved";
        }
    }

    public void SetProcess(Process? targetProcess)
    {
        TerrariaProcessIdentity? targetIdentity = targetProcess is null ? null : GetProcessIdentity(targetProcess);
        if (targetIdentity != processIdentity)
        {
            Reset();
            processIdentity = targetIdentity;
        }

        process = targetProcess;
    }

    public void Reset()
    {
        runtimeLayout = null;
        invalidatedLayout = null;
        DiscardPending();
        nextResolveAttemptUtc = DateTime.MinValue;
        resolveAttempts = 0;
        lastAttemptUtc = null;
        lastSuccessUtc = null;
        lastExitCode = null;
        lastError = null;
    }

    public void ResetLayout()
    {
        invalidatedLayout = runtimeLayout ?? invalidatedLayout;
        if (processIdentity is { } identity) layoutCache.InvalidateCore(identity, invalidatedLayout);
        runtimeLayout = null;
        DiscardPending();
        nextResolveAttemptUtc = DateTime.MinValue;
    }

    public bool TryGetRuntimeLayout(IProcessMemoryReader memory, out TerrariaRuntimeMemoryLayout layout)
    {
        layout = null!;
        if (memory.Is64Bit)
        {
            lastError = "x64 Terraria process is not supported by the x86 MemoryBridge resolver";
            return false;
        }

        if (runtimeLayout is not null)
        {
            layout = runtimeLayout;
            return true;
        }

        if (process is null || processIdentity is not { } identity || DateTime.UtcNow < nextResolveAttemptUtc)
        {
            return false;
        }

        nextResolveAttemptUtc = DateTime.UtcNow + ResolveRetryInterval;
        resolveAttempts++;
        lastAttemptUtc = DateTime.UtcNow;
        long started = Stopwatch.GetTimestamp();
        try
        {
            if (pendingResolution is null)
            {
                resolutionCancellation = new CancellationTokenSource();
                pendingResolution = layoutCache.GetAsync(identity, invalidatedLayout, resolutionCancellation.Token);
            }
            if (!pendingResolution.IsCompleted)
            {
                lastError = "Waiting for Terraria loading and shared runtime initialization.";
                return false;
            }
            TerrariaRuntimeMemoryLayout resolvedLayout = pendingResolution.GetAwaiter().GetResult();
            DiscardPending();
            runtimeLayout = resolvedLayout;
            invalidatedLayout = null;
            lastSuccessUtc = DateTime.UtcNow;
            lastError = null;
            lastExitCode = 0;
            layout = resolvedLayout;
            AppLog.ForSource().LogInformation($"Terraria shared runtime layout ready; pid={identity.ProcessId}; elapsedMs={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0}.");
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            DiscardPending();
            lastError = ex.Message;
            lastExitCode = null;
            AppLog.ForSource().LogInformation($"Terraria shared runtime layout unavailable; pid={identity.ProcessId}; error={lastError}.");
        }

        return false;
    }

    private void DiscardPending()
    {
        resolutionCancellation?.Cancel();
        MemoryTaskLifetime.Observe(pendingResolution);
        pendingResolution = null;
        resolutionCancellation?.Dispose();
        resolutionCancellation = null;
    }

    private static TerrariaProcessIdentity? GetProcessIdentity(Process targetProcess)
    {
        try
        {
            return targetProcess.HasExited ? null : TerrariaProcessIdentity.FromProcess(targetProcess);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static bool IsPartial(TerrariaRuntimeMemoryLayout layout)
    {
        return !layout.HasCore ||
            layout.Boss.ResolvedFactCount == 0 ||
            layout.Item is null ||
            layout.Npc is null ||
            layout.Biome is null ||
            layout.SeedUi is null ||
            !layout.WorldGeneration.HasAnySource;
    }
}
