using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Reflection;
using System.Text;
using TerrariaSplit.Configuration;
using TerrariaSplit.Race.InGame;

namespace TerrariaSplit.Terraria;

internal sealed record TerrariaRaceWorldLockTarget(
    string WorldPath,
    int WorldId,
    Guid UniqueId,
    TerrariaRaceDeterminismConfiguration Determinism,
    TerrariaPlanteraBulbPlan PlanteraBulbPlan,
    bool EntryAllowed,
    bool BossFailurePenaltyEnabled,
    int BossPenaltyEnabledKinds,
    string BossPenaltySchedule);

internal sealed record TerrariaRaceInitialPlayerConfiguration(
    string PlayerName,
    string PlayerTemplateCode,
    string PlayerDifficulty);

internal sealed record TerrariaRaceDeterminismConfiguration(
    int ProtocolVersion,
    string EpochId,
    string EntropySeedBase64,
    string TerrariaCompatibilityId,
    int EnabledCapabilities,
    int ChancePolicyVersion,
    string PackageDigest);

internal sealed record TerrariaRaceWorldLockResult(
    bool Succeeded,
    string Message,
    int? ProcessId)
{
    public static TerrariaRaceWorldLockResult Success(int? processId = null, string message = "") =>
        new(true, message, processId);

    public static TerrariaRaceWorldLockResult Failure(string message, int? processId = null) =>
        new(false, message, processId);
}

internal sealed record TerrariaRaceMenuExchangeResult(
    bool Succeeded,
    string Message,
    int? ProcessId,
    RaceInGameAction[] Actions)
{
    public static TerrariaRaceMenuExchangeResult Success(
        int processId,
        RaceInGameAction[] actions) =>
        new(true, string.Empty, processId, actions ?? []);

    public static TerrariaRaceMenuExchangeResult Failure(
        string message,
        int? processId = null) =>
        new(false, message, processId, []);
}

internal enum TerrariaRaceWorldLockState
{
    Inactive,
    Injecting,
    Attached,
    Configuring,
    Active,
    Stopping,
    Faulted
}

internal enum TerrariaRaceWorldLockPreparationStage
{
    WaitForGame,
    PrepareMemoryControl,
    CreateRacePlayer,
    AlmostReady
}

internal enum TerrariaRaceMessageKind
{
    SplitCompleted,
    PlayerDied
}

internal interface ITerrariaRaceWorldLockService
{
    bool IsLocked { get; }

    event Action<TerrariaRaceWorldLockResult>? HealthFailed;

    Task<TerrariaRaceWorldLockResult> LockAsync(
        TerrariaRaceWorldLockTarget target,
        TerrariaRaceInitialPlayerConfiguration player,
        string rejectionMessage,
        CancellationToken cancellationToken = default,
        Action<TerrariaRaceWorldLockPreparationStage>? reportStage = null);

    Task<TerrariaRaceMenuExchangeResult> OpenRaceMenuAsync(
        RaceInGameSnapshot snapshot,
        CancellationToken cancellationToken = default);

    Task<TerrariaRaceMenuExchangeResult> ExchangeRaceMenuAsync(
        long knownRevision,
        RaceInGameSnapshot? snapshot,
        CancellationToken cancellationToken = default);

    Task<TerrariaRaceWorldLockResult> ShowInGameMessageAsync(
        string message,
        TerrariaRaceMessageKind kind,
        CancellationToken cancellationToken = default);

    Task<TerrariaRaceWorldLockResult> SettleBossPenaltyAsync(
        RaceBossPenaltyKind kinds,
        string packageDigest,
        long settlementId,
        CancellationToken cancellationToken = default);

    Task<TerrariaRaceWorldLockResult> CloseRaceMenuAsync(
        CancellationToken cancellationToken = default);

    Task<TerrariaRaceWorldLockResult> ResetDeterminismAsync(CancellationToken cancellationToken = default);

    Task<TerrariaRaceWorldLockResult> PrepareRestartAsync(CancellationToken cancellationToken = default);

    Task<TerrariaRaceWorldLockResult> ReturnToMainMenuAsync(CancellationToken cancellationToken = default);

    Task<TerrariaRaceWorldLockResult> StartRaceAsync(
        TimeSpan countdownDuration,
        string countdownFormat,
        CancellationToken cancellationToken = default);

    Task<TerrariaRaceWorldLockResult> UnlockAsync(CancellationToken cancellationToken = default);
}

internal abstract class TerrariaRaceWorldLockBase : ITerrariaRaceWorldLockService, IDisposable
{
    private static readonly TimeSpan PipeTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PlayerCreationPipeTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(1);
    protected static readonly TimeSpan StartupReadinessTimeout = TimeSpan.FromSeconds(20);
    internal const string SessionEndedMessage = "Terraria process running the Race hook exited or its session ended; waiting to reattach.";
    internal const string StartupPendingMessage = "Terraria is still starting; the Race hook will retry.";
    protected static readonly TimeSpan StartupInjectionRetryInterval = TimeSpan.FromMilliseconds(500);
    protected const string PayloadFileName = "TerrariaSplit.MemoryBridge.Payload.dll";
    private readonly SemaphoreSlim commandGate = new(1, 1);
    private CancellationTokenSource? heartbeatCancellation;
    protected string? activePipeName;
    protected string? activePackageDigest;
    protected string? activeStagingDirectory;
    protected string? activeLockKey;
    protected string? activePayloadVersion;
    private string? lastProvisionedLockKey;
    private string? lastProvisionedPlayerPath;
    protected int lockedProcessId;
    protected long lockedProcessStartTimeUtcTicks;
    private int menuActive;
    protected int worldLockConfigured;
    private int lifecycleState;
    private int healthFailurePublished;
    private bool disposed;

    public bool IsLocked => Volatile.Read(ref worldLockConfigured) != 0;

    internal TerrariaRaceWorldLockState State => (TerrariaRaceWorldLockState)Volatile.Read(ref lifecycleState);

    public event Action<TerrariaRaceWorldLockResult>? HealthFailed;

    public async Task<TerrariaRaceMenuExchangeResult> OpenRaceMenuAsync(
        RaceInGameSnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(snapshot);
        await commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            StopHeartbeat();
            TerrariaRaceWorldLockResult attached = await EnsureHookAttachedUnderGateAsync(cancellationToken)
                .ConfigureAwait(false);
            if (!attached.Succeeded || attached.ProcessId is not int processId || string.IsNullOrWhiteSpace(activePipeName))
            {
                return TerrariaRaceMenuExchangeResult.Failure(attached.Message, attached.ProcessId);
            }

            string command = "race-ui-open\n" + RaceInGameProtocol.EncodeSnapshot(snapshot);
            TerrariaRaceWorldLockResult opened = await SendPipeCommandAsync(
                processId,
                activePipeName,
                command,
                cancellationToken,
                PlayerCreationPipeTimeout).ConfigureAwait(false);
            if (!opened.Succeeded)
            {
                return TerrariaRaceMenuExchangeResult.Failure(opened.Message, processId);
            }

            RaceInGameAction[] actions = DecodeRaceMenuActions(opened.Message);
            Volatile.Write(ref menuActive, 1);
            Interlocked.Exchange(ref healthFailurePublished, 0);
            SetState(IsLocked ? TerrariaRaceWorldLockState.Active : TerrariaRaceWorldLockState.Attached);
            StartHeartbeat();
            return TerrariaRaceMenuExchangeResult.Success(processId, actions);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            int processId = Volatile.Read(ref lockedProcessId);
            if (processId > 0)
                _ = await FailLockTransitionAsync(processId, SessionEndedMessage).ConfigureAwait(false);
            else
                ClearActiveState();
            return TerrariaRaceMenuExchangeResult.Failure(SessionEndedMessage, processId > 0 ? processId : null);
        }
        catch (Exception ex) when (
            ex is IOException or
            InvalidDataException or
            InvalidOperationException or
            UnauthorizedAccessException or
            System.ComponentModel.Win32Exception)
        {
            return TerrariaRaceMenuExchangeResult.Failure(ex.Message, Volatile.Read(ref lockedProcessId));
        }
        finally
        {
            commandGate.Release();
        }
    }

    public async Task<TerrariaRaceMenuExchangeResult> ExchangeRaceMenuAsync(
        long knownRevision,
        RaceInGameSnapshot? snapshot,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        await commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            int processId = Volatile.Read(ref lockedProcessId);
            if (processId <= 0 || string.IsNullOrWhiteSpace(activePipeName))
            {
                return TerrariaRaceMenuExchangeResult.Failure("The Terraria Race menu is not attached.");
            }

            string command = "race-ui-exchange\n" +
                knownRevision.ToString(CultureInfo.InvariantCulture);
            if (snapshot is not null)
            {
                command += "\n" + RaceInGameProtocol.EncodeSnapshot(snapshot);
            }

            TerrariaRaceWorldLockResult exchanged = await SendPipeCommandAsync(
                processId,
                activePipeName,
                command,
                cancellationToken).ConfigureAwait(false);
            if (!exchanged.Succeeded)
            {
                return TerrariaRaceMenuExchangeResult.Failure(exchanged.Message, processId);
            }

            return TerrariaRaceMenuExchangeResult.Success(
                processId,
                DecodeRaceMenuActions(exchanged.Message));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            return TerrariaRaceMenuExchangeResult.Failure(ex.Message, Volatile.Read(ref lockedProcessId));
        }
        finally
        {
            commandGate.Release();
        }
    }

    public async Task<TerrariaRaceWorldLockResult> ShowInGameMessageAsync(
        string message,
        TerrariaRaceMessageKind kind,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return TerrariaRaceWorldLockResult.Failure("The Race game message is empty.");
        }

        byte[] messageBytes = Encoding.UTF8.GetBytes(message);
        if (messageBytes.Length > 1024)
        {
            return TerrariaRaceWorldLockResult.Failure("The Race game message is too long.");
        }

        await commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            int processId = Volatile.Read(ref lockedProcessId);
            if (processId <= 0 || string.IsNullOrWhiteSpace(activePipeName))
            {
                return TerrariaRaceWorldLockResult.Failure("The Terraria Race hook is not attached.");
            }

            string command = string.Join(
                '\n',
                "race-ui-message",
                ((int)kind).ToString(CultureInfo.InvariantCulture),
                Convert.ToBase64String(messageBytes));
            return await SendPipeCommandAsync(
                processId,
                activePipeName,
                command,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            commandGate.Release();
        }
    }

    public async Task<TerrariaRaceWorldLockResult> SettleBossPenaltyAsync(
        RaceBossPenaltyKind kinds,
        string packageDigest,
        long settlementId,
        CancellationToken cancellationToken = default)
    {
        if (!RaceBossPenalty.AreSupportedKinds(kinds) ||
            string.IsNullOrWhiteSpace(packageDigest) ||
            settlementId <= 0L)
        {
            return TerrariaRaceWorldLockResult.Failure("The Race boss settlement is invalid.");
        }

        await commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            int processId = Volatile.Read(ref lockedProcessId);
            if (processId <= 0 || string.IsNullOrWhiteSpace(activePipeName))
            {
                return TerrariaRaceWorldLockResult.Failure("The Terraria Race hook is not attached.");
            }

            string command = string.Join(
                '\n',
                "settle-race-boss",
                ((int)kinds).ToString(CultureInfo.InvariantCulture),
                packageDigest,
                settlementId.ToString(CultureInfo.InvariantCulture));
            var receipt = await SendPipeCommandAsync(
                processId,
                activePipeName,
                command,
                cancellationToken, TimeSpan.FromMilliseconds(1400)).ConfigureAwait(false);
            return receipt.Succeeded && receipt.Message != settlementId.ToString(CultureInfo.InvariantCulture)
                ? TerrariaRaceWorldLockResult.Failure("The boss settlement receipt did not match the request.", processId)
                : receipt;
        }
        finally
        {
            commandGate.Release();
        }
    }

    public async Task<TerrariaRaceWorldLockResult> CloseRaceMenuAsync(
        CancellationToken cancellationToken = default)
    {
        if (disposed)
        {
            return TerrariaRaceWorldLockResult.Success();
        }

        await commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            int processId = Volatile.Read(ref lockedProcessId);
            if (processId <= 0 || string.IsNullOrWhiteSpace(activePipeName))
            {
                Volatile.Write(ref menuActive, 0);
                return TerrariaRaceWorldLockResult.Success();
            }

            TerrariaRaceWorldLockResult closed = await SendPipeCommandAsync(
                processId,
                activePipeName,
                "race-ui-close",
                cancellationToken).ConfigureAwait(false);
            if (!closed.Succeeded)
            {
                return closed;
            }

            Volatile.Write(ref menuActive, 0);
            if (IsLocked)
            {
                return TerrariaRaceWorldLockResult.Success(processId);
            }

            StopHeartbeat();
            return await ShutdownActivePayloadAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            commandGate.Release();
        }
    }

    private static RaceInGameAction[] DecodeRaceMenuActions(string encoded)
    {
        return string.IsNullOrWhiteSpace(encoded)
            ? []
            : RaceInGameProtocol.DecodeActions(encoded);
    }

    public async Task<TerrariaRaceWorldLockResult> LockAsync(
        TerrariaRaceWorldLockTarget target,
        TerrariaRaceInitialPlayerConfiguration player,
        string rejectionMessage,
        CancellationToken cancellationToken = default,
        Action<TerrariaRaceWorldLockPreparationStage>? reportStage = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(player);
        if (string.IsNullOrWhiteSpace(target.WorldPath) ||
            string.IsNullOrWhiteSpace(player.PlayerName) ||
            string.IsNullOrWhiteSpace(rejectionMessage) ||
            string.IsNullOrWhiteSpace(target.Determinism.PackageDigest) ||
            target.PlanteraBulbPlan is null)
        {
            return TerrariaRaceWorldLockResult.Failure("The Race hook target or package is empty.");
        }

        await commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        CancellationToken callerCancellation = cancellationToken;
        bool transitionStarted = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            string lockKey = CreateLockKey(target, player, rejectionMessage);
            int currentProcessId = Volatile.Read(ref lockedProcessId);
            if (State == TerrariaRaceWorldLockState.Active &&
                currentProcessId > 0 &&
                string.Equals(activeLockKey, lockKey, StringComparison.Ordinal) &&
                TryGetLiveProcess(currentProcessId, out Process? currentProcess))
            {
                currentProcess!.Dispose();
                reportStage?.Invoke(TerrariaRaceWorldLockPreparationStage.AlmostReady);
                TerrariaRaceWorldLockResult currentStatus = await SendPipeCommandAsync(
                    currentProcessId,
                    activePipeName!,
                    "status",
                    cancellationToken).ConfigureAwait(false);
                if (currentStatus.Succeeded &&
                    string.Equals(currentStatus.Message, activePackageDigest, StringComparison.Ordinal))
                {
                    return TerrariaRaceWorldLockResult.Success(currentProcessId, currentStatus.Message);
                }
            }

            if (!IsLocked &&
                Volatile.Read(ref menuActive) != 0 &&
                currentProcessId > 0 &&
                !string.IsNullOrWhiteSpace(activePipeName) &&
                TryGetLiveProcess(currentProcessId, out Process? attachedProcess))
            {
                attachedProcess!.Dispose();
                StopHeartbeat();
                transitionStarted = true;
                return await ConfigureAttachedHookAsync(
                    currentProcessId,
                    activePipeName,
                    lockKey,
                    target,
                    player,
                    rejectionMessage,
                    cancellationToken,
                    reportStage).ConfigureAwait(false);
            }

            StopHeartbeat();
            transitionStarted = true;
            return await AttachAndConfigureAsync(target, player, rejectionMessage, lockKey, cancellationToken, reportStage)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            int processId = Volatile.Read(ref lockedProcessId);
            if (transitionStarted && processId > 0)
            {
                _ = await FailLockTransitionAsync(processId, "The Race hook transition was canceled.").ConfigureAwait(false);
            }
            else
            {
                ClearActiveState();
            }

            if (callerCancellation.IsCancellationRequested) throw;
            return TerrariaRaceWorldLockResult.Failure(SessionEndedMessage, processId > 0 ? processId : null);
        }
        catch (Exception ex)
        {
            int processId = Volatile.Read(ref lockedProcessId);
            if (transitionStarted && processId > 0)
            {
                return await FailLockTransitionAsync(
                    processId,
                    "The Race hook transition failed: " + ex.Message).ConfigureAwait(false);
            }

            ClearActiveState();
            SetState(TerrariaRaceWorldLockState.Faulted);
            return TerrariaRaceWorldLockResult.Failure("The Race hook transition failed: " + ex.Message);
        }
        finally
        {
            commandGate.Release();
        }
    }

    public async Task<TerrariaRaceWorldLockResult> UnlockAsync(CancellationToken cancellationToken = default)
    {
        if (disposed)
        {
            return TerrariaRaceWorldLockResult.Success();
        }

        await commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            StopHeartbeat();
            int attachedProcessId = Volatile.Read(ref lockedProcessId);
            if (attachedProcessId > 0 &&
                !string.IsNullOrWhiteSpace(activePipeName))
            {
                // A terminated game no longer owns a lock. Do not start a new
                // heartbeat for its dead pipe while the client is recovering.
                if (!TryGetLiveProcess(attachedProcessId, out Process? attached))
                {
                    attached?.Dispose();
                    QueueStagingCleanup(attachedProcessId, activeStagingDirectory);
                    ClearActiveState();
                    return TerrariaRaceWorldLockResult.Success(attachedProcessId);
                }
                attached!.Dispose();
                TerrariaRaceWorldLockResult unlocked = await SendPipeCommandAsync(
                    attachedProcessId,
                    activePipeName,
                    "unlock",
                    cancellationToken).ConfigureAwait(false);
                if (unlocked.Succeeded)
                {
                    activePackageDigest = null;
                    activeLockKey = null;
                    Volatile.Write(ref worldLockConfigured, 0);
                    SetState(TerrariaRaceWorldLockState.Attached);
                    StartHeartbeat();
                }
                else
                {
                    SetState(TerrariaRaceWorldLockState.Active);
                    StartHeartbeat();
                }

                return unlocked;
            }

            SetState(TerrariaRaceWorldLockState.Stopping);
            try
            {
                TerrariaRaceWorldLockResult result = await ShutdownActivePayloadAsync(cancellationToken).ConfigureAwait(false);
                if (!result.Succeeded && IsLocked)
                {
                    SetState(TerrariaRaceWorldLockState.Active);
                    StartHeartbeat();
                }

                return result;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                if (IsLocked)
                {
                    SetState(TerrariaRaceWorldLockState.Active);
                    StartHeartbeat();
                }

                throw;
            }
        }
        finally
        {
            commandGate.Release();
        }
    }

    public async Task<TerrariaRaceWorldLockResult> ResetDeterminismAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        await commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            StopHeartbeat();
            int processId = Volatile.Read(ref lockedProcessId);
            string? pipeName = activePipeName;
            string? digest = activePackageDigest;
            Process? process = null;
            if (processId <= 0 || string.IsNullOrWhiteSpace(pipeName) || string.IsNullOrWhiteSpace(digest))
            {
                SetState(TerrariaRaceWorldLockState.Faulted);
                return TerrariaRaceWorldLockResult.Failure("The Race hook is not active.", processId > 0 ? processId : null);
            }

            if (!TryGetLiveProcess(processId, out process))
            {
                process?.Dispose();
                ClearActiveState();
                SetState(TerrariaRaceWorldLockState.Faulted);
                return TerrariaRaceWorldLockResult.Failure("The Terraria process running the Race hook exited.", processId);
            }

            process!.Dispose();
            TerrariaRaceWorldLockResult reset = await SendPipeCommandAsync(
                processId,
                pipeName,
                "reset",
                cancellationToken).ConfigureAwait(false);
            if (!reset.Succeeded || !string.Equals(reset.Message, digest, StringComparison.Ordinal))
            {
                SetState(TerrariaRaceWorldLockState.Active);
                StartHeartbeat();
                return reset.Succeeded
                    ? TerrariaRaceWorldLockResult.Failure("The Race hook returned the wrong package digest after reset.", processId)
                    : reset;
            }

            Interlocked.Exchange(ref healthFailurePublished, 0);
            SetState(TerrariaRaceWorldLockState.Active);
            StartHeartbeat();
            return reset;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (IsLocked)
            {
                SetState(TerrariaRaceWorldLockState.Active);
                StartHeartbeat();
            }

            throw;
        }
        finally
        {
            commandGate.Release();
        }
    }

    public async Task<TerrariaRaceWorldLockResult> PrepareRestartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        await commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            StopHeartbeat();
            int processId = Volatile.Read(ref lockedProcessId);
            string? pipeName = activePipeName;
            Process? process = null;
            if (processId <= 0 || string.IsNullOrWhiteSpace(pipeName))
            {
                SetState(TerrariaRaceWorldLockState.Faulted);
                return TerrariaRaceWorldLockResult.Failure(
                    "The Race hook is not active.",
                    processId > 0 ? processId : null);
            }

            if (!TryGetLiveProcess(processId, out process))
            {
                process?.Dispose();
                ClearActiveState();
                SetState(TerrariaRaceWorldLockState.Faulted);
                return TerrariaRaceWorldLockResult.Failure(
                    "The Terraria process running the Race hook exited.",
                    processId);
            }

            process!.Dispose();
            TerrariaRaceWorldLockResult prepared = await SendPipeCommandAsync(
                processId,
                pipeName,
                "prepare-restart",
                cancellationToken,
                PlayerCreationPipeTimeout).ConfigureAwait(false);
            SetState(TerrariaRaceWorldLockState.Active);
            StartHeartbeat();
            if (!prepared.Succeeded)
            {
                return prepared;
            }

            activeLockKey = null;
            lastProvisionedLockKey = null;
            lastProvisionedPlayerPath = null;
            Interlocked.Exchange(ref healthFailurePublished, 0);
            return prepared;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (IsLocked)
            {
                SetState(TerrariaRaceWorldLockState.Active);
                StartHeartbeat();
            }

            throw;
        }
        finally
        {
            commandGate.Release();
        }
    }

    public Task<TerrariaRaceWorldLockResult> ReturnToMainMenuAsync(CancellationToken cancellationToken = default)
    {
        return SendLifecycleCommandAsync(() => "return-menu", clearProvisionedPlayer: false, cancellationToken);
    }

    public Task<TerrariaRaceWorldLockResult> StartRaceAsync(
        TimeSpan countdownDuration,
        string countdownFormat,
        CancellationToken cancellationToken = default)
    {
        long received = Stopwatch.GetTimestamp();
        string StartCommand()
        {
            TimeSpan remaining = countdownDuration - Stopwatch.GetElapsedTime(received);
            return BuildStartRaceCommand(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero, countdownFormat);
        }
        return SendLifecycleCommandAsync(StartCommand, clearProvisionedPlayer: false, cancellationToken);
    }

    internal static string BuildStartRaceCommand(TimeSpan countdownDuration, string countdownFormat)
    {
        return string.Join(
            '\n',
            "start-race",
            checked((long)countdownDuration.TotalMilliseconds).ToString(CultureInfo.InvariantCulture),
            Convert.ToBase64String(Encoding.UTF8.GetBytes(countdownFormat)));
    }

    private async Task<TerrariaRaceWorldLockResult> SendLifecycleCommandAsync(
        Func<string> command,
        bool clearProvisionedPlayer,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        await commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            StopHeartbeat();
            int processId = Volatile.Read(ref lockedProcessId);
            string? pipeName = activePipeName;
            if (processId <= 0 || string.IsNullOrWhiteSpace(pipeName))
            {
                SetState(TerrariaRaceWorldLockState.Faulted);
                return TerrariaRaceWorldLockResult.Failure("The Race hook is not active.", processId > 0 ? processId : null);
            }

            if (!TryGetLiveProcess(processId, out Process? process))
            {
                process?.Dispose();
                ClearActiveState();
                SetState(TerrariaRaceWorldLockState.Faulted);
                return TerrariaRaceWorldLockResult.Failure("The Terraria process running the Race hook exited.", processId);
            }

            process!.Dispose();
            TerrariaRaceWorldLockResult result = await SendPipeCommandAsync(
                processId,
                pipeName,
                command(),
                cancellationToken,
                PlayerCreationPipeTimeout).ConfigureAwait(false);
            SetState(TerrariaRaceWorldLockState.Active);
            StartHeartbeat();
            if (!result.Succeeded)
            {
                return result;
            }

            activeLockKey = null;
            if (clearProvisionedPlayer)
            {
                lastProvisionedLockKey = null;
                lastProvisionedPlayerPath = null;
            }

            Interlocked.Exchange(ref healthFailurePublished, 0);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (IsLocked)
            {
                SetState(TerrariaRaceWorldLockState.Active);
                StartHeartbeat();
            }

            throw;
        }
        finally
        {
            commandGate.Release();
        }
    }

    protected async Task<TerrariaRaceWorldLockResult> ConfigureAttachedHookAsync(
        int processId,
        string pipeName,
        string lockKey,
        TerrariaRaceWorldLockTarget target,
        TerrariaRaceInitialPlayerConfiguration player,
        string rejectionMessage,
        CancellationToken cancellationToken,
        Action<TerrariaRaceWorldLockPreparationStage>? reportStage,
        bool memoryControlReported = false)
    {
        if (!memoryControlReported)
        {
            reportStage?.Invoke(TerrariaRaceWorldLockPreparationStage.PrepareMemoryControl);
        }
        SetState(TerrariaRaceWorldLockState.Configuring);
        activePackageDigest = target.Determinism.PackageDigest;
        TerrariaRaceWorldLockResult version = await SendPipeCommandAsync(
            processId,
            pipeName,
            "version",
            cancellationToken).ConfigureAwait(false);
        if (!version.Succeeded ||
            !string.Equals(version.Message, activePayloadVersion, StringComparison.Ordinal))
        {
            return await FailLockTransitionAsync(
                processId,
                "A different Race hook payload is already loaded. Restart Terraria before continuing.")
                .ConfigureAwait(false);
        }

        reportStage?.Invoke(TerrariaRaceWorldLockPreparationStage.CreateRacePlayer);
        TerrariaRaceWorldLockResult createdPlayer;
        if (string.Equals(lastProvisionedLockKey, lockKey, StringComparison.Ordinal) &&
            !string.IsNullOrWhiteSpace(lastProvisionedPlayerPath) &&
            File.Exists(lastProvisionedPlayerPath))
        {
            createdPlayer = TerrariaRaceWorldLockResult.Success(processId, lastProvisionedPlayerPath);
        }
        else
        {
            createdPlayer = await CreatePlayerWhenReadyAsync(
                processId,
                pipeName,
                BuildCreatePlayerCommand(player),
                cancellationToken).ConfigureAwait(false);
            if (createdPlayer.Succeeded && !string.IsNullOrWhiteSpace(createdPlayer.Message))
            {
                lastProvisionedLockKey = lockKey;
                lastProvisionedPlayerPath = Path.GetFullPath(createdPlayer.Message);
            }
        }

        if (!createdPlayer.Succeeded || string.IsNullOrWhiteSpace(createdPlayer.Message))
        {
            string message = createdPlayer.Succeeded
                ? "The Race hook did not return the created player path."
                : createdPlayer.Message;
            return await FailLockTransitionAsync(processId, message).ConfigureAwait(false);
        }

        reportStage?.Invoke(TerrariaRaceWorldLockPreparationStage.AlmostReady);
        TerrariaRaceWorldLockResult configured = await SendPipeCommandAsync(
            processId,
            pipeName,
            BuildLockCommand(target, createdPlayer.Message, rejectionMessage),
            cancellationToken).ConfigureAwait(false);
        if (!configured.Succeeded ||
            !string.Equals(configured.Message, activePackageDigest, StringComparison.Ordinal))
        {
            string message = configured.Succeeded
                ? "The Race hook returned the wrong package digest."
                : configured.Message;
            return await FailLockTransitionAsync(processId, message).ConfigureAwait(false);
        }

        TerrariaRaceWorldLockResult status = await SendPipeCommandAsync(
            processId,
            pipeName,
            "status",
            cancellationToken).ConfigureAwait(false);
        if (!status.Succeeded ||
            !string.Equals(status.Message, activePackageDigest, StringComparison.Ordinal))
        {
            string message = status.Succeeded
                ? "The Race hook handshake digest did not match."
                : status.Message;
            return await FailLockTransitionAsync(processId, message).ConfigureAwait(false);
        }

        activeLockKey = lockKey;
        Volatile.Write(ref worldLockConfigured, 1);
        Interlocked.Exchange(ref healthFailurePublished, 0);
        SetState(TerrariaRaceWorldLockState.Active);
        StartHeartbeat();
        return TerrariaRaceWorldLockResult.Success(processId, status.Message);
    }

    internal static string BuildCreatePlayerCommand(TerrariaRaceInitialPlayerConfiguration player)
    {
        return string.Join(
            '\n',
            "create-player",
            Convert.ToBase64String(Encoding.UTF8.GetBytes(player.PlayerName.Trim())),
            Convert.ToBase64String(Encoding.UTF8.GetBytes(player.PlayerTemplateCode ?? string.Empty)),
            AutoCreatePlayerDifficulty.Normalize(player.PlayerDifficulty));
    }

    internal static string BuildLockCommand(
        TerrariaRaceWorldLockTarget target,
        string playerPath,
        string rejectionMessage)
    {
        string fullPath = Path.GetFullPath(target.WorldPath);
        string path = Convert.ToBase64String(Encoding.UTF8.GetBytes(fullPath));
        string player = Convert.ToBase64String(Encoding.UTF8.GetBytes(playerPath));
        string message = Convert.ToBase64String(Encoding.UTF8.GetBytes(rejectionMessage));
        return string.Join(
            '\n',
            "configure",
            path,
            target.WorldId.ToString(CultureInfo.InvariantCulture),
            target.UniqueId.ToString("D"),
            player,
            message,
            target.Determinism.ProtocolVersion.ToString(CultureInfo.InvariantCulture),
            target.Determinism.EpochId,
            target.Determinism.EntropySeedBase64,
            Convert.ToBase64String(Encoding.UTF8.GetBytes(target.Determinism.TerrariaCompatibilityId)),
            target.Determinism.EnabledCapabilities.ToString(CultureInfo.InvariantCulture),
            target.Determinism.ChancePolicyVersion.ToString(CultureInfo.InvariantCulture),
            target.PlanteraBulbPlan.Encode(),
            target.EntryAllowed ? "1" : "0",
            target.BossFailurePenaltyEnabled ? "1" : "0",
            RaceBossPenalty.NormalizeEnabledKinds(target.BossPenaltyEnabledKinds)
                .ToString(CultureInfo.InvariantCulture),
            target.BossPenaltySchedule,
            target.Determinism.PackageDigest);
    }

    public void Dispose()
    {
        disposed = true;
        StopHeartbeat();
    }

    protected void StartHeartbeat()
    {
        StopHeartbeat();
        var cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;
        heartbeatCancellation = cancellation;
        if (disposed) StopHeartbeat();
        else _ = RunHeartbeatAsync(token);
    }

    protected void StopHeartbeat()
    {
        CancellationTokenSource? cancellation = Interlocked.Exchange(ref heartbeatCancellation, null);
        cancellation?.Cancel();
        cancellation?.Dispose();
    }

    private async Task RunHeartbeatAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(HeartbeatInterval, cancellationToken).ConfigureAwait(false);
                await commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                TerrariaRaceWorldLockResult status;
                try
                {
                    int processId = Volatile.Read(ref lockedProcessId);
                    string? pipeName = activePipeName;
                    string? digest = activePackageDigest;
                    bool locked = IsLocked;
                    Process? process = null;
                    if (processId <= 0 || string.IsNullOrWhiteSpace(pipeName) ||
                        !TryGetLiveProcess(processId, out process))
                    {
                        process?.Dispose();
                        status = TerrariaRaceWorldLockResult.Failure(
                            "The Terraria process running the Race hook exited.",
                            processId > 0 ? processId : null);
                    }
                    else
                    {
                        process!.Dispose();
                        status = await SendPipeCommandAsync(
                            processId,
                            pipeName,
                            locked ? "status" : "hook-status",
                            cancellationToken).ConfigureAwait(false);
                        string? expected = locked ? digest : activePayloadVersion;
                        if (status.Succeeded && !string.Equals(status.Message, expected, StringComparison.Ordinal))
                        {
                            status = TerrariaRaceWorldLockResult.Failure(
                                "The Race hook heartbeat returned the wrong identity.",
                                processId);
                        }
                    }
                }
                finally
                {
                    commandGate.Release();
                }

                if (!status.Succeeded && !cancellationToken.IsCancellationRequested)
                {
                    PublishHealthFailure(status);
                    return;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    private void PublishHealthFailure(TerrariaRaceWorldLockResult failure)
    {
        SetState(TerrariaRaceWorldLockState.Faulted);
        if (Interlocked.Exchange(ref healthFailurePublished, 1) == 0)
        {
            HealthFailed?.Invoke(failure);
        }
    }

    protected async Task<TerrariaRaceWorldLockResult> ShutdownActivePayloadAsync(CancellationToken cancellationToken)
    {
        int processId = Volatile.Read(ref lockedProcessId);
        string? pipeName = activePipeName;
        if (processId <= 0 || string.IsNullOrWhiteSpace(pipeName))
        {
            ClearActiveState();
            return TerrariaRaceWorldLockResult.Success(processId > 0 ? processId : null);
        }

        Process? process = null;
        if (!TryGetLiveProcess(processId, out process))
        {
            process?.Dispose();
            QueueStagingCleanup(processId, activeStagingDirectory);
            ClearActiveState();
            return TerrariaRaceWorldLockResult.Success(processId);
        }

        process!.Dispose();
        TerrariaRaceWorldLockResult result = await SendPipeCommandAsync(
            processId,
            pipeName,
            "shutdown",
            cancellationToken).ConfigureAwait(false);
        if (result.Succeeded)
        {
            QueueStagingCleanup(processId, activeStagingDirectory);
            ClearActiveState();
        }

        return result;
    }

    protected void ClearActiveState()
    {
        activePipeName = null;
        activePackageDigest = null;
        activeStagingDirectory = null;
        activeLockKey = null;
        activePayloadVersion = null;
        Volatile.Write(ref menuActive, 0);
        Volatile.Write(ref worldLockConfigured, 0);
        Volatile.Write(ref lockedProcessId, 0);
        Volatile.Write(ref lockedProcessStartTimeUtcTicks, 0);
        SetState(TerrariaRaceWorldLockState.Inactive);
    }

    protected async Task<TerrariaRaceWorldLockResult> FailLockTransitionAsync(int processId, string message)
    {
        string? stagingDirectory = activeStagingDirectory;
        try
        {
            _ = await ShutdownActivePayloadAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
        }

        QueueStagingCleanup(processId, stagingDirectory);
        ClearActiveState();
        SetState(TerrariaRaceWorldLockState.Faulted);
        return TerrariaRaceWorldLockResult.Failure(message, processId);
    }

    private static string CreateLockKey(
        TerrariaRaceWorldLockTarget target,
        TerrariaRaceInitialPlayerConfiguration player,
        string rejectionMessage)
    {
        return string.Join(
            "\n",
            Path.GetFullPath(target.WorldPath),
            target.WorldId.ToString(CultureInfo.InvariantCulture),
            target.UniqueId.ToString("D"),
            target.Determinism.PackageDigest,
            target.PlanteraBulbPlan.CreateDigest(),
            target.EntryAllowed ? "1" : "0",
            target.BossFailurePenaltyEnabled ? "1" : "0",
            RaceBossPenalty.NormalizeEnabledKinds(target.BossPenaltyEnabledKinds)
                .ToString(CultureInfo.InvariantCulture),
            target.BossPenaltySchedule,
            player.PlayerName.Trim(),
            player.PlayerTemplateCode ?? string.Empty,
            AutoCreatePlayerDifficulty.Normalize(player.PlayerDifficulty),
            rejectionMessage);
    }

    protected static string ReadPayloadVersion(string stagingDirectory)
    {
        Version? version = AssemblyName.GetAssemblyName(Path.Combine(stagingDirectory, PayloadFileName)).Version;
        return version?.ToString() ?? string.Empty;
    }

    protected void SetState(TerrariaRaceWorldLockState state)
    {
        Volatile.Write(ref lifecycleState, (int)state);
    }

    protected async Task<TerrariaRaceWorldLockResult> SendPipeCommandAsync(
        int processId,
        string pipeName,
        string command,
        CancellationToken cancellationToken,
        TimeSpan? commandTimeout = null)
    {
        long expectedStartTime = Volatile.Read(ref lockedProcessStartTimeUtcTicks);
        if (expectedStartTime != 0 && processId == Volatile.Read(ref lockedProcessId))
        {
            try
            {
                using Process target = Process.GetProcessById(processId);
                if (target.HasExited || target.StartTime.ToUniversalTime().Ticks != expectedStartTime)
                    return TerrariaRaceWorldLockResult.Failure(SessionEndedMessage, processId);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
            {
                return TerrariaRaceWorldLockResult.Failure(SessionEndedMessage + " " + ex.Message, processId);
            }
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(commandTimeout ?? PipeTimeout);
        try
        {
            await using var pipe = new NamedPipeClientStream(
                ".",
                pipeName,
                PipeDirection.InOut,
                PipeOptions.Asynchronous);
            await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true)
            {
                AutoFlush = true
            };
            using var reader = new StreamReader(pipe, new UTF8Encoding(false), leaveOpen: true);
            string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(command));
            await writer.WriteLineAsync(encoded.AsMemory(), timeout.Token).ConfigureAwait(false);
            string? response = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(response))
            {
                return TerrariaRaceWorldLockResult.Failure("The Race hook returned an empty response.", processId);
            }

            int separator = response.IndexOf('|');
            if (separator <= 0 ||
                !int.TryParse(response[..separator], NumberStyles.Integer, CultureInfo.InvariantCulture, out int code))
            {
                return TerrariaRaceWorldLockResult.Failure("The Race hook returned an invalid response.", processId);
            }

            string message;
            try
            {
                message = Encoding.UTF8.GetString(Convert.FromBase64String(response[(separator + 1)..]));
            }
            catch (FormatException)
            {
                return TerrariaRaceWorldLockResult.Failure("The Race hook response was not valid UTF-8 data.", processId);
            }

            return code == 0
                ? TerrariaRaceWorldLockResult.Success(processId, message)
                : TerrariaRaceWorldLockResult.Failure(
                    string.IsNullOrWhiteSpace(message) ? $"The Race hook rejected command {code}." : message,
                    processId);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return TerrariaRaceWorldLockResult.Failure("The Race hook pipe timed out.", processId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return TerrariaRaceWorldLockResult.Failure(ex.Message, processId);
        }
    }

    private async Task<TerrariaRaceWorldLockResult> CreatePlayerWhenReadyAsync(
        int processId,
        string pipeName,
        string command,
        CancellationToken cancellationToken)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + StartupReadinessTimeout;
        do
        {
            TerrariaRaceWorldLockResult result = await SendPipeCommandAsync(
                processId,
                pipeName,
                command,
                cancellationToken,
                PlayerCreationPipeTimeout).ConfigureAwait(false);
            if (result.Succeeded ||
                !result.Message.Contains(
                    "Terraria is still starting; Race player creation will retry.",
                    StringComparison.OrdinalIgnoreCase))
            {
                return result;
            }

            await Task.Delay(StartupInjectionRetryInterval, cancellationToken).ConfigureAwait(false);
        }
        while (DateTimeOffset.UtcNow < deadline);

        return TerrariaRaceWorldLockResult.Failure(
            "Terraria is still starting; the Race hook will retry.",
            processId);
    }

    protected abstract Task<TerrariaRaceWorldLockResult> EnsureHookAttachedUnderGateAsync(
        CancellationToken cancellationToken);

    protected abstract Task<TerrariaRaceWorldLockResult> AttachAndConfigureAsync(
        TerrariaRaceWorldLockTarget target,
        TerrariaRaceInitialPlayerConfiguration player,
        string rejectionMessage,
        string lockKey,
        CancellationToken cancellationToken,
        Action<TerrariaRaceWorldLockPreparationStage>? reportStage);

    protected virtual void QueueStagingCleanup(int processId, string? directory)
    {
    }

    protected static bool TryGetLiveProcess(int processId, out Process? process)
    {
        process = null;
        try
        {
            process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            process?.Dispose();
            process = null;
            return false;
        }
        catch (InvalidOperationException)
        {
            process?.Dispose();
            process = null;
            return false;
        }
    }

}
