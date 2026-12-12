using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using TerrariaSplit.Race.Contracts;

namespace TerrariaSplit.Race.Server;

public sealed class RaceHub : Hub
{
    private readonly RaceRoomManager rooms;
    private readonly RaceRoomLifetime lifetime;
    private readonly ILogger<RaceHub> logger;

    public RaceHub(
        RaceRoomManager rooms,
        RaceRoomLifetime lifetime,
        ILogger<RaceHub> logger)
    {
        this.rooms = rooms;
        this.lifetime = lifetime;
        this.logger = logger;
    }

    private string BoundInstance(string nickname) => lifetime.BoundInstance(Context.ConnectionId, nickname);

    public async Task<RaceOperationResult<RaceRoomState>> CreateRoom(RaceRoomCreateRequest request)
    {
        RaceOperationResult<RaceRoomState> result = rooms.CreateRoom(request);
        if (result.Succeeded && result.Value is RaceRoomState state)
        {
            await lifetime.AttachAsync(Context.ConnectionId, state, request.Nickname);
            await BroadcastRosterAsync(state, RaceRoomStateUpdateKind.RoomCreated, request.Nickname);
        }

        LogResult("create-room", result, nickname: request.Nickname);
        return result;
    }

    public async Task<RaceOperationResult<RaceRoomState>> JoinRoom(RaceRoomJoinRequest request)
    {
        RaceOperationResult<RaceRoomState> result = rooms.JoinRoom(request);
        if (result.Succeeded && result.Value is RaceRoomState state)
        {
            await lifetime.AttachAsync(Context.ConnectionId, state, request.Nickname);
            await BroadcastRosterAsync(state, RaceRoomStateUpdateKind.PlayerJoined, request.Nickname);
        }

        LogResult("join-room", result, request.RoomCode, request.Nickname);
        return result;
    }

    public Task<RaceOperationResult<RaceRoomState>> GetRoomState(string roomCode)
    {
        return Task.FromResult(rooms.GetRoomState(roomCode));
    }

    public async Task<RaceOperationResult<RaceRoomState>> UpdatePreparationStatus(RacePreparationStatusRequest request)
    {
        RaceOperationResult<RaceRoomState> result =
            rooms.UpdatePreparationStatus(request, BoundInstance(request.Nickname));
        await BroadcastRosterIfSucceededAsync(result, RaceRoomStateUpdateKind.WorldReadyChanged, request.Nickname);
        LogResult(
            "preparation-status",
            result,
            request.RoomCode,
            request.Nickname);
        return result;
    }

    public async Task<RaceOperationResult<RaceRoomState>> SetPlayerReady(RacePlayerReadyRequest request)
    {
        RaceOperationResult<RaceRoomState> result =
            rooms.SetPlayerReady(request, BoundInstance(request.Nickname));
        await BroadcastRosterIfSucceededAsync(result, RaceRoomStateUpdateKind.PlayerReadyChanged, request.Nickname);
        LogResult("player-ready", result, request.RoomCode, request.Nickname);
        return result;
    }

    public async Task<RaceOperationResult<RaceRoomProgressState>> ReportSplit(RaceSplitReport report)
    {
        RaceOperationResult<RaceRoomState> result =
            rooms.ReportSplit(report, out RaceGroupCompleted? completedGroup, BoundInstance(report.Nickname));
        RaceOperationResult<RaceRoomProgressState> progressResult = CreateProgressResult(result);
        if (progressResult.Succeeded && progressResult.Value is RaceRoomProgressState progress)
        {
            await BroadcastProgressAsync(progress);
            if (completedGroup is not null)
            {
                await Clients.Group(progress.InstanceId).SendAsync("RaceGroupCompleted", completedGroup);
            }
        }

        LogSplitReport(report, result);
        return progressResult;
    }

    public async Task<RaceOperationResult<RaceRoomProgressState>> ReportStart(RaceRunStartReport report)
    {
        RaceOperationResult<RaceRoomState> result =
            rooms.ReportStart(report, BoundInstance(report.Nickname));
        RaceOperationResult<RaceRoomProgressState> progressResult = CreateProgressResult(result);
        if (progressResult.Succeeded && progressResult.Value is RaceRoomProgressState progress)
        {
            await BroadcastProgressAsync(progress);
        }

        LogStartReport(report, result);
        return progressResult;
    }

    public async Task<RaceOperationResult<RaceRoomState>> ReportDeath(RaceDeathReport report)
    {
        RaceOperationResult<RaceRoomState> result =
            rooms.ReportDeath(report, out RacePlayerDied? playerDied, BoundInstance(report.Nickname));
        if (result.Succeeded && playerDied is not null)
        {
            await Clients.Group(result.Value!.InstanceId).SendAsync("RacePlayerDied", playerDied);
        }

        LogResult("player-death", result, report.RoomCode, report.Nickname);
        return result;
    }

    public async Task<RaceOperationResult<RaceRoomState>> StartRace(RaceHostActionRequest request)
    {
        RaceOperationResult<RaceRoomState> result =
            rooms.StartRace(request, BoundInstance(request.Nickname));
        await BroadcastRosterIfSucceededAsync(result, RaceRoomStateUpdateKind.RaceStarting, request.Nickname);
        LogResult("start-race", result, request.RoomCode, request.Nickname);
        return result;
    }

    public async Task<RaceOperationResult<RaceRoomState>> RestartRace(RaceHostActionRequest request)
    {
        RaceOperationResult<RaceRoomState> result =
            rooms.RestartRace(request, BoundInstance(request.Nickname));
        if (result.Succeeded && result.Value is RaceRoomState state)
        {
            await Clients.Group(state.InstanceId).SendAsync(
                "RacePackageChanged",
                new RacePackageChanged(
                    state,
                    request.Nickname,
                    RacePackageRevisionCalculator.Create(state),
                    RacePackageChangeKind.Restarted));
        }

        LogResult("restart-race", result, request.RoomCode, request.Nickname);
        return result;
    }

    public async Task<RaceOperationResult<RaceRoomProgressState>> ResetProgress(RaceProgressResetRequest request)
    {
        RaceOperationResult<RaceRoomState> result =
            rooms.ResetPlayerProgress(request, out bool changed, BoundInstance(request.Nickname));
        RaceOperationResult<RaceRoomProgressState> progressResult = CreateProgressResult(result);
        if (changed && progressResult.Succeeded && progressResult.Value is RaceRoomProgressState progress)
        {
            await BroadcastProgressAsync(progress);
            await Clients.Group(progress.InstanceId).SendAsync(
                "RacePlayerProgressReset",
                new RacePlayerProgressReset(
                    progress.RoomCode,
                    progress.PackageRevision,
                    request.RunId,
                    request.Nickname) { InstanceId = progress.InstanceId });
        }

        LogResult("reset-progress", result, request.RoomCode, request.Nickname);
        return progressResult;
    }

    public async Task<RaceOperationResult<RaceRoomState>> CloseRoom(string roomCode, string nickname)
    {
        RaceOperationResult<RaceRoomState> result =
            rooms.CloseRoom(roomCode, nickname, BoundInstance(nickname));
        if (result.Succeeded && result.Value is RaceRoomState state)
        {
            await lifetime.CloseAsync(state, nickname);
        }

        LogResult("close-room", result, roomCode, nickname);
        return result;
    }

    public async Task<RaceOperationResult<RaceRoomState>> LeaveRoom(string roomCode, string nickname)
    {
        RaceOperationResult<RaceRoomState> result =
            rooms.LeaveRoom(roomCode, nickname, BoundInstance(nickname));
        if (result.Value is {} state)
        {
            if (state.Status == RaceRoomStatus.Closed) await lifetime.CloseAsync(state, nickname);
            else
            {
                await lifetime.DetachAsync(state, nickname);
                await BroadcastRosterAsync(state, RaceRoomStateUpdateKind.PlayerLeft, nickname);
            }
        }

        LogResult("leave-room", result, roomCode, nickname);
        return result;
    }

    public async Task<RaceOperationResult<RaceRoomState>> KickPlayer(RacePlayerKickRequest request)
    {
        RaceOperationResult<RaceRoomState> result =
            rooms.KickPlayer(request, BoundInstance(request.Nickname));
        if (result.Succeeded && result.Value is RaceRoomState state)
        {
            // The removed player also needs the final roster to release the local world lock.
            var removed = await lifetime.DetachAsync(state, request.TargetNickname);
            var update = new RaceRosterChanged(RaceRoomStateUpdateKind.PlayerKicked, state, NormalizeLogText(request.TargetNickname));
            await Task.WhenAll(Clients.Group(state.InstanceId).SendAsync("RaceRosterChanged", update),
                Clients.Clients(removed).SendAsync("RaceRosterChanged", update));
        }

        LogResult("kick-player", result, request.RoomCode, request.TargetNickname);
        return result;
    }

    public async Task<RaceOperationResult<RaceRoomState>> ResumeRoom(string roomCode, string nickname)
    {
        RaceOperationResult<RaceRoomState> result = rooms.ResumeRoom(roomCode, nickname);
        if (result.Succeeded && result.Value is RaceRoomState state)
        {
            await lifetime.AttachAsync(Context.ConnectionId, state, nickname);
            await BroadcastRosterAsync(state, RaceRoomStateUpdateKind.RoomResumed, nickname);
        }

        LogResult("resume-room", result, roomCode, nickname);
        return result;
    }

    public async Task<RaceOperationResult<RaceRoomState>> ResumeRoomWithCompatibility(RaceRoomJoinRequest request)
    {
        RaceOperationResult<RaceRoomState> result = rooms.ResumeRoomWithCompatibility(request);
        if (result.Succeeded && result.Value is RaceRoomState state)
        {
            await lifetime.AttachAsync(Context.ConnectionId, state, request.Nickname);
            await BroadcastRosterAsync(state, RaceRoomStateUpdateKind.RoomResumed, request.Nickname);
        }

        LogResult("resume-room", result, request.RoomCode, request.Nickname);
        return result;
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        if (lifetime.Disconnected(Context.ConnectionId, out string nickname) is { } state)
            await BroadcastRosterAsync(state, RaceRoomStateUpdateKind.PlayerConnectionChanged, nickname);
        await base.OnDisconnectedAsync(exception);
    }

    private async Task BroadcastRosterIfSucceededAsync(
        RaceOperationResult<RaceRoomState> result,
        RaceRoomStateUpdateKind kind,
        string actorNickname)
    {
        if (result.Succeeded && result.Value is RaceRoomState state)
        {
            await BroadcastRosterAsync(state, kind, actorNickname);
        }
    }

    private Task BroadcastRosterAsync(
        RaceRoomState state,
        RaceRoomStateUpdateKind kind,
        string actorNickname = "")
    {
        return Clients
            .Group(state.InstanceId)
            .SendAsync("RaceRosterChanged", new RaceRosterChanged(kind, state, NormalizeLogText(actorNickname)));
    }

    private Task BroadcastProgressAsync(RaceRoomProgressState progress)
    {
        return Clients.Group(progress.InstanceId).SendAsync("RaceProgressChanged", new RaceProgressChanged(progress));
    }

    private static RaceOperationResult<RaceRoomProgressState> CreateProgressResult(
        RaceOperationResult<RaceRoomState> result)
    {
        if (!result.Succeeded || result.Value is not RaceRoomState state)
        {
            return RaceOperationResult<RaceRoomProgressState>.Failure(result.ErrorCode, result.Message);
        }

        return RaceOperationResult<RaceRoomProgressState>.Success(CreateProgressState(state));
    }

    private static RaceRoomProgressState CreateProgressState(RaceRoomState state)
    {
        return new RaceRoomProgressState(
            state.RoomCode,
            state.Status,
            state.Players,
            state.Leaderboard,
            state.LastUpdatedAtUtc)
        {
            PackageRevision = state.PackageRevision,
            InstanceId = state.InstanceId
        };
    }

    private void LogResult(
        string operation,
        RaceOperationResult<RaceRoomState> result,
        string roomCode = "",
        string nickname = "")
    {
        if (result.Succeeded)
        {
            logger.LogInformation(
                "Race {Operation} succeeded. Room={RoomCode} Nickname={Nickname} Status={Status}",
                operation,
                result.Value?.RoomCode ?? roomCode,
                NormalizeLogText(nickname),
                result.Value?.Status);
            return;
        }

        logger.LogWarning(
            "Race {Operation} failed. Room={RoomCode} Nickname={Nickname} Error={ErrorCode} Message={Message}",
            operation,
            NormalizeLogText(roomCode),
            NormalizeLogText(nickname),
            result.ErrorCode,
            result.Message);
    }

    private void LogSplitReport(RaceSplitReport report, RaceOperationResult<RaceRoomState> result)
    {
        if (result.Succeeded)
        {
            logger.LogInformation(
                "Race split accepted. Room={RoomCode} Nickname={Nickname} SplitIndex={SplitIndex} ConditionIndex={ConditionIndex} SplitId={SplitId} ElapsedMs={ElapsedMs} Status={Status}",
                result.Value?.RoomCode ?? report.RoomCode,
                NormalizeLogText(report.Nickname),
                report.SplitIndex,
                report.ConditionIndex,
                NormalizeLogText(report.SplitId),
                report.ElapsedMilliseconds,
                result.Value?.Status);
            return;
        }

        logger.LogWarning(
            "Race split rejected. Room={RoomCode} Nickname={Nickname} SplitIndex={SplitIndex} ConditionIndex={ConditionIndex} SplitId={SplitId} ElapsedMs={ElapsedMs} Error={ErrorCode} Message={Message}",
            NormalizeLogText(report.RoomCode),
            NormalizeLogText(report.Nickname),
            report.SplitIndex,
            report.ConditionIndex,
            NormalizeLogText(report.SplitId),
            report.ElapsedMilliseconds,
            result.ErrorCode,
            result.Message);
    }

    private void LogStartReport(RaceRunStartReport report, RaceOperationResult<RaceRoomState> result)
    {
        if (result.Succeeded)
        {
            logger.LogInformation(
                "Race start accepted. Room={RoomCode} Nickname={Nickname} Status={Status}",
                result.Value?.RoomCode ?? report.RoomCode,
                NormalizeLogText(report.Nickname),
                result.Value?.Status);
            return;
        }

        logger.LogWarning(
            "Race start rejected. Room={RoomCode} Nickname={Nickname} Error={ErrorCode} Message={Message}",
            NormalizeLogText(report.RoomCode),
            NormalizeLogText(report.Nickname),
            result.ErrorCode,
            result.Message);
    }

    private static string NormalizeLogText(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? "-" : value.Trim();
    }

}
