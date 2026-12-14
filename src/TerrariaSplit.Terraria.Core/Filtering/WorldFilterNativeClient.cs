using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using TerrariaSplit.Infrastructure;

namespace TerrariaSplit.Terraria.WorldGeneration;

internal class WorldFilterNativeClient
{
    private const int MaximumResponseBytes = 16 * 1024 * 1024;
    private static readonly int MaximumConcurrentExecutionThreads =
        WorldFilterThreadPolicy.RaceCandidates(Environment.ProcessorCount);
    private static readonly SemaphoreSlim NativeCallGate =
        new(MaximumConcurrentExecutionThreads, MaximumConcurrentExecutionThreads);
    private static readonly SemaphoreSlim BudgetReservationGate = new(1, 1);
    private static readonly SemaphoreSlim SingleWorldGate = new(1, 1);
    private static readonly int BackgroundSlots = WorldFilterThreadPolicy.BackgroundCandidates(Environment.ProcessorCount);
    private static readonly SemaphoreSlim BackgroundGate = new(BackgroundSlots, BackgroundSlots);
    private static readonly ConcurrentDictionary<string, Lazy<NativeApi>>
        LoadedLibraries = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private readonly Func<string, ResourceJudgeGameMode, string, ResourceJudgeRequirements, int, ResourceJudgeResult> analyze;
    private readonly SemaphoreSlim nativeCallGate;
    private readonly SemaphoreSlim budgetReservationGate;
    private readonly SemaphoreSlim? candidateGate;
    private readonly int maximumLeaseThreads;
    private readonly TimeSpan? requestTimeout;
    private long nextRequestId;

    public WorldFilterNativeClient(
        string libraryPath,
        int availablePhysicalCores,
        TimeSpan? requestTimeout = null,
        bool backgroundPool = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(libraryPath);
        string fullPath = Path.GetFullPath(libraryPath);
        this.requestTimeout = ValidateRequestTimeout(requestTimeout);
        NativeApi api = LoadedLibraries.GetOrAdd(
                fullPath,
                static path => new Lazy<NativeApi>(
                    () => NativeApi.Load(path),
                    LazyThreadSafetyMode.ExecutionAndPublication))
            .Value;
        analyze = api.Analyze;
        nativeCallGate = NativeCallGate;
        budgetReservationGate = BudgetReservationGate;
        candidateGate = backgroundPool ? BackgroundGate : null;
        maximumLeaseThreads = Math.Min(WorldFilterThreadPolicy.Automatic(availablePhysicalCores), MaximumConcurrentExecutionThreads);
    }

    internal WorldFilterNativeClient(
        Func<string, ResourceJudgeGameMode, string, ResourceJudgeRequirements, int, ResourceJudgeResult> analyze,
        TimeSpan requestTimeout,
        SemaphoreSlim nativeCallGate,
        int maximumLeaseThreads = 1)
    {
        ArgumentNullException.ThrowIfNull(analyze);
        ArgumentNullException.ThrowIfNull(nativeCallGate);
        this.analyze = analyze;
        this.requestTimeout = ValidateRequestTimeout(requestTimeout);
        this.nativeCallGate = nativeCallGate;
        budgetReservationGate = new SemaphoreSlim(1, 1);
        if (maximumLeaseThreads is < 1 or > WorldFilterThreadPolicy.MaximumExecutionThreads) throw new ArgumentOutOfRangeException(nameof(maximumLeaseThreads));
        this.maximumLeaseThreads = maximumLeaseThreads;
    }

    public async Task<ResourceJudgeResult> AnalyzeAsync(
        string seedText,
        ResourceJudgeGameMode gameMode,
        CancellationToken cancellationToken,
        ResourceJudgeRequirements requirements,
        int threads = 0)
    {
        ArgumentNullException.ThrowIfNull(seedText);
        if (Encoding.UTF8.GetByteCount(seedText) > ResourceJudgeProtocol.MaximumSeedBytes)
            throw new ArgumentOutOfRangeException(nameof(seedText), "Seed exceeds the ABI8 UTF-8 limit.");
        if (threads is < 0 or > WorldFilterThreadPolicy.MaximumThreads) throw new ArgumentOutOfRangeException(nameof(threads));
        ArgumentNullException.ThrowIfNull(requirements);
        requirements.Validate();
        var timeout = requestTimeout ?? ExecutionTimeout(requirements.WorldSize);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);
        deadline.CancelAfter(timeout);
        string? traceId = AppLog.OperationId;
        var clock = Stopwatch.StartNew();
        AppLog.Debug("native.queue", new { traceId, seedText, gameMode, requirements.TerrariaVersion, requirements.EndPass,
            requestedThreads = threads, maximumLeaseThreads, availableBudget = nativeCallGate.CurrentCount,
            timeoutMs = timeout.TotalMilliseconds });
        int leaseThreads;
        // A timed-out background candidate still counts against the pool's 20% limit.
        SemaphoreSlim? workloadGate = threads == 1 ? candidateGate : SingleWorldGate;
        bool workloadAcquired = false;
        try
        {
            if (workloadGate is not null)
            {
                await workloadGate.WaitAsync(deadline.Token).ConfigureAwait(false);
                workloadAcquired = true;
            }
            leaseThreads = await AcquireCallBudgetAsync(threads, deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
            AppLog.Debug("native.queue-timeout", new { traceId, seedText, elapsedMs = clock.Elapsed.TotalMilliseconds });
            if (workloadAcquired) workloadGate!.Release();
            throw CreateTimeoutException("queue", timeout);
        }
        catch
        {
            if (workloadAcquired) workloadGate!.Release();
            throw;
        }

        double queueMs = clock.Elapsed.TotalMilliseconds;
        string requestId = Interlocked.Increment(ref nextRequestId)
            .ToString(CultureInfo.InvariantCulture);
        // A request waiting for another world's threads must not lose its execution budget.
        using var execution = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        execution.CancelAfter(timeout);
        CancellationToken deadlineToken = execution.Token;
        Task<ResourceJudgeResult> nativeCall = Task.Run(
            () =>
            {
                try
                {
                    double enteredMs = clock.Elapsed.TotalMilliseconds;
                    AppLog.Debug("native.enter", new { traceId, seedText, requestId,
                        queueMs, threadPoolWaitMs = enteredMs - queueMs, leaseThreads, requestedThreads = threads });
                    var result = analyze(seedText, gameMode, requestId, requirements, leaseThreads);
                    AppLog.Debug("native.return", new
                    {
                        traceId, seedText, requestId, nativeWallMs = clock.Elapsed.TotalMilliseconds - enteredMs,
                        result.Status, result.Decision, result.ExecutionPath, result.CheckpointPassIndex,
                        result.EarlyRejected, result.Threads, result.GenerationMs
                    });
                    return result;
                }
                catch (Exception ex)
                {
                    AppLog.Debug("native.error", new { traceId, seedText, requestId,
                        elapsedMs = clock.Elapsed.TotalMilliseconds, error = ex.ToString() });
                    throw;
                }
                finally
                {
                    // The ABI cannot be interrupted. Only the worker owns these leases.
                    nativeCallGate.Release(leaseThreads);
                    workloadGate?.Release();
                    if (deadlineToken.IsCancellationRequested)
                        AppLog.Debug("native.late-release", new { traceId, seedText, leaseThreads,
                            elapsedMs = clock.Elapsed.TotalMilliseconds });
                }
            },
            CancellationToken.None);
        try
        {
            return await nativeCall.WaitAsync(deadlineToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadlineToken.IsCancellationRequested)
        {
            _ = nativeCall.ContinueWith(static completed => _ = completed.Exception,
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            if (cancellationToken.IsCancellationRequested) throw;
            AppLog.Debug("native.wait-timeout", new { traceId, seedText,
                elapsedMs = clock.Elapsed.TotalMilliseconds, nativeStillRunning = !nativeCall.IsCompleted });
            throw CreateTimeoutException("execution", timeout);
        }
    }

    private async Task<int> AcquireCallBudgetAsync(int requestedThreads, CancellationToken cancellationToken)
    {
        int desired = Math.Min(requestedThreads == 0 ? maximumLeaseThreads : requestedThreads, maximumLeaseThreads);
        int acquired = 0;
        // Serialize reservations so two callers cannot each hold a partial lease
        // while waiting for the other one's slots. Running calls release directly.
        await budgetReservationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            for (; acquired < desired; acquired++)
                await nativeCallGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            return acquired;
        }
        catch
        {
            if (acquired != 0) nativeCallGate.Release(acquired);
            throw;
        }
        finally { budgetReservationGate.Release(); }
    }

    internal static TimeSpan ExecutionTimeout(int size) => TimeSpan.FromSeconds(size switch
    {
        1 => 5,
        2 => 15,
        3 => 45,
        _ => throw new ArgumentOutOfRangeException(nameof(size))
    });

    private static TimeSpan? ValidateRequestTimeout(TimeSpan? requestTimeout)
    {
        if (requestTimeout <= TimeSpan.Zero || requestTimeout?.TotalMilliseconds > uint.MaxValue - 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(requestTimeout),
                "The native world-filter timeout must be positive.");
        }

        return requestTimeout;
    }

    private static TimeoutException CreateTimeoutException(string phase, TimeSpan timeout)
    {
        return new TimeoutException(
            $"Native world-filter {phase} exceeded {timeout.TotalSeconds:F1} seconds.");
    }

    private sealed class NativeApi
    {
        private readonly AnalyzeDelegate analyze;
        private readonly FreeDelegate free;

        private NativeApi(
            AnalyzeDelegate analyze,
            FreeDelegate free)
        {
            this.analyze = analyze;
            this.free = free;
        }

        public static NativeApi Load(string libraryPath)
        {
            if (Marshal.SizeOf<NativeRequirements>() != ResourceJudgeProtocol.RequirementsSize)
                throw new InvalidDataException("The ABI8 world-filter requirements layout must be 72 bytes.");
            if (!File.Exists(libraryPath))
            {
                throw new FileNotFoundException(
                    "Terraria World Filter native library was not found.",
                    libraryPath);
            }

            nint libraryHandle;
            try
            {
                libraryHandle = NativeLibrary.Load(libraryPath);
            }
            catch (BadImageFormatException ex)
            {
                throw new InvalidOperationException(
                    "Terraria World Filter must be an x64 native library.",
                    ex);
            }

            try
            {
                GetAbiVersionDelegate getAbiVersion =
                    GetExport<GetAbiVersionDelegate>(
                        libraryHandle,
                        "TerrariaSplitWorldFilterGetAbiVersion");
                int abiVersion = getAbiVersion();
                if (abiVersion != ResourceJudgeProtocol.Version)
                {
                    throw new InvalidDataException(
                        $"Unsupported native world-filter ABI {abiVersion}.");
                }

                var api = new NativeApi(
                    GetExport<AnalyzeDelegate>(
                        libraryHandle,
                        "TerrariaSplitWorldFilterAnalyze"),
                    GetExport<FreeDelegate>(
                        libraryHandle,
                        "TerrariaSplitWorldFilterFree"));
                AppLog.LibraryLoaded(libraryPath, abiVersion);
                return api;
            }
            catch
            {
                NativeLibrary.Free(libraryHandle);
                throw;
            }
        }

        public ResourceJudgeResult Analyze(
            string seedText,
            ResourceJudgeGameMode gameMode,
            string requestId,
            ResourceJudgeRequirements requirements,
            int threads)
        {
            byte[] seedUtf8 = Encoding.UTF8.GetBytes(seedText);
            byte[] requestIdUtf8 = Encoding.UTF8.GetBytes(requestId);
            nint responsePointer = 0;
            int responseLength = 0;
            var nativeRequirements = new NativeRequirements(requirements);
            int status = analyze(
                seedUtf8,
                seedUtf8.Length,
                (int)gameMode,
                requestIdUtf8,
                requestIdUtf8.Length,
                in nativeRequirements,
                threads,
                out responsePointer,
                out responseLength);
            try
            {
                if (status != 0)
                {
                    throw new InvalidOperationException(
                        $"Native world-filter call failed with status {status}.");
                }
                if (responsePointer == 0 ||
                    responseLength <= 0 ||
                    responseLength > MaximumResponseBytes)
                {
                    throw new InvalidDataException(
                        "Native world-filter returned an invalid response buffer.");
                }

                byte[] responseUtf8 = new byte[responseLength];
                Marshal.Copy(
                    responsePointer,
                    responseUtf8,
                    startIndex: 0,
                    responseLength);
                string responseJson = Encoding.UTF8.GetString(responseUtf8);
                var result = ResourceJudgeProtocolSerializer.DeserializeResponse(
                    responseJson,
                    requestId,
                    requirements.TerrariaVersion);
                if (result.Status == ResourceJudgeStatus.Complete && (result.PlannedEndPass != requirements.EndPass ||
                    result.ExecutionPath != (requirements.PyramidFastEligible ? "PyramidFast" : "FullPrefix")))
                    throw new InvalidDataException("World Filter returned a different filter plan.");
                if (result.Status == ResourceJudgeStatus.Complete && result.RequestedThreads != threads)
                    throw new InvalidDataException("World Filter returned a different thread request.");
                if (result.Complete && result.SeedText != seedText)
                    throw new InvalidDataException("World Filter returned a different seed.");
                return result;
            }
            finally
            {
                if (responsePointer != 0)
                {
                    free(responsePointer);
                }
            }
        }

        private static TDelegate GetExport<TDelegate>(
            nint libraryHandle,
            string exportName)
            where TDelegate : Delegate
        {
            nint address = NativeLibrary.GetExport(libraryHandle, exportName);
            return Marshal.GetDelegateForFunctionPointer<TDelegate>(address);
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal readonly struct NativeRequirements
    {
        public readonly uint Size;
        public readonly int PyramidItemMask, PyramidGoldMinimum, PyramidMaximumDepth, CrimsonMaximumDistance,
            JungleMinimumY, JungleItemMask, LifeCrystalMinimum, SpelunkerPotionMinimum, FeatherfallPotionMinimum,
            StarfuryMaximumDistance, FinchStaffMaximumDistance, WorldSize, Evil;
        public readonly int TerrariaVersion;
        public readonly int DungeonEntranceMask, TreeScoreMinimum, HookGemMask;
        public NativeRequirements(ResourceJudgeRequirements q)
        {
            Size = (uint)Marshal.SizeOf<NativeRequirements>();
            PyramidItemMask = q.PyramidItemMask; PyramidGoldMinimum = q.PyramidGoldMinimum; PyramidMaximumDepth = q.PyramidMaximumDepth;
            CrimsonMaximumDistance = q.CrimsonMaximumDistance; JungleMinimumY = q.JungleMinimumY; JungleItemMask = q.JungleItemMask;
            LifeCrystalMinimum = q.LifeCrystalMinimum; SpelunkerPotionMinimum = q.SpelunkerPotionMinimum;
            FeatherfallPotionMinimum = q.FeatherfallPotionMinimum; StarfuryMaximumDistance = q.StarfuryMaximumDistance;
            FinchStaffMaximumDistance = q.FinchStaffMaximumDistance;
            WorldSize = q.WorldSize; Evil = q.Evil;
            TerrariaVersion = (int)q.TargetBuild.Version;
            DungeonEntranceMask = q.DungeonEntranceMask;
            TreeScoreMinimum = q.TreeScoreMinimum;
            HookGemMask = q.HookGemMask;
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetAbiVersionDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int AnalyzeDelegate(
        [In] byte[] seedUtf8,
        int seedLength,
        int gameMode,
        [In] byte[] requestIdUtf8,
        int requestIdLength,
        in NativeRequirements requirements,
        int threads,
        out nint responseUtf8,
        out int responseLength);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void FreeDelegate(nint responseUtf8);
}
