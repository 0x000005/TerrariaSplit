using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using TerrariaSplit.Compatibility;
using TerrariaSplit.Race.Contracts;

namespace TerrariaSplit.Race.Client;

public sealed class RaceClientSession : IAsyncDisposable, IRaceProgressSession
{
    private const long MaximumWorldFileLength = 128L * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };
    private static readonly TimeSpan DisposeConnectionTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan HubConnectTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan HubInvokeTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan[] UploadRetryDelays =
    [
        TimeSpan.FromSeconds(1),
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(8)
    ];
    private readonly HttpClient httpClient;
    private readonly ILoggerFactory loggerFactory;
    private readonly ILogger logger;
    private readonly Func<TimeSpan, CancellationToken, Task> uploadDelayAsync;
    private readonly string? declaredCompatibilityId;
    private HubConnection? connection;
    private readonly object snapshotGate = new();
    private volatile RaceRoomState? state;
    private string serverUrl = string.Empty;
    private string lastPackageRevision = string.Empty;
    private string roomCompatibilityId = string.Empty;
    private volatile ClockSample? serverClock;

    private sealed record ClockSample(DateTimeOffset ServerTime, long Timestamp);

    public DateTimeOffset ServerUtcNow => serverClock is { } sample
        ? sample.ServerTime + TimeProvider.System.GetElapsedTime(sample.Timestamp)
        : DateTimeOffset.UtcNow;

    private async Task CalibrateClockAsync(HubConnection source)
    {
        string? id = source.ConnectionId;
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        var clock = TimeProvider.System;
        TimeSpan best = TimeSpan.MaxValue;
        try
        {
            for (int i = 0; i < 3; i++)
            {
                long before = clock.GetTimestamp();
                var utc = await source.InvokeAsync<DateTimeOffset>("GetServerTime", budget.Token).ConfigureAwait(false);
                long after = clock.GetTimestamp();
                if (!ReferenceEquals(source, connection) || id != source.ConnectionId) return;
                var elapsed = clock.GetElapsedTime(before, after);
                if (elapsed >= best) continue;
                best = elapsed;
                serverClock = new(utc, before + (after - before) / 2);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or IOException or
            OperationCanceledException or TimeoutException or HubException or JsonException)
        {
            logger.LogDebug(ex, "Race clock synchronization unavailable.");
        }
    }

    public RaceClientSession(ILoggerFactory? loggerFactory = null)
        : this(
            new HttpClient(),
            string.Empty,
            static (delay, cancellationToken) => Task.Delay(delay, cancellationToken), loggerFactory)
    {
    }

    public RaceClientSession(TerrariaRacePlatform terrariaPlatform, ILoggerFactory? loggerFactory = null)
        : this(
            new HttpClient(),
            string.Empty,
            static (delay, cancellationToken) => Task.Delay(delay, cancellationToken),
            loggerFactory,
            RaceTerrariaCompatibility.ForPlatform(terrariaPlatform))
    {
    }

    internal RaceClientSession(
        HttpClient httpClient,
        string serverUrl,
        Func<TimeSpan, CancellationToken, Task> uploadDelayAsync,
        ILoggerFactory? loggerFactory = null,
        string? declaredCompatibilityId = null)
    {
        this.httpClient = httpClient;
        this.loggerFactory = loggerFactory ?? NullLoggerFactory.Instance;
        logger = this.loggerFactory.CreateLogger<RaceClientSession>();
        this.serverUrl = serverUrl.TrimEnd('/');
        this.uploadDelayAsync = uploadDelayAsync;
        this.declaredCompatibilityId = declaredCompatibilityId;
    }

    public event EventHandler? ConnectionStatusChanged;

    public event EventHandler<RacePackageChanged>? PackageChanged;

    public event EventHandler<RaceRosterChanged>? RosterChanged;

    public event EventHandler<RaceProgressChanged>? ProgressChanged;

    public event EventHandler<RaceGroupCompleted>? GroupCompleted;

    public event EventHandler<RacePlayerDied>? PlayerDied;

    public event EventHandler<RacePlayerProgressReset>? PlayerProgressReset;

    public event EventHandler<RaceRoomResumeFailed>? RoomResumeFailed;

    public RaceRoomState? State => state;

    public RaceServerConnectionStatus ConnectionStatus { get; private set; } = RaceServerConnectionStatus.Disconnected;

    public bool IsConnected => connection?.State == HubConnectionState.Connected;

    public bool IsInRoom => state is not null;

    public string? RoomCode => state?.RoomCode;

    public string? Nickname { get; private set; }

    public async Task ConnectAsync(string baseServerUrl, CancellationToken cancellationToken = default)
    {
        string normalized = NormalizeServerUrl(baseServerUrl);
        if (connection is not null && string.Equals(serverUrl, normalized, StringComparison.OrdinalIgnoreCase))
        {
            if (connection.State != HubConnectionState.Connected)
            {
                SetConnectionStatus(RaceServerConnectionStatus.Connecting);
                try
                {
                    await StartConnectionAsync(connection, cancellationToken);
                    _ = CalibrateClockAsync(connection);
                    SetConnectionStatus(RaceServerConnectionStatus.Connected);
                }
                catch
                {
                    SetConnectionStatus(RaceServerConnectionStatus.ConnectionFailed);
                    throw;
                }
            }

            return;
        }

        if (connection is HubConnection previousConnection)
        {
            connection = null;
            await previousConnection.DisposeAsync();
            SetConnectionStatus(RaceServerConnectionStatus.Disconnected);
        }

        serverUrl = normalized;
        var connectionBuilder = new HubConnectionBuilder()
            .WithUrl(CombineHubUrl(normalized))
            .WithAutomaticReconnect(RaceReconnectRetryPolicy.Instance);
        connectionBuilder.Services.AddSingleton(loggerFactory);
        HubConnection nextConnection = connectionBuilder.Build();
        nextConnection.On<RacePackageChanged>(
            "RacePackageChanged",
            update => ApplyPackageChanged(nextConnection, update));
        nextConnection.On<RaceRosterChanged>(
            "RaceRosterChanged",
            update => ApplyRosterChanged(nextConnection, update));
        nextConnection.On<RaceProgressChanged>(
            "RaceProgressChanged",
            update => ApplyProgressChanged(nextConnection, update));
        nextConnection.On<RaceGroupCompleted>(
            "RaceGroupCompleted",
            update => ApplyGroupCompleted(nextConnection, update));
        nextConnection.On<RacePlayerDied>(
            "RacePlayerDied",
            update => ApplyPlayerDied(nextConnection, update));
        nextConnection.On<RacePlayerProgressReset>(
            "RacePlayerProgressReset",
            update => ApplyPlayerProgressReset(nextConnection, update));
        nextConnection.Reconnecting += exception => HandleReconnectingAsync(nextConnection, exception);
        nextConnection.Reconnected += connectionId => ResumeRoomAfterReconnectAsync(nextConnection, connectionId);
        nextConnection.Closed += exception => HandleConnectionClosedAsync(nextConnection, exception);
        connection = nextConnection;
        serverClock = null;
        SetConnectionStatus(RaceServerConnectionStatus.Connecting);
        try
        {
            await StartConnectionAsync(nextConnection, cancellationToken);
            _ = CalibrateClockAsync(nextConnection);
            SetConnectionStatus(RaceServerConnectionStatus.Connected);
        }
        catch
        {
            SetConnectionStatus(RaceServerConnectionStatus.ConnectionFailed);
            throw;
        }
    }

    public async Task<RaceOperationResult<RaceRoomState>> CreateRoomAsync(
        string baseServerUrl,
        RaceRoomCreateRequest request,
        CancellationToken cancellationToken = default)
    {
        request = request with
        {
            TerrariaCompatibilityId = declaredCompatibilityId ?? request.TerrariaCompatibilityId
        };
        if (!RaceTerrariaCompatibility.IsSupported(request.TerrariaCompatibilityId))
        {
            return UnsupportedCompatibilityFailure();
        }

        await ConnectAsync(baseServerUrl, cancellationToken);
        RaceOperationResult<RaceRoomState> result = await InvokeAsync<RaceRoomCreateRequest>(
            "CreateRoom",
            request,
            cancellationToken);
        if (result.Succeeded && result.Value is RaceRoomState next)
        {
            Nickname = request.Nickname.Trim();
            roomCompatibilityId = request.TerrariaCompatibilityId;
            ApplyRoster(next, RaceRoomStateUpdateKind.RoomCreated, request.Nickname);
        }

        return result;
    }

    public async Task<RaceOperationResult<RaceRoomState>> JoinRoomAsync(
        string baseServerUrl,
        RaceRoomJoinRequest request,
        CancellationToken cancellationToken = default)
    {
        request = request with
        {
            TerrariaCompatibilityId = declaredCompatibilityId ?? request.TerrariaCompatibilityId
        };
        if (!RaceTerrariaCompatibility.IsSupported(request.TerrariaCompatibilityId))
        {
            return UnsupportedCompatibilityFailure();
        }

        string roomCode = request.RoomCode.Trim();
        if (!RaceRoomCodeRules.IsValid(roomCode))
        {
            return RaceOperationResult<RaceRoomState>.Failure(
                "invalid_request",
                "Room code must be four digits.");
        }

        request = request with { RoomCode = roomCode };
        await ConnectAsync(baseServerUrl, cancellationToken);
        RaceOperationResult<RaceRoomState> result = await InvokeAsync<RaceRoomJoinRequest>(
            "JoinRoom",
            request,
            cancellationToken);
        bool resumedExistingPlayer = false;
        if (!result.Succeeded &&
            string.Equals(result.ErrorCode, "nickname_taken", StringComparison.OrdinalIgnoreCase))
        {
            RaceOperationResult<RaceRoomState> resumed = await InvokeResumeRoomAsync(
                request.RoomCode,
                request.Nickname,
                request.TerrariaCompatibilityId,
                cancellationToken);
            if (resumed.Succeeded)
            {
                result = resumed;
                resumedExistingPlayer = true;
            }
        }

        if (result.Succeeded && result.Value is RaceRoomState next)
        {
            Nickname = request.Nickname.Trim();
            roomCompatibilityId = request.TerrariaCompatibilityId;
            RaceRoomStateUpdateKind updateKind = resumedExistingPlayer
                ? RaceRoomStateUpdateKind.RoomResumed
                : RaceRoomStateUpdateKind.PlayerJoined;
            ApplyStateAfterJoin(next, request.Nickname, updateKind);
        }

        return result;
    }

    public async Task<RaceOperationResult<RaceRoomState>> UploadWorldFileAsync(
        string worldPath,
        RaceRoutePayload route,
        RaceWorldSettings worldSettings,
        RaceSeedAssignment? seed,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetIdentity(out string roomCode, out string nickname, out RaceOperationResult<RaceRoomState> failure))
        {
            return failure;
        }

        return await UploadWorldFileWithRetriesAsync(
            roomCode,
            nickname,
            worldPath,
            route,
            worldSettings,
            seed,
            progress,
            cancellationToken);
    }

    internal async Task<RaceOperationResult<RaceRoomState>> UploadWorldFileWithRetriesAsync(
        string roomCode,
        string nickname,
        string worldPath,
        RaceRoutePayload route,
        RaceWorldSettings worldSettings,
        RaceSeedAssignment? seed,
        IProgress<int>? progress,
        CancellationToken cancellationToken)
    {
        if (!RaceWorldFileValidator.IsValidWorldFilePath(worldPath))
        {
            return RaceOperationResult<RaceRoomState>.Failure(
                "world_upload_required",
                "A valid world file is required.");
        }

        string uploadOperationId = Guid.NewGuid().ToString(RaceWorldUploadProtocol.OperationIdFormat);
        string? instanceId = state?.InstanceId;
        RaceOperationResult<RaceRoomState>? lastResult = null;
        for (int attempt = 0; attempt <= UploadRetryDelays.Length; attempt++)
        {
            progress?.Report(0);
            try
            {
                RaceOperationResult<RaceRoomState> result = await UploadWorldFileOnceAsync(
                    roomCode,
                    nickname,
                    worldPath,
                    route,
                    worldSettings,
                    seed,
                    uploadOperationId,
                    instanceId,
                    progress,
                    cancellationToken);
                if (result.Succeeded || !ShouldRetryUploadResult(result) || attempt == UploadRetryDelays.Length)
                {
                    if (result.Succeeded)
                    {
                        progress?.Report(100);
                    }

                    return result;
                }

                lastResult = result;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (IOException ex) when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(
                    "World upload was cancelled.",
                    ex,
                    cancellationToken);
            }
            catch (Exception ex) when (IsRetryableUploadException(ex))
            {
                if (attempt == UploadRetryDelays.Length)
                {
                    return RaceOperationResult<RaceRoomState>.Failure(
                        "world_upload_failed",
                        string.IsNullOrWhiteSpace(ex.Message) ? "Upload failed." : ex.Message);
                }

                lastResult = RaceOperationResult<RaceRoomState>.Failure(
                    "world_upload_failed",
                    string.IsNullOrWhiteSpace(ex.Message) ? "Upload failed." : ex.Message);
            }

            progress?.Report(0);
            await uploadDelayAsync(UploadRetryDelays[attempt], cancellationToken);
        }

        return lastResult ?? RaceOperationResult<RaceRoomState>.Failure(
            "world_upload_failed",
            "Upload failed.");
    }

    private async Task<RaceOperationResult<RaceRoomState>> UploadWorldFileOnceAsync(
        string roomCode,
        string nickname,
        string worldPath,
        RaceRoutePayload route,
        RaceWorldSettings worldSettings,
        RaceSeedAssignment? seed,
        string uploadOperationId,
        string? instanceId,
        IProgress<int>? progress,
        CancellationToken cancellationToken)
    {
        using var form = new MultipartFormDataContent();
        FileInfo fileInfo = new(worldPath);
        FileStream fileStream = File.OpenRead(worldPath);
        using var fileContent = new ProgressStreamContent(fileStream, fileInfo.Length, progress);
        form.Add(fileContent, "world", Path.GetFileName(worldPath));
        form.Add(
            new StringContent(uploadOperationId, Encoding.UTF8),
            RaceWorldUploadProtocol.OperationIdFormField);
        form.Add(CreateJsonContent(route), "route");
        form.Add(CreateJsonContent(worldSettings), "worldSettings");
        if (seed is not null)
        {
            form.Add(CreateJsonContent(seed), "seed");
        }

        using HttpResponseMessage response = await httpClient.PostAsync(
            BuildWorldTransferUrl(roomCode, nickname, instanceId),
            form,
            cancellationToken);
        RaceOperationResult<RaceRoomState> result = await ReadOperationResultAsync<RaceRoomState>(
            response,
            "world_upload_failed",
            "Upload failed.",
            cancellationToken);
        if (result.Succeeded && result.Value is RaceRoomState next)
        {
            if (!string.IsNullOrEmpty(instanceId) && (next.InstanceId != instanceId || state?.InstanceId != instanceId))
                return RaceOperationResult<RaceRoomState>.Failure(RaceErrors.RoomClosed, "The original room was closed.");
            ApplyPackage(next, nickname);
        }

        return result;
    }

    private static bool IsRetryableUploadException(Exception exception)
    {
        return exception is IOException or InvalidOperationException or
            HttpRequestException or TimeoutException or OperationCanceledException;
    }

    private static bool ShouldRetryUploadResult(RaceOperationResult<RaceRoomState> result)
    {
        if (result.Succeeded ||
            !string.Equals(result.ErrorCode, "world_upload_failed", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string message = result.Message ?? string.Empty;
        return message.Contains("HTTP 408", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("HTTP 429", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("HTTP 5", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<RaceWorldFileTransferResult> DownloadWorldFileAsync(
        string destinationPath,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetIdentity(out string roomCode, out string nickname, out RaceOperationResult<RaceRoomState> failure))
        {
            return RaceWorldFileTransferResult.Failure(failure.Message);
        }

        var downloadRoom = state;
        RaceWorldFileInfo? worldFile = downloadRoom?.WorldFile;
        if (worldFile is null)
        {
            return RaceWorldFileTransferResult.Failure("The room host has not uploaded a world file.");
        }

        if (worldFile.Length <= 0 || worldFile.Length > MaximumWorldFileLength)
        {
            return RaceWorldFileTransferResult.Failure("The room world file length is outside the supported limit.");
        }

        using HttpResponseMessage response = await httpClient.GetAsync(
            BuildWorldTransferUrl(roomCode, nickname, downloadRoom!.InstanceId),
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            RaceOperationResult<RaceWorldFileInfo> result = await ReadOperationResultAsync<RaceWorldFileInfo>(
                response,
                "world_download_failed",
                "World download failed.",
                cancellationToken);
            return RaceWorldFileTransferResult.Failure(
                result.Message ??
                response.ReasonPhrase ??
                "World download failed.");
        }

        long? contentLength = response.Content.Headers.ContentLength;
        if (contentLength is > MaximumWorldFileLength ||
            (contentLength.HasValue && contentLength.Value != worldFile.Length))
        {
            return RaceWorldFileTransferResult.Failure("The world download response length does not match the room package.");
        }

        string? directory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempPath = destinationPath + $".download-{Guid.NewGuid():N}.tmp";
        try
        {
            long transferred = 0;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using Stream source = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using (var destination = new FileStream(
                             tempPath,
                             FileMode.CreateNew,
                             FileAccess.Write,
                             FileShare.None,
                             81920,
                             FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                byte[] buffer = new byte[81920];
                while (true)
                {
                    int read = await source.ReadAsync(buffer.AsMemory(), cancellationToken);
                    if (read <= 0)
                    {
                        break;
                    }

                    if (read > worldFile.Length - transferred ||
                        read > MaximumWorldFileLength - transferred)
                    {
                        return RaceWorldFileTransferResult.Failure("The world download exceeded its declared or supported length.");
                    }

                    await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    hash.AppendData(buffer, 0, read);
                    transferred += read;
                }

                await destination.FlushAsync(cancellationToken);
            }

            string actualHash = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            if (transferred != worldFile.Length ||
                !string.Equals(actualHash, worldFile.Sha256?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return RaceWorldFileTransferResult.Failure("Downloaded world file failed length or SHA-256 verification.");
            }

            await using (FileStream validationStream = File.OpenRead(tempPath))
            {
                if (!RaceWorldFileValidator.TryValidateWorldStream(validationStream, out string detail))
                {
                    return RaceWorldFileTransferResult.Failure("Downloaded file is not a valid Terraria world: " + detail);
                }
            }

            File.Move(tempPath, destinationPath, overwrite: true);
            return RaceWorldFileTransferResult.Success(destinationPath, worldFile);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    public async Task<RaceOperationResult<RaceRoomState>> UpdatePreparationStatusAsync(
        RacePlayerFileStatus playerFileStatus,
        RaceWorldFileStatus worldFileStatus,
        RaceRngControlStatus rngControlStatus,
        string? error = null,
        CancellationToken cancellationToken = default,
        long? packageRevision = null)
    {
        if (!TryGetIdentity(out string roomCode, out string nickname, out RaceOperationResult<RaceRoomState> failure))
        {
            return failure;
        }

        var request = new RacePreparationStatusRequest(
            roomCode,
            nickname,
            playerFileStatus,
            worldFileStatus,
            rngControlStatus,
            error,
            packageRevision ?? state?.PackageRevision ?? 0);
        return await InvokeAndApplyAsync(
            "UpdatePreparationStatus",
            request,
            RaceRoomStateUpdateKind.WorldReadyChanged,
            nickname,
            cancellationToken);
    }

    public async Task<RaceOperationResult<RaceRoomState>> SetReadyAsync(
        bool isReady,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetIdentity(out string roomCode, out string nickname, out RaceOperationResult<RaceRoomState> failure))
        {
            return failure;
        }

        RaceRoomState current = state!;
        var request = new RacePlayerReadyRequest(
            roomCode,
            nickname,
            current.PackageRevision,
            isReady);
        return await InvokeAndApplyAsync(
            "SetPlayerReady",
            request,
            RaceRoomStateUpdateKind.PlayerReadyChanged,
            nickname,
            cancellationToken);
    }

    public async Task<RaceOperationResult<RaceRoomProgressState>> ReportSplitAsync(
        RaceSplitReport report,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetIdentity(out _, out _, out RaceOperationResult<RaceRoomState> failure))
        {
            return ConvertFailure<RaceRoomProgressState>(failure);
        }

        RaceOperationResult<RaceRoomProgressState> result =
            await InvokeProgressHubAsync<RaceSplitReport, RaceRoomProgressState>(
                "ReportSplit",
                report,
                cancellationToken);
        if (result.Succeeded && result.Value is RaceRoomProgressState progress)
        {
            ApplyProgressChanged(new RaceProgressChanged(progress));
        }

        return result;
    }

    public async Task<RaceOperationResult<RaceRoomProgressState>> ReportStartAsync(
        RaceRunStartReport report,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetIdentity(out _, out _, out RaceOperationResult<RaceRoomState> failure))
        {
            return ConvertFailure<RaceRoomProgressState>(failure);
        }

        RaceOperationResult<RaceRoomProgressState> result =
            await InvokeProgressHubAsync<RaceRunStartReport, RaceRoomProgressState>(
                "ReportStart",
                report,
                cancellationToken);
        if (result.Succeeded && result.Value is RaceRoomProgressState progress)
        {
            ApplyProgressChanged(new RaceProgressChanged(progress));
        }

        return result;
    }

    public async Task<RaceOperationResult<RaceRoomState>> ReportDeathAsync(
        RaceDeathReport report,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetIdentity(out _, out _, out RaceOperationResult<RaceRoomState> failure))
        {
            return failure;
        }

        return await InvokeProgressHubAsync<RaceDeathReport, RaceRoomState>(
            "ReportDeath",
            report,
            cancellationToken);
    }

    public async Task<RaceOperationResult<RaceRoomState>> StartRaceAsync(CancellationToken cancellationToken = default)
    {
        if (!TryGetIdentity(out string roomCode, out string nickname, out RaceOperationResult<RaceRoomState> failure))
        {
            return failure;
        }

        RaceRoomState current = state!;
        var request = new RaceHostActionRequest(roomCode, nickname, current.PackageRevision);
        return await InvokeAndApplyAsync(
            "StartRace",
            request,
            RaceRoomStateUpdateKind.RaceStarting,
            nickname,
            cancellationToken);
    }

    public async Task<RaceOperationResult<RaceRoomState>> RestartRaceAsync(CancellationToken cancellationToken = default)
    {
        if (!TryGetIdentity(out string roomCode, out string nickname, out RaceOperationResult<RaceRoomState> failure))
        {
            return failure;
        }

        RaceRoomState current = state!;
        var request = new RaceHostActionRequest(roomCode, nickname, current.PackageRevision);
        RaceOperationResult<RaceRoomState> result = await InvokeAsync<RaceHostActionRequest>(
            "RestartRace",
            request,
            cancellationToken);
        if (result.Succeeded && result.Value is RaceRoomState next)
        {
            ApplyPackageChanged(new RacePackageChanged(
                next,
                nickname,
                RacePackageRevisionCalculator.Create(next),
                RacePackageChangeKind.Restarted));
        }

        return result;
    }

    public async Task<RaceOperationResult<RaceRoomProgressState>> ResetProgressAsync(
        long packageRevision,
        string runId,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetIdentity(out string roomCode, out string nickname, out RaceOperationResult<RaceRoomState> failure))
        {
            return ConvertFailure<RaceRoomProgressState>(failure);
        }

        var request = new RaceProgressResetRequest(roomCode, nickname, packageRevision, runId);
        RaceOperationResult<RaceRoomProgressState> result =
            await InvokeProgressHubAsync<RaceProgressResetRequest, RaceRoomProgressState>(
                "ResetProgress",
                request,
                cancellationToken);
        if (result.Succeeded && result.Value is RaceRoomProgressState progress)
        {
            ApplyProgressChanged(new RaceProgressChanged(progress));
        }

        return result;
    }

    public async Task<RaceOperationResult<RaceRoomState>> CloseRoomAsync(CancellationToken cancellationToken = default)
    {
        if (!TryGetIdentity(out string roomCode, out string nickname, out RaceOperationResult<RaceRoomState> failure))
        {
            return failure;
        }

        RaceOperationResult<RaceRoomState> result = await RequiredConnection.InvokeAsync<RaceOperationResult<RaceRoomState>>(
            "CloseRoom",
            roomCode,
            nickname,
            cancellationToken);
        if (result.Succeeded && result.Value is RaceRoomState next)
        {
            ApplyRoster(next, RaceRoomStateUpdateKind.RoomClosed, nickname);
        }

        return result;
    }

    public async Task<RaceOperationResult<RaceRoomState>> KickPlayerAsync(
        string targetNickname,
        CancellationToken cancellationToken = default)
    {
        if (!TryGetIdentity(out string roomCode, out string nickname, out RaceOperationResult<RaceRoomState> failure))
        {
            return failure;
        }

        var request = new RacePlayerKickRequest(roomCode, nickname, targetNickname);
        return await InvokeAndApplyAsync(
            "KickPlayer",
            request,
            RaceRoomStateUpdateKind.PlayerKicked,
            targetNickname,
            cancellationToken);
    }

    public Task LeaveAsync()
    {
        return LeaveAsync(CancellationToken.None);
    }

    public async Task LeaveAsync(CancellationToken cancellationToken)
    {
        await LeaveAsync(cancellationToken, DisposeConnectionTimeout).ConfigureAwait(false);
    }

    private async Task LeaveAsync(CancellationToken cancellationToken, TimeSpan? connectionDisposeTimeout)
    {
        string roomCode = state?.RoomCode ?? string.Empty;
        string nickname = Nickname ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(roomCode) &&
            !string.IsNullOrWhiteSpace(nickname) &&
            connection is not null &&
            connection.State == HubConnectionState.Connected)
        {
            try
            {
                _ = await connection.InvokeAsync<RaceOperationResult<RaceRoomState>>(
                    IsCurrentUserHost() ? "CloseRoom" : "LeaveRoom",
                    roomCode,
                    nickname,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or OperationCanceledException or TimeoutException)
            {
            }
        }

        await LeaveLocalAsync(connectionDisposeTimeout).ConfigureAwait(false);
    }

    public async Task LeaveLocalAsync(TimeSpan? connectionDisposeTimeout = null)
    {
        HubConnection? previousConnection;
        lock (snapshotGate)
        {
            previousConnection = connection;
            connection = null;
            ClearRoomLocked();
        }
        if (previousConnection is not null)
        {
            await DisposeConnectionAsync(previousConnection, connectionDisposeTimeout).ConfigureAwait(false);
        }

        if (connection is null) SetConnectionStatus(RaceServerConnectionStatus.Disconnected);
    }

    private void ClearRoomLocked()
    {
        state = null;
        Nickname = null;
        roomCompatibilityId = string.Empty;
        lastPackageRevision = string.Empty;
    }

    public async ValueTask DisposeAsync()
    {
        await LeaveLocalAsync(DisposeConnectionTimeout).ConfigureAwait(false);
        httpClient.Dispose();
    }

    private static async Task DisposeConnectionAsync(HubConnection target, TimeSpan? timeout)
    {
        Task disposeTask = target.DisposeAsync().AsTask();
        try
        {
            if (timeout is TimeSpan timeoutValue)
            {
                Task completed = await Task.WhenAny(disposeTask, Task.Delay(timeoutValue)).ConfigureAwait(false);
                if (!ReferenceEquals(completed, disposeTask))
                {
                    _ = disposeTask.ContinueWith(
                        static task => _ = task.Exception,
                        CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                    return;
                }
            }

            await disposeTask.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or ObjectDisposedException or TimeoutException)
        {
        }
    }

    private HubConnection RequiredConnection =>
        connection ?? throw new InvalidOperationException("Race client is not connected.");

    private async Task<RaceOperationResult<RaceRoomState>> InvokeAndApplyAsync<TRequest>(
        string methodName,
        TRequest request,
        RaceRoomStateUpdateKind kind,
        string actorNickname,
        CancellationToken cancellationToken)
    {
        RaceOperationResult<RaceRoomState> result = await InvokeAsync(methodName, request, cancellationToken);
        if (result.Succeeded && result.Value is RaceRoomState next)
        {
            ApplyRoster(next, kind, actorNickname);
        }

        return result;
    }

    private Task<RaceOperationResult<RaceRoomState>> InvokeAsync<TRequest>(
        string methodName,
        TRequest request,
        CancellationToken cancellationToken)
    {
        return InvokeHubAsync(methodName, request, cancellationToken);
    }

    private async Task<RaceOperationResult<RaceRoomState>> InvokeResumeRoomAsync(
        string roomCode,
        string nickname,
        string compatibilityId,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(HubInvokeTimeout);
        try
        {
            return await InvokeResumeRoomWithIdentityAsync(
                RequiredConnection,
                roomCode,
                nickname,
                compatibilityId,
                timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Race server request timed out.");
        }
    }

    private static Task<RaceOperationResult<RaceRoomState>> InvokeResumeRoomWithIdentityAsync(
        HubConnection activeConnection,
        string roomCode,
        string nickname,
        string compatibilityId,
        CancellationToken cancellationToken,
        string? instanceId = null)
    {
        // Legacy Windows clients and servers retain their two-argument resume method.
        return string.IsNullOrEmpty(instanceId) && compatibilityId == RaceTerrariaCompatibility.WindowsId
            ? activeConnection.InvokeAsync<RaceOperationResult<RaceRoomState>>(
                "ResumeRoom", roomCode, nickname, cancellationToken)
            : activeConnection.InvokeAsync<RaceOperationResult<RaceRoomState>>(
                "ResumeRoomWithCompatibility",
                new RaceRoomJoinRequest(roomCode, nickname, compatibilityId) { InstanceId = instanceId },
                cancellationToken);
    }

    private static RaceOperationResult<RaceRoomState> UnsupportedCompatibilityFailure() =>
        RaceOperationResult<RaceRoomState>.Failure(
            "incompatible_terraria",
            "The Terraria race platform compatibility id is not supported.");

    private static async Task StartConnectionAsync(
        HubConnection activeConnection,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(HubConnectTimeout);
        try
        {
            await activeConnection.StartAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Race server connection timed out.");
        }
    }

    private async Task<RaceOperationResult<RaceRoomState>> InvokeHubAsync<TRequest>(
        string methodName,
        TRequest request,
        CancellationToken cancellationToken)
    {
        using var scope = logger.BeginScope(new Dictionary<string, object?>
        {
            ["requestId"] = Guid.NewGuid().ToString("N"), ["method"] = methodName, ["room"] = RoomCode
        });
        logger.LogDebug("Race request started. Method={Method}", methodName);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(HubInvokeTimeout);
        try
        {
            RaceOperationResult<RaceRoomState> result = await RequiredConnection.InvokeAsync<RaceOperationResult<RaceRoomState>>(
                methodName,
                request,
                timeout.Token);
            logger.LogDebug("Race request completed. Method={Method}, Succeeded={Succeeded}, Detail={Detail}", methodName, result.Succeeded, result.Message);
            return result;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Race server request timed out.");
        }
    }

    private async Task<RaceOperationResult<TResult>> InvokeProgressHubAsync<TRequest, TResult>(
        string methodName,
        TRequest request,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(HubInvokeTimeout);
        try
        {
            return await RequiredConnection.InvokeAsync<RaceOperationResult<TResult>>(
                methodName,
                request,
                timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Race server request timed out.");
        }
    }

    private bool TryGetIdentity(
        out string roomCode,
        out string nickname,
        out RaceOperationResult<RaceRoomState> failure)
    {
        roomCode = state?.RoomCode ?? string.Empty;
        nickname = Nickname ?? string.Empty;
        if (string.IsNullOrWhiteSpace(roomCode) || string.IsNullOrWhiteSpace(nickname))
        {
            failure = RaceOperationResult<RaceRoomState>.Failure(
                "not_in_room",
                "Join or create a race room before sending race updates.");
            return false;
        }

        failure = null!;
        return true;
    }

    private void ApplyStateAfterJoin(
        RaceRoomState next,
        string actorNickname,
        RaceRoomStateUpdateKind kind = RaceRoomStateUpdateKind.PlayerJoined)
    {
        if (next.Route is not null || next.WorldFile is not null)
        {
            ApplyPackage(next, actorNickname);
            return;
        }

        ApplyRoster(next, kind, actorNickname);
    }

    private void ApplyPackage(RaceRoomState next, string actorNickname = "")
    {
        ApplyPackageChanged(new RacePackageChanged(
            next,
            actorNickname,
            RacePackageRevisionCalculator.Create(next),
            RacePackageChangeKind.Published));
    }

    private void ApplyRoster(
        RaceRoomState next,
        RaceRoomStateUpdateKind kind = RaceRoomStateUpdateKind.Snapshot,
        string actorNickname = "")
    {
        ApplyRosterChanged(new RaceRosterChanged(kind, next, actorNickname));
    }

    // A SignalR invocation result may arrive after a newer broadcast. Order both
    // writers against the same server snapshot, not the client reception time.
    private bool TryAcceptSnapshotLocked(RaceRoomState next, out RaceRoomState accepted)
    {
        accepted = next;
        var current = state;
        if (string.IsNullOrWhiteSpace(Nickname) || !IsRoomUpdateForCurrentRoom(current?.RoomCode, next.RoomCode))
            return false;
        if (current is not null)
        {
            if (current.InstanceId != next.InstanceId || current.PackageRevision > next.PackageRevision) return false;
            if (current.PackageRevision == next.PackageRevision && current.LastUpdatedAtUtc > next.LastUpdatedAtUtc)
            {
                // Preserve the original event kind (notably RaceStarting and
                // PackageChanged) but never feed older player data to the UI.
                if (next.StartSequence != current.StartSequence) return false;
                accepted = current;
            }
        }

        if (!accepted.Players.Any(player => string.Equals(player.Nickname, Nickname, StringComparison.OrdinalIgnoreCase)))
        {
            if (current is null) return false;
            ClearRoomLocked();
            return true;
        }
        state = accepted;
        return true;
    }

    private void ApplyPackageChanged(RacePackageChanged update)
    {
        if (update.State is not RaceRoomState incoming) return;
        RaceRoomState next;
        bool duplicate;
        lock (snapshotGate)
        {
            if (!TryAcceptSnapshotLocked(incoming, out next)) return;
            duplicate = state is not null && string.Equals(lastPackageRevision, update.PackageRevision, StringComparison.Ordinal);
            if (state is not null) lastPackageRevision = update.PackageRevision;
        }

        if (duplicate)
        {
            RosterChanged?.Invoke(
                this,
                new RaceRosterChanged(RaceRoomStateUpdateKind.Snapshot, next, update.ActorNickname));
            return;
        }

        PackageChanged?.Invoke(this, update with { State = next });
    }

    private void ApplyRosterChanged(RaceRosterChanged update)
    {
        if (update.State is not RaceRoomState incoming) return;
        RaceRoomState next;
        lock (snapshotGate)
        {
            if (!TryAcceptSnapshotLocked(incoming, out next)) return;
        }
        RosterChanged?.Invoke(this, update with { State = next });
    }

    internal static bool IsRoomUpdateForCurrentRoom(string? currentRoomCode, string nextRoomCode)
    {
        return string.IsNullOrWhiteSpace(currentRoomCode) ||
            string.Equals(currentRoomCode, nextRoomCode, StringComparison.OrdinalIgnoreCase);
    }

    private void ApplyPackageChanged(HubConnection source, RacePackageChanged update)
    {
        if (ReferenceEquals(connection, source))
        {
            ApplyPackageChanged(update);
        }
    }

    private void ApplyRosterChanged(HubConnection source, RaceRosterChanged update)
    {
        if (ReferenceEquals(connection, source))
        {
            ApplyRosterChanged(update);
        }
    }

    private void ApplyProgressChanged(HubConnection source, RaceProgressChanged update)
    {
        if (ReferenceEquals(connection, source))
        {
            ApplyProgressChanged(update);
        }
    }

    private void ApplyGroupCompleted(HubConnection source, RaceGroupCompleted update)
    {
        if (ReferenceEquals(connection, source))
        {
            ApplyGroupCompleted(update);
        }
    }

    private void ApplyPlayerDied(HubConnection source, RacePlayerDied update)
    {
        if (ReferenceEquals(connection, source))
        {
            ApplyPlayerDied(update);
        }
    }

    private void ApplyPlayerProgressReset(HubConnection source, RacePlayerProgressReset update)
    {
        if (ReferenceEquals(connection, source))
        {
            ApplyPlayerProgressReset(update);
        }
    }

    private void ApplyProgressChanged(RaceProgressChanged update)
    {
        RaceRoomState? current = state;
        RaceRoomProgressState progress = update.Progress;
        if (current is null ||
            string.IsNullOrWhiteSpace(Nickname) ||
            !current.MatchesPackage(progress.RoomCode, progress.InstanceId, progress.PackageRevision))
        {
            return;
        }

        bool containsCurrentPlayer = progress.Players.Any(player =>
            string.Equals(player.Nickname, Nickname, StringComparison.OrdinalIgnoreCase));
        if (!containsCurrentPlayer)
        {
            return;
        }

        lock (snapshotGate)
        {
            if (state is not { } latest || !latest.MatchesPackage(progress.RoomCode, progress.InstanceId, progress.PackageRevision) ||
                latest.LastUpdatedAtUtc > progress.LastUpdatedAtUtc) return;
            state = latest with
            {
                Status = progress.Status,
                Players = progress.Players,
                Leaderboard = progress.Leaderboard,
                LastUpdatedAtUtc = progress.LastUpdatedAtUtc
            };
        }
        ProgressChanged?.Invoke(this, update);
    }

    private void ApplyGroupCompleted(RaceGroupCompleted update)
    {
        RaceRoomState? current = state;
        if (current is null ||
            string.IsNullOrWhiteSpace(Nickname) ||
            !current.MatchesPackage(update.RoomCode, update.InstanceId, update.PackageRevision) ||
            update.SplitIndex < 0 ||
            update.ElapsedMilliseconds < 0)
        {
            return;
        }

        GroupCompleted?.Invoke(this, update);
    }

    private void ApplyPlayerDied(RacePlayerDied update)
    {
        RaceRoomState? current = state;
        if (current is null ||
            string.IsNullOrWhiteSpace(Nickname) ||
            !current.MatchesPackage(update.RoomCode, update.InstanceId, update.PackageRevision))
        {
            return;
        }

        PlayerDied?.Invoke(this, update);
    }

    private void ApplyPlayerProgressReset(RacePlayerProgressReset update)
    {
        RaceRoomState? current = state;
        if (current is null ||
            string.IsNullOrWhiteSpace(Nickname) ||
            !current.MatchesPackage(update.RoomCode, update.InstanceId, update.PackageRevision))
        {
            return;
        }

        PlayerProgressReset?.Invoke(this, update);
    }

    private async Task ResumeRoomAfterReconnectAsync(HubConnection source, string? connectionId)
    {
        if (!ReferenceEquals(connection, source)) return;
        _ = CalibrateClockAsync(source);
        if (state is not { } original || Nickname is not string nickname)
        {
            SetConnectionStatus(RaceServerConnectionStatus.Connected);
            return;
        }

        // The socket is live, but this new connection does not belong to the room
        // until the server acknowledges ResumeRoom. Keep the progress pump paused.
        RaceOperationResult<RaceRoomState> result;
        try
        {
            using var timeout = new CancellationTokenSource(HubInvokeTimeout);
            int delayMs = 250;
            while (true)
            {
                if (!StillRecovering()) return;
                try
                {
                    result = await InvokeResumeRoomWithIdentityAsync(source, original.RoomCode, nickname,
                        roomCompatibilityId, timeout.Token, original.InstanceId).ConfigureAwait(false);
                    // The previous socket can outlive the first resume request on the server.
                    if (result.Succeeded || result.ErrorCode != "nickname_taken") break;
                }
                catch (Exception ex) when (ex is IOException or HttpRequestException or TimeoutException)
                {
                    logger.LogDebug(ex, "Transient failure while resuming the Race room.");
                }
                await Task.Delay(delayMs, timeout.Token).ConfigureAwait(false);
                delayMs = Math.Min(1000, delayMs * 2);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or OperationCanceledException or TimeoutException or HubException or IOException)
        {
            result = RaceOperationResult<RaceRoomState>.Failure("resume_failed", ex.Message);
        }

        bool StillRecovering() =>
            ReferenceEquals(connection, source) && source.State == HubConnectionState.Connected &&
            source.ConnectionId == connectionId && state?.InstanceId == original.InstanceId && Nickname == nickname;

        if (!StillRecovering()) return;
        if (result.Succeeded && result.Value is { } next)
        {
            if (original.WorldFile is not null && next.InstanceId == original.InstanceId &&
                next.PackageRevision > original.PackageRevision)
            {
                ApplyPackageChanged(new RacePackageChanged(next, nickname,
                    RacePackageRevisionCalculator.Create(next), RacePackageChangeKind.Restarted));
            }
            else
            {
                ApplyStateAfterJoin(next, nickname, RaceRoomStateUpdateKind.RoomResumed);
            }
        }
        else
        {
            lock (snapshotGate)
            {
                if (!ReferenceEquals(connection, source) || state?.InstanceId != original.InstanceId ||
                    !ShouldClearRoomAfterResumeFailure(state, Nickname, original.RoomCode, nickname, result)) return;
                ClearRoomLocked();
            }
            RoomResumeFailed?.Invoke(this, new RaceRoomResumeFailed(original.RoomCode, result.ErrorCode, result.Message));
        }
        if (ReferenceEquals(connection, source) && source.State == HubConnectionState.Connected)
            SetConnectionStatus(RaceServerConnectionStatus.Connected);
    }

    private Task HandleReconnectingAsync(HubConnection source, Exception? exception)
    {
        _ = exception;
        if (ReferenceEquals(connection, source))
        {
            SetConnectionStatus(RaceServerConnectionStatus.Reconnecting);
        }

        return Task.CompletedTask;
    }

    private Task HandleConnectionClosedAsync(HubConnection source, Exception? exception)
    {
        if (ReferenceEquals(connection, source))
        {
            SetConnectionStatus(exception is null
                ? RaceServerConnectionStatus.Disconnected
                : RaceServerConnectionStatus.ConnectionFailed);
        }

        return Task.CompletedTask;
    }

    private void SetConnectionStatus(RaceServerConnectionStatus next)
    {
        if (ConnectionStatus == next)
        {
            return;
        }

        logger.Log(next is RaceServerConnectionStatus.Reconnecting or RaceServerConnectionStatus.ConnectionFailed
            ? LogLevel.Warning : LogLevel.Information,
            "Race connection state changed. Previous={Previous}, Current={Current}", ConnectionStatus, next);
        ConnectionStatus = next;
        ConnectionStatusChanged?.Invoke(this, EventArgs.Empty);
    }

    internal static bool ShouldClearRoomAfterResumeFailure(
        RaceRoomState? currentState,
        string? currentNickname,
        string expectedRoomCode,
        string expectedNickname,
        RaceOperationResult<RaceRoomState> result)
    {
        return !result.Succeeded &&
            currentState is not null &&
            string.Equals(
                currentState.RoomCode,
                expectedRoomCode,
                StringComparison.OrdinalIgnoreCase) &&
            string.Equals(
                currentNickname,
                expectedNickname,
                StringComparison.OrdinalIgnoreCase);
    }

    private bool IsCurrentUserHost()
    {
        if (state is null || string.IsNullOrWhiteSpace(Nickname))
        {
            return false;
        }

        return state.Players.Any(player =>
            player.IsHost &&
            string.Equals(player.Nickname, Nickname, StringComparison.OrdinalIgnoreCase));
    }

    private static string NormalizeServerUrl(string baseServerUrl)
    {
        string normalized = baseServerUrl.Trim();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            throw new ArgumentException("Race server URL is required.", nameof(baseServerUrl));
        }

        return normalized.TrimEnd('/');
    }

    private static string CombineHubUrl(string baseServerUrl)
    {
        return baseServerUrl + "/raceHub";
    }

    private static RaceOperationResult<T> ConvertFailure<T>(RaceOperationResult<RaceRoomState> failure)
    {
        return RaceOperationResult<T>.Failure(failure.ErrorCode, failure.Message);
    }

    private string BuildWorldTransferUrl(string roomCode, string nickname, string? instanceId)
    {
        return serverUrl +
            "/api/race/rooms/" +
            Uri.EscapeDataString(roomCode) +
            "/world?nickname=" +
            Uri.EscapeDataString(nickname) +
            (string.IsNullOrEmpty(instanceId) ? "" : "&instanceId=" + Uri.EscapeDataString(instanceId));
    }

    private static StringContent CreateJsonContent<T>(T value)
    {
        return new StringContent(
            JsonSerializer.Serialize(value, JsonOptions),
            Encoding.UTF8,
            "application/json");
    }

    private static async Task<RaceOperationResult<T>> ReadOperationResultAsync<T>(
        HttpResponseMessage response,
        string fallbackCode,
        string fallbackMessage,
        CancellationToken cancellationToken)
    {
        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                RaceOperationResult<T>? result = JsonSerializer.Deserialize<RaceOperationResult<T>>(body, JsonOptions);
                if (result is not null)
                {
                    return result;
                }
            }
            catch (JsonException)
            {
            }
        }

        string detail = FormatHttpFailureDetail(response, body);
        return RaceOperationResult<T>.Failure(
            fallbackCode,
            string.IsNullOrWhiteSpace(detail) ? fallbackMessage : fallbackMessage + " " + detail);
    }

    private static string FormatHttpFailureDetail(HttpResponseMessage response, string body)
    {
        string status = $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}".TrimEnd();
        string bodyPreview = CreateBodyPreview(body);
        if ((int)response.StatusCode == 404)
        {
            return $"({status}). The world upload/download endpoint was not found.";
        }

        if ((int)response.StatusCode == 413)
        {
            return $"({status}). The world file is larger than the Race server upload limit.";
        }

        return string.IsNullOrWhiteSpace(bodyPreview)
            ? $"({status})."
            : $"({status}): {bodyPreview}";
    }

    private static string CreateBodyPreview(string body)
    {
        string preview = body.Trim();
        if (preview.Length <= 180)
        {
            return preview;
        }

        return preview[..180] + "...";
    }

    private sealed class ProgressStreamContent : HttpContent
    {
        private const int BufferSize = 81920;
        private readonly Stream source;
        private readonly long length;
        private readonly IProgress<int>? progress;
        private int lastReported = -1;

        public ProgressStreamContent(Stream source, long length, IProgress<int>? progress)
        {
            this.source = source;
            this.length = Math.Max(0, length);
            this.progress = progress;
        }

        protected override Task SerializeToStreamAsync(
            Stream stream,
            TransportContext? context)
        {
            return SerializeToStreamCoreAsync(stream, CancellationToken.None);
        }

        protected override Task SerializeToStreamAsync(
            Stream stream,
            TransportContext? context,
            CancellationToken cancellationToken)
        {
            return SerializeToStreamCoreAsync(stream, cancellationToken);
        }

        private async Task SerializeToStreamCoreAsync(
            Stream stream,
            CancellationToken cancellationToken)
        {
            Report(0);
            byte[] buffer = new byte[BufferSize];
            long transferred = 0;
            try
            {
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int read = await source.ReadAsync(
                            buffer.AsMemory(0, buffer.Length),
                            cancellationToken)
                        .ConfigureAwait(false);
                    if (read <= 0)
                    {
                        break;
                    }

                    await stream.WriteAsync(
                            buffer.AsMemory(0, read),
                            cancellationToken)
                        .ConfigureAwait(false);
                    transferred += read;
                    Report(transferred);
                }

                Report(length);
            }
            catch (IOException ex) when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(
                    "World upload was cancelled.",
                    ex,
                    cancellationToken);
            }
        }

        protected override bool TryComputeLength(out long contentLength)
        {
            contentLength = length;
            return true;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                source.Dispose();
            }

            base.Dispose(disposing);
        }

        private void Report(long transferred)
        {
            if (progress is null)
            {
                return;
            }

            // Writing the file content only completes the request body. The
            // server still has to validate, publish, and acknowledge it.
            int percent = length <= 0
                ? 0
                : (int)Math.Clamp(Math.Round(transferred * 99d / length, MidpointRounding.AwayFromZero), 0d, 99d);
            if (percent == lastReported)
            {
                return;
            }

            lastReported = percent;
            progress.Report(percent);
        }
    }
}
