using System.Diagnostics;
using System.Globalization;
using System.Text;
using TerrariaSplit.Compatibility;
using TerrariaSplit.MemoryBridge.Protocol;
using TerrariaSplit.Terraria.Processes;

namespace TerrariaSplit.Terraria;

internal sealed class TerrariaRaceWorldLockService : TerrariaRaceWorldLockBase
{
    private static readonly TimeSpan InjectorTimeout = TimeSpan.FromSeconds(30);
    private const string BootstrapFileName = "TerrariaSplit.MemoryBridge.Bootstrap.dll";
    private readonly string assetsDirectory;
    private readonly MemoryBridgeClient bridgeClient;

    public TerrariaRaceWorldLockService()
        : this(Path.Combine(AppContext.BaseDirectory, "Runtime", "MemoryBridge"))
    {
    }

    internal TerrariaRaceWorldLockService(string assetsDirectory)
        : this(assetsDirectory, new MemoryBridgeClient())
    {
    }

    internal TerrariaRaceWorldLockService(string assetsDirectory, MemoryBridgeClient bridgeClient)
    {
        this.assetsDirectory = Path.GetFullPath(assetsDirectory);
        this.bridgeClient = bridgeClient;
    }

    protected override async Task<TerrariaRaceWorldLockResult> EnsureHookAttachedUnderGateAsync(
        CancellationToken cancellationToken)
    {
        int currentProcessId = Volatile.Read(ref lockedProcessId);
        if (currentProcessId > 0 &&
            !string.IsNullOrWhiteSpace(activePipeName) &&
            TryGetLiveProcess(currentProcessId, out Process? existingProcess))
        {
            existingProcess!.Dispose();
            TerrariaRaceWorldLockResult version = await SendPipeCommandAsync(
                currentProcessId,
                activePipeName,
                "version",
                cancellationToken).ConfigureAwait(false);
            if (version.Succeeded &&
                string.Equals(version.Message, activePayloadVersion, StringComparison.Ordinal))
            {
                SetState(IsLocked ? TerrariaRaceWorldLockState.Active : TerrariaRaceWorldLockState.Attached);
                return TerrariaRaceWorldLockResult.Success(currentProcessId, version.Message);
            }
        }

        StopHeartbeat();
        SetState(TerrariaRaceWorldLockState.Stopping);
        TerrariaRaceWorldLockResult shutdown = await ShutdownActivePayloadAsync(cancellationToken).ConfigureAwait(false);
        if (!shutdown.Succeeded)
        {
            return shutdown;
        }

        using Process? terraria = TerrariaProcessFinder.FindCurrent(out TerrariaGameSession? session);
        if (terraria is null || session is null)
        {
            SetState(TerrariaRaceWorldLockState.Inactive);
            return TerrariaRaceWorldLockResult.Failure(
                "Terraria.exe must be running before the Race menu can open.");
        }

        CancellationToken callerCancellation = cancellationToken;
        using var sessionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, session.Lifetime);
        cancellationToken = sessionCancellation.Token;
        TerrariaRaceWorldLockResult startupReady = await WaitForTerrariaStartupAsync(
            session,
            [TerrariaFeature.RaceInGameUi],
            callerCancellation).ConfigureAwait(false);
        if (!startupReady.Succeeded)
        {
            SetState(TerrariaRaceWorldLockState.Inactive);
            return startupReady;
        }

        string pipeName = CreatePipeName(terraria.Id);
        string startCommand = BuildStartCommand(pipeName, Environment.ProcessId);
        string stagingDirectory;
        try
        {
            stagingDirectory = PrepareStagingDirectory(terraria.Id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetState(TerrariaRaceWorldLockState.Faulted);
            return TerrariaRaceWorldLockResult.Failure(
                "The Race hook staging directory could not be prepared: " + ex.Message,
                terraria.Id);
        }

        activeStagingDirectory = stagingDirectory;
        activePipeName = pipeName;
        activePackageDigest = null;
        activeLockKey = null;
        Volatile.Write(ref worldLockConfigured, 0);
        try
        {
            activePayloadVersion = ReadPayloadVersion(stagingDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException)
        {
            TryDeleteDirectory(stagingDirectory);
            ClearActiveState();
            SetState(TerrariaRaceWorldLockState.Faulted);
            return TerrariaRaceWorldLockResult.Failure(
                "The Race hook payload version could not be read: " + ex.Message,
                terraria.Id);
        }

        Volatile.Write(ref lockedProcessId, terraria.Id);
        Volatile.Write(ref lockedProcessStartTimeUtcTicks, terraria.StartTime.ToUniversalTime().Ticks);
        SetState(TerrariaRaceWorldLockState.Injecting);
        TerrariaRaceWorldLockResult start = await RunInjectorWhenReadyAsync(
            terraria,
            Path.Combine(stagingDirectory, BootstrapFileName),
            startCommand,
            cancellationToken).ConfigureAwait(false);
        if (!start.Succeeded)
        {
            QueueStagingCleanup(terraria.Id, stagingDirectory);
            ClearActiveState();
            SetState(TerrariaRaceWorldLockState.Faulted);
            return start;
        }

        TerrariaRaceWorldLockResult handshake = await SendPipeCommandAsync(
            terraria.Id,
            pipeName,
            "version",
            cancellationToken).ConfigureAwait(false);
        if (!handshake.Succeeded ||
            !string.Equals(handshake.Message, activePayloadVersion, StringComparison.Ordinal))
        {
            return await FailLockTransitionAsync(
                terraria.Id,
                "A different Race hook payload is already loaded. Restart Terraria before continuing.").ConfigureAwait(false);
        }

        SetState(TerrariaRaceWorldLockState.Attached);
        return TerrariaRaceWorldLockResult.Success(terraria.Id, handshake.Message);
    }

    protected override async Task<TerrariaRaceWorldLockResult> AttachAndConfigureAsync(
        TerrariaRaceWorldLockTarget target,
        TerrariaRaceInitialPlayerConfiguration player,
        string rejectionMessage,
        string lockKey,
        CancellationToken cancellationToken,
        Action<TerrariaRaceWorldLockPreparationStage>? reportStage)
    {
        var callerCancellation = cancellationToken;
        SetState(TerrariaRaceWorldLockState.Stopping);
        TerrariaRaceWorldLockResult shutdown = await ShutdownActivePayloadAsync(cancellationToken).ConfigureAwait(false);
        if (!shutdown.Succeeded)
        {
            SetState(TerrariaRaceWorldLockState.Active);
            StartHeartbeat();
            return shutdown;
        }
        reportStage?.Invoke(TerrariaRaceWorldLockPreparationStage.WaitForGame);
        using Process? terraria = TerrariaProcessFinder.FindCurrent(out TerrariaGameSession? session);
        if (terraria is null || session is null)
        {
            SetState(TerrariaRaceWorldLockState.Inactive);
            return TerrariaRaceWorldLockResult.Failure(
                "Terraria.exe must be running before the Race package can become ready.");
        }

        using var sessionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, session.Lifetime);
        cancellationToken = sessionCancellation.Token;
        var requiredFeatures = new List<TerrariaFeature> { TerrariaFeature.RacePreparation };
        if ((target.Determinism.EnabledCapabilities & ~TerrariaSplit.Race.Determinism.RaceDeterminismProtocol.WorldLockCapability) != 0)
            requiredFeatures.Add(TerrariaFeature.RaceRandomControl);
        if (target.BossFailurePenaltyEnabled)
            requiredFeatures.Add(TerrariaFeature.RaceBossPenalty);
        TerrariaRaceWorldLockResult startupReady = await WaitForTerrariaStartupAsync(
            session,
            requiredFeatures,
            callerCancellation).ConfigureAwait(false);
        if (!startupReady.Succeeded)
        {
            SetState(TerrariaRaceWorldLockState.Inactive);
            return startupReady;
        }

        reportStage?.Invoke(TerrariaRaceWorldLockPreparationStage.PrepareMemoryControl);
        string pipeName = CreatePipeName(terraria.Id);
        string startCommand = BuildStartCommand(pipeName, Environment.ProcessId);
        string stagingDirectory;
        try
        {
            stagingDirectory = PrepareStagingDirectory(terraria.Id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetState(TerrariaRaceWorldLockState.Faulted);
            return TerrariaRaceWorldLockResult.Failure(
                "The Race hook staging directory could not be prepared: " + ex.Message,
                terraria.Id);
        }

        activeStagingDirectory = stagingDirectory;
        activePipeName = pipeName;
        activePackageDigest = target.Determinism.PackageDigest;
        try
        {
            activePayloadVersion = ReadPayloadVersion(stagingDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException)
        {
            TryDeleteDirectory(stagingDirectory);
            ClearActiveState();
            SetState(TerrariaRaceWorldLockState.Faulted);
            return TerrariaRaceWorldLockResult.Failure(
                "The Race hook payload version could not be read: " + ex.Message,
                terraria.Id);
        }
        Volatile.Write(ref lockedProcessId, terraria.Id);
        Volatile.Write(ref lockedProcessStartTimeUtcTicks, terraria.StartTime.ToUniversalTime().Ticks);
        SetState(TerrariaRaceWorldLockState.Injecting);
        TerrariaRaceWorldLockResult start = await RunInjectorWhenReadyAsync(
            terraria,
            Path.Combine(stagingDirectory, BootstrapFileName),
            startCommand,
            cancellationToken).ConfigureAwait(false);
        if (!start.Succeeded)
        {
            QueueStagingCleanup(terraria.Id, stagingDirectory);
            ClearActiveState();
            SetState(TerrariaRaceWorldLockState.Faulted);
            return start;
        }

        return await ConfigureAttachedHookAsync(
            terraria.Id, pipeName, lockKey, target, player, rejectionMessage,
            cancellationToken, reportStage, memoryControlReported: true).ConfigureAwait(false);
    }

    internal static string CreatePipeName(int processId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(processId);
        return $"TerrariaSplit.RaceHook.{processId}";
    }

    internal static string BuildStartCommand(string pipeName, int hostProcessId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(hostProcessId);
        return string.Join(
            '\n',
            "start",
            Convert.ToBase64String(Encoding.UTF8.GetBytes(pipeName)),
            hostProcessId.ToString(CultureInfo.InvariantCulture));
    }

    private async Task<TerrariaRaceWorldLockResult> RunInjectorAsync(
        int processId,
        string bootstrapPath,
        string command,
        CancellationToken cancellationToken)
    {
        string? missing = RequiredFiles(assetsDirectory).FirstOrDefault(path => !File.Exists(path));
        if (missing is not null)
        {
            return TerrariaRaceWorldLockResult.Failure(
                "Race hook component is missing: " + Path.GetFileName(missing),
                processId);
        }

        MemoryBridgeCommandResult commandResult = await bridgeClient.ExecuteAsync(
            MemoryBridgeCommands.Inject,
            InjectorTimeout,
            cancellationToken,
            processId.ToString(CultureInfo.InvariantCulture),
            bootstrapPath,
            command).ConfigureAwait(false);
        if (commandResult.TimedOut)
        {
            return TerrariaRaceWorldLockResult.Failure("The Race hook injector timed out.", processId);
        }
        if (commandResult.Succeeded)
        {
            return TerrariaRaceWorldLockResult.Success(processId);
        }

        return TerrariaRaceWorldLockResult.Failure(
            commandResult.FailureDetail("The Race hook injector failed."),
            processId);
    }

    private async Task<TerrariaRaceWorldLockResult> RunInjectorWhenReadyAsync(
        Process process,
        string bootstrapPath,
        string command,
        CancellationToken cancellationToken)
    {
        int processId = process.Id;
        DateTimeOffset deadline = DateTimeOffset.UtcNow + StartupReadinessTimeout;
        TerrariaRaceWorldLockResult lastResult;
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                process.Refresh();
                if (process.HasExited)
                {
                    return TerrariaRaceWorldLockResult.Failure(
                        "Terraria process running the Race hook exited before startup completed.",
                        processId);
                }
            }
            catch (InvalidOperationException)
            {
                return TerrariaRaceWorldLockResult.Failure(
                    "Terraria process running the Race hook exited before startup completed.",
                    processId);
            }

            lastResult = await RunInjectorAsync(
                processId,
                bootstrapPath,
                command,
                cancellationToken).ConfigureAwait(false);
            if (lastResult.Succeeded || !IsTransientStartupInjectionFailure(lastResult.Message))
            {
                return lastResult;
            }

            await Task.Delay(StartupInjectionRetryInterval, cancellationToken).ConfigureAwait(false);
        }
        while (DateTimeOffset.UtcNow < deadline);

        return TerrariaRaceWorldLockResult.Failure(
            "Terraria is still starting; the Race hook will retry.",
            processId);
    }

    internal static bool IsTransientStartupInjectionFailure(string message)
    {
        return message.Contains("bootstrap=0x80070015", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("payload=10", StringComparison.OrdinalIgnoreCase);
    }

    internal static async Task<TerrariaRaceWorldLockResult> WaitForTerrariaStartupAsync(
        TerrariaGameSession session,
        IReadOnlyCollection<TerrariaFeature> requiredFeatures,
        CancellationToken cancellationToken,
        Func<TerrariaGameSession, CancellationToken, Task<TerrariaMenuProfile>>? resolveProfile = null,
        Func<TerrariaProcessIdentity, CancellationToken, Task<TerrariaRuntimeMemoryLayout>>? resolveLayout = null,
        TimeProvider? timeProvider = null)
    {
        int processId = session.Identity.ProcessId;
        resolveProfile ??= TerrariaMenuProfile.ResolveSessionAsync;
        resolveLayout ??= (identity, token) => TerrariaRuntimeLayoutCache.Shared.GetAsync(identity, null, token);
        using var timeout = new CancellationTokenSource(StartupReadinessTimeout, timeProvider ?? TimeProvider.System);
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, session.Lifetime, timeout.Token);
        try
        {
            waiting.Token.ThrowIfCancellationRequested();
            TerrariaMenuProfile profile = await resolveProfile(session, waiting.Token).ConfigureAwait(false);
            waiting.Token.ThrowIfCancellationRequested();
            foreach (TerrariaFeature feature in requiredFeatures)
            {
                TerrariaFeatureMatch capability = TerrariaFeatureCatalog.Resolve(feature, profile.GameVersion);
                if (!capability.CanAttempt)
                    return TerrariaRaceWorldLockResult.Failure("Race startup is unavailable: " + capability.Diagnostic, processId);
            }
            TerrariaRuntimeMemoryLayout layout = await resolveLayout(session.Identity, waiting.Token).ConfigureAwait(false);
            waiting.Token.ThrowIfCancellationRequested();
            return layout.Readiness.EngineLoaded ? TerrariaRaceWorldLockResult.Success(processId)
                : TerrariaRaceWorldLockResult.Failure(StartupPendingMessage, processId);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return TerrariaRaceWorldLockResult.Failure(session.Lifetime.IsCancellationRequested
                ? SessionEndedMessage : StartupPendingMessage, processId);
        }
    }

    private static IEnumerable<string> RequiredFiles(string directory)
    {
        yield return Path.Combine(directory, BootstrapFileName);
        yield return Path.Combine(directory, PayloadFileName);
        yield return Path.Combine(directory, "0Harmony.dll");
        yield return Path.Combine(directory, "TerrariaSplit.Compatibility.dll");
        yield return Path.Combine(directory, "TerrariaSplit.Race.Determinism.dll");
        yield return Path.Combine(directory, "TerrariaSplit.Race.InGame.dll");
        yield return Path.Combine(directory, "terraria-compatibility.json");
    }

    private string PrepareStagingDirectory(int processId)
    {
        string root = Path.Combine(Path.GetTempPath(), "TerrariaSplit", "RaceHook");
        CleanupExitedProcessStagingDirectories(root);
        string directory = Path.Combine(root, $"{processId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        foreach (string source in RequiredFiles(assetsDirectory))
        {
            File.Copy(source, Path.Combine(directory, Path.GetFileName(source)), overwrite: false);
        }

        return directory;
    }

    protected override void QueueStagingCleanup(int processId, string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                using Process process = Process.GetProcessById(processId);
                process.WaitForExit();
            }
            catch (ArgumentException)
            {
            }
            catch (InvalidOperationException)
            {
            }
            catch (System.ComponentModel.Win32Exception)
            {
            }

            TryDeleteDirectory(directory);
        });
    }

    private static void CleanupExitedProcessStagingDirectories(string root)
    {
        if (!Directory.Exists(root))
        {
            return;
        }

        foreach (string directory in Directory.EnumerateDirectories(root))
        {
            string name = Path.GetFileName(directory);
            int separator = name.IndexOf('-');
            if (separator <= 0 ||
                !int.TryParse(name[..separator], NumberStyles.None, CultureInfo.InvariantCulture, out int processId))
            {
                continue;
            }

            Process? process = null;
            try
            {
                if (TryGetLiveProcess(processId, out process))
                {
                    process!.Dispose();
                    continue;
                }
            }
            catch (System.ComponentModel.Win32Exception)
            {
                process?.Dispose();
                continue;
            }

            process?.Dispose();

            TryDeleteDirectory(directory);
        }
    }

    private static void TryDeleteDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
