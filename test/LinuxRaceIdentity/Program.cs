using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TerrariaSplit.Compatibility;
using TerrariaSplit.Race.Client;
using TerrariaSplit.Race.Contracts;
using TerrariaSplit.Race.Determinism;
using TerrariaSplit.Race.Server;
using TerrariaSplit.Tests.LinuxRaceIdentity;

int checks = 0;
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
CheckIdentityWhitelist();
CheckMixedRoom(TerrariaRacePlatform.WindowsX86, TerrariaRacePlatform.LinuxX64);
CheckMixedRoom(TerrariaRacePlatform.LinuxX64, TerrariaRacePlatform.WindowsX86);
await CheckSessionTransportAsync(timeout.Token);
checks += await RaceTransportJourneys.RunAsync();
Console.WriteLine($"PASS: {checks} cross-platform race identity checks.");

void CheckIdentityWhitelist()
{
    Check(RaceTerrariaCompatibility.Id == "terraria-1.4.6-win-x86-race-v6", "The common rules wire id must remain compatible with Windows v6.");
    Check(RaceDeterminismProtocol.CurrentVersion == 6 && RaceDeterminismProtocol.CurrentChancePolicyVersion == 4,
        "The shared determinism protocol and chance policy must remain unchanged.");
    Check(RaceTerrariaCompatibility.WorldFileVersion == 329, "Both platforms must retain world format 329.");
    foreach (TerrariaRacePlatform platform in new[] { TerrariaRacePlatform.WindowsX86, TerrariaRacePlatform.LinuxX64 })
    {
        string id = RaceTerrariaCompatibility.ForPlatform(platform);
        Check(RaceTerrariaCompatibility.TryGetPlatform(id, out TerrariaRacePlatform actual) && actual == platform,
            "Each declared identity must identify exactly one supported game platform.");
    }

    var manager = new RaceRoomManager(new InMemoryRaceRecordStore());
    RaceRoomState room = Success(manager.CreateRoom(new RaceRoomCreateRequest("host", RaceTerrariaCompatibility.WindowsId)));
    foreach (string? id in new[]
    {
        null, "", "terraria-1.4.6-win-x64-race-v6", "terraria-1.4.6-linux-x86-race-v6",
        "terraria-1.4.7-linux-x64-race-v6", "terraria-1.4.6-linux-x64-race-v5",
        "terraria-1.4.6-linux-x64-race-v7", RaceTerrariaCompatibility.LinuxId.ToUpperInvariant(),
        " " + RaceTerrariaCompatibility.LinuxId
    })
    {
        Check(!RaceTerrariaCompatibility.TryGetPlatform(id, out TerrariaRacePlatform platform) && platform == TerrariaRacePlatform.Unknown,
            "Unknown identities must not acquire a platform.");
        Check(manager.CreateRoom(new RaceRoomCreateRequest("invalid", id!)).ErrorCode == RaceErrors.IncompatibleTerraria,
            "An unknown create identity must be rejected.");
        Check(manager.JoinRoom(new RaceRoomJoinRequest(room.RoomCode, "invalid", id!)).ErrorCode == RaceErrors.IncompatibleTerraria,
            "An unknown join identity must be rejected.");
        Check(manager.ResumeRoomWithCompatibility(new RaceRoomJoinRequest(room.RoomCode, "host", id!)).ErrorCode == RaceErrors.IncompatibleTerraria,
            "An unknown resume identity must be rejected.");
    }
    foreach (string version in new[] { "1.4.6", "1.4.6.1", "1.4.6.2", "1.4.6.99" })
        Check(RaceTerrariaCompatibility.IsSupportedVersion(version), "Every 1.4.6 patch must retain the existing version-family gate.");
    Check(!RaceTerrariaCompatibility.IsSupportedVersion("1.4.7.0"), "Race must not extend into 1.4.7.");
}

void CheckMixedRoom(TerrariaRacePlatform hostPlatform, TerrariaRacePlatform memberPlatform)
{
    var clock = new RaceClock();
    var manager = new RaceRoomManager(new InMemoryRaceRecordStore(), timeProvider: clock);
    string hostId = RaceTerrariaCompatibility.ForPlatform(hostPlatform);
    string memberId = RaceTerrariaCompatibility.ForPlatform(memberPlatform);
    RaceRoomState room = Success(manager.CreateRoom(new RaceRoomCreateRequest("host", hostId)));
    room = Success(manager.JoinRoom(new RaceRoomJoinRequest(room.RoomCode, "member", memberId)));
    CheckPlayerIdentity(room, "host", hostId, hostPlatform);
    CheckPlayerIdentity(room, "member", memberId, memberPlatform);
    Check(room.Players.All(player => !player.WorldReady && !player.IsReady && player.PlayerFileStatus == RacePlayerFileStatus.Waiting),
        "A declared platform identity must not imply preparation or readiness.");

    room = Success(manager.PublishWorldFile(Package(room.RoomCode, "host")));
    Check(room.Determinism!.TryValidate(out _), "The common rules package must validate in a mixed room.");
    Check(room.Determinism.TerrariaCompatibilityId == RaceTerrariaCompatibility.Id,
        "The package must use the established common rules id regardless of host platform.");
    Check(!(room.Determinism with { TerrariaCompatibilityId = RaceTerrariaCompatibility.LinuxId }).TryValidate(out _),
        "A platform declaration must not replace the common rules package identity.");
    Check(manager.StartRace(new RaceHostActionRequest(room.RoomCode, "host", room.PackageRevision)).ErrorCode == RaceErrors.PlayersNotReady,
        "Mixed platform declarations must not bypass preparation.");

    RaceRoomState restored = JsonSerializer.Deserialize<RaceRoomState>(JsonSerializer.Serialize(room))!;
    CheckPlayerIdentity(restored, "host", hostId, hostPlatform);
    CheckPlayerIdentity(restored, "member", memberId, memberPlatform);
    Check(restored.Determinism!.CreateDigest() == room.Determinism.CreateDigest(), "Transport must preserve the common package digest.");
    foreach (string nickname in new[] { "host", "member" })
        Success(manager.UpdatePreparationStatus(new RacePreparationStatusRequest(
            room.RoomCode, nickname, RacePlayerFileStatus.Ready, RaceWorldFileStatus.Ready,
            RaceRngControlStatus.Enabled, PackageRevision: room.PackageRevision)));
    Success(manager.SetPlayerReady(new RacePlayerReadyRequest(room.RoomCode, "member", room.PackageRevision, true)));
    room = Success(manager.StartRace(new RaceHostActionRequest(room.RoomCode, "host", room.PackageRevision)));
    Check(room.Status == RaceRoomStatus.Starting, "A prepared mixed room must enter the synchronized start.");
    clock.Advance(TimeSpan.FromSeconds(7));
    foreach (string nickname in new[] { "host", "member" })
    {
        Success(manager.ReportStart(new RaceRunStartReport(room.RoomCode, nickname)
        {
            PackageRevision = room.PackageRevision,
            RunId = nickname + "-run"
        }));
        room = Success(manager.ReportSplit(new RaceSplitReport(room.RoomCode, nickname, 0, "split-0", 1000)
        {
            PackageRevision = room.PackageRevision,
            RunId = nickname + "-run"
        }));
    }
    Check(room.Players.All(player => player.CompletedSplitCount == 1), "Both platform identities must report progress in the same room.");

    foreach ((string nickname, string id, TerrariaRacePlatform platform) in new[]
    {
        ("host", hostId, hostPlatform), ("member", memberId, memberPlatform)
    })
    {
        Success(manager.DisconnectPlayer(room.RoomCode, nickname));
        string wrongId = platform == TerrariaRacePlatform.WindowsX86 ? RaceTerrariaCompatibility.LinuxId : RaceTerrariaCompatibility.WindowsId;
        Check(manager.ResumeRoomWithCompatibility(new RaceRoomJoinRequest(room.RoomCode, nickname, wrongId)).ErrorCode == RaceErrors.IncompatibleTerraria,
            "Resume must not change the player's declared platform.");
        if (platform == TerrariaRacePlatform.LinuxX64)
            Check(manager.ResumeRoom(room.RoomCode, nickname).ErrorCode == RaceErrors.IncompatibleTerraria,
                "The legacy Windows resume method must not recover a Linux identity.");
        RaceRoomState resumed = Success(platform == TerrariaRacePlatform.WindowsX86
            ? manager.ResumeRoom(room.RoomCode, nickname)
            : manager.ResumeRoomWithCompatibility(new RaceRoomJoinRequest(room.RoomCode, nickname, id)));
        CheckPlayerIdentity(resumed, nickname, id, platform);
        Check(resumed.Players.Single(player => player.Nickname == nickname).CompletedSplitCount == 1,
            "Identity-checked resume must preserve progress.");
    }
    RaceRoomState restarted = Success(manager.RestartRace(new RaceHostActionRequest(room.RoomCode, "host", room.PackageRevision)));
    Check(restarted.Determinism!.TerrariaCompatibilityId == RaceTerrariaCompatibility.Id && restarted.Determinism.TryValidate(out _),
        "Restart must retain the common rules package.");
}

async Task CheckSessionTransportAsync(CancellationToken cancellationToken)
{
    WebApplicationBuilder builder = WebApplication.CreateBuilder();
    builder.Logging.ClearProviders();
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    var resume = new ResumeBarrier();
    builder.Services.AddSignalR(options => options.AddFilter(resume));
    builder.Services.AddSingleton<IRaceRecordStore>(new InMemoryRaceRecordStore());
    builder.Services.AddSingleton<RaceRoomManager>();
    builder.Services.AddSingleton(new RaceWorldFileStore(Path.GetFullPath(Path.Combine("test", "Temp", "linux-race-identity-" + Guid.NewGuid().ToString("N")))));
    builder.Services.AddSingleton<RaceWorldUploadCoordinator>();
    builder.Services.AddSingleton<RaceRoomLifetime>();
    await using WebApplication app = builder.Build();
    app.MapHub<RaceHub>("/raceHub");
    await app.StartAsync(cancellationToken);
    string url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
    RaceRoomManager manager = app.Services.GetRequiredService<RaceRoomManager>();

    await using var windowsHost = new RaceClientSession();
    RaceRoomState windowsRoom = Success(await windowsHost.CreateRoomAsync(url,
        new RaceRoomCreateRequest("windows-host", RaceTerrariaCompatibility.WindowsId), cancellationToken));
    await using var linuxMember = new RaceClientSession(TerrariaRacePlatform.LinuxX64);
    RaceRoomState mixed = Success(await linuxMember.JoinRoomAsync(url,
        new RaceRoomJoinRequest(windowsRoom.RoomCode, "linux-member", RaceTerrariaCompatibility.Id), cancellationToken));
    CheckPlayerIdentity(mixed, "linux-member", RaceTerrariaCompatibility.LinuxId, TerrariaRacePlatform.LinuxX64);
    CheckPlayerIdentity(mixed, "windows-host", RaceTerrariaCompatibility.WindowsId, TerrariaRacePlatform.WindowsX86);

    await using var linuxHost = new RaceClientSession(TerrariaRacePlatform.LinuxX64);
    RaceRoomState linuxRoom = Success(await linuxHost.CreateRoomAsync(url,
        new RaceRoomCreateRequest("linux-host", RaceTerrariaCompatibility.Id), cancellationToken));
    RaceRoomState package = Success(manager.PublishWorldFile(Package(linuxRoom.RoomCode, "linux-host")));
    await using var windowsMember = new RaceClientSession();
    mixed = Success(await windowsMember.JoinRoomAsync(url,
        new RaceRoomJoinRequest(linuxRoom.RoomCode, "windows-member", RaceTerrariaCompatibility.WindowsId), cancellationToken));
    CheckPlayerIdentity(mixed, "linux-host", RaceTerrariaCompatibility.LinuxId, TerrariaRacePlatform.LinuxX64);
    CheckPlayerIdentity(mixed, "windows-member", RaceTerrariaCompatibility.WindowsId, TerrariaRacePlatform.WindowsX86);
    Check(mixed.Determinism!.TryValidate(out _) && mixed.Determinism.CreateDigest() == package.Determinism!.CreateDigest(),
        "A Windows session must receive the original common rules package from a Linux-hosted room.");

    await linuxHost.LeaveLocalAsync();
    await WaitForDisconnectAsync(manager, linuxRoom.RoomCode, "linux-host", cancellationToken);
    await using var wrongPlatform = new RaceClientSession();
    RaceOperationResult<RaceRoomState> wrongResume = await wrongPlatform.JoinRoomAsync(url,
        new RaceRoomJoinRequest(linuxRoom.RoomCode, "linux-host", RaceTerrariaCompatibility.WindowsId), cancellationToken);
    Check(!wrongResume.Succeeded && !wrongPlatform.IsInRoom, "A Windows session must not resume a disconnected Linux identity.");
    await using var linuxResume = new RaceClientSession(TerrariaRacePlatform.LinuxX64);
    RaceRoomState resumed = Success(await linuxResume.JoinRoomAsync(url,
        new RaceRoomJoinRequest(linuxRoom.RoomCode, "linux-host", RaceTerrariaCompatibility.Id), cancellationToken));
    CheckPlayerIdentity(resumed, "linux-host", RaceTerrariaCompatibility.LinuxId, TerrariaRacePlatform.LinuxX64);
    Check(resumed.Determinism!.CreateDigest() == package.Determinism!.CreateDigest(), "Linux session resume must preserve the package.");

    await windowsMember.LeaveLocalAsync();
    await WaitForDisconnectAsync(manager, linuxRoom.RoomCode, "windows-member", cancellationToken);
    await using var windowsResume = new RaceClientSession();
    resumed = Success(await windowsResume.JoinRoomAsync(url,
        new RaceRoomJoinRequest(linuxRoom.RoomCode, "windows-member", RaceTerrariaCompatibility.WindowsId), cancellationToken));
    CheckPlayerIdentity(resumed, "windows-member", RaceTerrariaCompatibility.WindowsId, TerrariaRacePlatform.WindowsX86);

    await using var explicitLinuxRequest = new RaceClientSession();
    RaceRoomState explicitRoom = Success(await explicitLinuxRequest.CreateRoomAsync(url,
        new RaceRoomCreateRequest("explicit-linux", RaceTerrariaCompatibility.LinuxId), cancellationToken));
    CheckPlayerIdentity(explicitRoom, "explicit-linux", RaceTerrariaCompatibility.LinuxId, TerrariaRacePlatform.LinuxX64);
    await using var invalid = new RaceClientSession();
    RaceOperationResult<RaceRoomState> rejected = await invalid.CreateRoomAsync(url,
        new RaceRoomCreateRequest("invalid", "unknown-platform"), cancellationToken);
    Check(!rejected.Succeeded && !invalid.IsConnected && !invalid.IsInRoom,
        "An unsupported explicit declaration must fail before connecting, without OS fallback.");

    // Pause the old room between removal from the registry and its last SignalR broadcast.
    // Both old clients are still connected and the public room number is available again.
    RaceRoomState old = Success(manager.CloseRoom(windowsRoom.RoomCode, "windows-host"));
    var replacement = Success(manager.CreateRoom(new("windows-host", RaceTerrariaCompatibility.WindowsId),
        int.Parse(old.RoomCode, System.Globalization.CultureInfo.InvariantCulture)));
    Check(replacement.RoomCode == old.RoomCode && replacement.InstanceId != old.InstanceId,
        "The new room must reuse the public number, not the old instance.");
    Success(manager.JoinRoom(new(old.RoomCode, "linux-member", RaceTerrariaCompatibility.LinuxId)));
    var late = await linuxMember.UpdatePreparationStatusAsync(RacePlayerFileStatus.Failed,
        RaceWorldFileStatus.Failed, RaceRngControlStatus.NotEnabled, "old room", cancellationToken);
    Check(!late.Succeeded && late.ErrorCode == RaceErrors.RoomClosed,
        "Preparation from a former member must not update an identically named player in the replacement room.");
    await app.Services.GetRequiredService<RaceRoomLifetime>().CloseAsync(old, "windows-host");
    Check(!(await windowsHost.CloseRoomAsync(cancellationToken)).Succeeded,
        "A detached host must not close the next room using the same public number.");
    var kept = Success(manager.GetRoomState(replacement.RoomCode));
    Check(kept.InstanceId == replacement.InstanceId && kept.Players.All(p => p.LastError is null),
        "The replacement room must keep its original player state.");

    await using var proxy = new TcpFaultProxy(url);
    await using var recovering = new RaceClientSession(TerrariaRacePlatform.LinuxX64);
    var original = Success(await recovering.CreateRoomAsync(proxy.Url,
        new("resuming", RaceTerrariaCompatibility.LinuxId), cancellationToken));
    Check(proxy.DropConnections() > 0, "Expected a real connection to interrupt.");
    await resume.Entered.Task.WaitAsync(cancellationToken);
    var beforeResume = recovering.ConnectionStatus;
    resume.Continue.TrySetResult();
    Check(beforeResume == RaceServerConnectionStatus.Reconnecting,
        "Do not resume progress delivery between socket reconnection and room reattachment.");
    while (recovering.ConnectionStatus == RaceServerConnectionStatus.Reconnecting)
        await Task.Delay(10, cancellationToken);
    Check(recovering.ConnectionStatus == RaceServerConnectionStatus.Connected &&
        recovering.State?.InstanceId == original.InstanceId, "Resume must unblock the same room after reattachment.");
}

static async Task WaitForDisconnectAsync(RaceRoomManager manager, string roomCode, string nickname, CancellationToken cancellationToken)
{
    while (Success(manager.GetRoomState(roomCode)).Players.Single(player => player.Nickname == nickname).ServerConnectionStatus != RaceServerConnectionStatus.Disconnected)
        await Task.Delay(10, cancellationToken);
}

void CheckPlayerIdentity(RaceRoomState room, string nickname, string id, TerrariaRacePlatform platform)
{
    RacePlayerState player = room.Players.Single(player => player.Nickname == nickname);
    Check(player.TerrariaCompatibilityId == id && player.TerrariaPlatform == platform,
        "The room must preserve the player's exact declared identity and platform.");
}

void Check(bool condition, string message)
{
    checks++;
    if (!condition) throw new InvalidOperationException(message);
}

static T Success<T>(RaceOperationResult<T> result) => result.Succeeded && result.Value is not null
    ? result.Value
    : throw new InvalidOperationException(result.ErrorCode + ": " + result.Message);

static RaceWorldFilePublishRequest Package(string roomCode, string nickname) => new(
    roomCode,
    nickname,
    new RaceRoutePayload("identity-route", "Identity", "{}", [new RaceSplitDefinition(0, "split-0", "First")]),
    new RaceWorldSettings("1.4.6.2", 1, 1, false, 0, RaceCheatSettings.Disabled),
    new RaceSeedAssignment("1234", RaceSeedSource.Fixed),
    new RaceWorldFileInfo("identity.wld", 128, new string('a', 64), DateTimeOffset.UnixEpoch, nickname));

sealed class ResumeBarrier : IHubFilter
{
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async ValueTask<object?> InvokeMethodAsync(HubInvocationContext context,
        Func<HubInvocationContext, ValueTask<object?>> next)
    {
        if (context.HubMethodName == nameof(RaceHub.ResumeRoomWithCompatibility) &&
            context.HubMethodArguments is [RaceRoomJoinRequest { Nickname: "resuming" }])
        {
            Entered.TrySetResult();
            await Continue.Task.WaitAsync(context.Context.ConnectionAborted);
        }
        return await next(context);
    }
}

sealed class RaceClock : TimeProvider
{
    private DateTimeOffset now = DateTimeOffset.UnixEpoch;

    public override DateTimeOffset GetUtcNow() => now;

    public void Advance(TimeSpan elapsed) => now += elapsed;
}
