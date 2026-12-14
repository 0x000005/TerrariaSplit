using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TerrariaSplit.Compatibility;
using TerrariaSplit.Race.Client;
using TerrariaSplit.Race.Contracts;
using TerrariaSplit.Race.Server;

namespace TerrariaSplit.Tests.LinuxRaceIdentity;

internal static class RaceTransportJourneys
{
    public static async Task<int> RunAsync()
    {
        string repository = FindRepository();
        string root = Path.Combine(repository, "test", "Temp", "LinuxRaceIdentity", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        await using LocalRaceServer server = await LocalRaceServer.StartAsync(Path.Combine(root, "server"), timeout.Token);
        var results = new List<JourneyResult>();
        foreach ((TerrariaRacePlatform host, TerrariaRacePlatform member) in new[]
        {
            (TerrariaRacePlatform.WindowsX86, TerrariaRacePlatform.LinuxX64),
            (TerrariaRacePlatform.LinuxX64, TerrariaRacePlatform.WindowsX86),
            (TerrariaRacePlatform.LinuxX64, TerrariaRacePlatform.LinuxX64)
        })
        {
            var journey = new Journey(server, root, host, member);
            await journey.RunAsync(timeout.Token);
            results.Add(journey.Result);
            Console.WriteLine($"{(journey.Result.Failures.Count == 0 ? "PASS" : "FAIL")}: {journey.Result.Name}, checks={journey.Result.Checks}, failures={journey.Result.Failures.Count}");
            foreach (string failure in journey.Result.Failures)
            {
                Console.WriteLine("  " + failure);
            }
        }

        string reportPath = Path.Combine(root, "transport-results.json");
        await File.WriteAllTextAsync(reportPath, JsonSerializer.Serialize(new
        {
            description = "Production local Race server and RaceClientSession transport tests; simulated game preparation/progress, not two running games.",
            fixture = "Generated version-329 header/identity fixture accepted by the production file validator; no game-world load is performed.",
            server = server.Url,
            results
        }, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false), timeout.Token);
        Console.WriteLine("Transport report: " + reportPath);
        string[] failures = results.SelectMany(result => result.Failures.Select(failure => result.Name + ": " + failure)).ToArray();
        if (failures.Length > 0)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, failures));
        }

        return results.Sum(result => result.Checks);
    }

    private sealed class Journey
    {
        private readonly LocalRaceServer server;
        private readonly string directory;
        private readonly TerrariaRacePlatform hostPlatform;
        private readonly TerrariaRacePlatform memberPlatform;
        private readonly ConcurrentQueue<string> hostEvents = new();
        private readonly ConcurrentQueue<string> memberEvents = new();
        private readonly ConcurrentQueue<TransportEvent> timeline = new();
        private long eventSequence;
        private int hostReconnecting;
        private int memberReconnecting;

        public Journey(LocalRaceServer server, string root, TerrariaRacePlatform hostPlatform, TerrariaRacePlatform memberPlatform)
        {
            this.server = server;
            this.hostPlatform = hostPlatform;
            this.memberPlatform = memberPlatform;
            Result = new JourneyResult(hostPlatform + "-host_" + memberPlatform + "-member");
            directory = Path.Combine(root, Result.Name);
            Directory.CreateDirectory(directory);
        }

        public JourneyResult Result { get; }

        public async Task RunAsync(CancellationToken cancellationToken)
        {
            try
            {
                await RunCoreAsync(cancellationToken);
            }
            catch (Exception exception)
            {
                Result.Failures.Add(exception.GetType().Name + ": " + exception.Message);
            }
        }

        private async Task RunCoreAsync(CancellationToken cancellationToken)
        {
            await using var proxy = new TcpFaultProxy(server.Url);
            await using var memberProxy = new TcpFaultProxy(server.Url);
            await using var host = new RaceClientSession(hostPlatform);
            await using var member = new RaceClientSession(memberPlatform);
            Observe(host, hostEvents, () => Interlocked.Increment(ref hostReconnecting),
                (kind, snapshot) => RecordEvent("host", kind, snapshot));
            Observe(member, memberEvents, () => Interlocked.Increment(ref memberReconnecting),
                (kind, snapshot) => RecordEvent("member", kind, snapshot));
            RaceRoomState state = Success(await host.CreateRoomAsync(proxy.Url,
                new RaceRoomCreateRequest("host", RaceTerrariaCompatibility.Id), cancellationToken));
            string roomCode = state.RoomCode;
            Result.RoomCode = roomCode;
            Success(await member.JoinRoomAsync(memberProxy.Url,
                new RaceRoomJoinRequest(roomCode, "member", RaceTerrariaCompatibility.Id), cancellationToken));
            await WaitAsync(() => host.State?.Players.Count == 2, "The host did not receive the member roster.", cancellationToken);
            CheckIdentities(host.State!);
            CheckIdentities(member.State!);
            Check(host.State!.Players.All(player => !player.WorldReady && !player.IsReady), "Identity must not imply actual game preparation.");

            string world = Path.Combine(directory, "transport-fixture.wld");
            WriteWorldFixture(world);
            Check(RaceWorldFileValidator.TryValidateWorldFile(world, out _), "The generated local world fixture must pass the production version-329 file validator.");
            Check(RaceWorldFileValidator.TryReadWorldIdentity(world, out _, out _), "The fixture must provide a readable world identity.");
            string hash = Hash(world);
            Result.WorldSha256 = hash;
            var uploadProgress = new InlineProgress();
            state = Success(await host.UploadWorldFileAsync(world, Route(),
                new RaceWorldSettings("1.4.6.2", 1, 1, false, 0, RaceCheatSettings.Disabled),
                new RaceSeedAssignment("1234", RaceSeedSource.Fixed), uploadProgress, cancellationToken));
            long firstRevision = state.PackageRevision;
            await WaitAsync(() => member.State?.PackageRevision == firstRevision && member.State.WorldFile is not null,
                "The member did not receive the uploaded world package.", cancellationToken);
            Check(state.WorldFile?.Sha256 == hash && state.WorldFile.Length == new FileInfo(world).Length,
                "The production upload must publish the source length and SHA-256.");
            Check(uploadProgress.Values.Contains(100) && uploadProgress.Values.All(value => value is >= 0 and <= 100),
                "Upload progress must reach 100 within its declared range.");
            Check(host.State!.Determinism!.TryValidate(out _) &&
                host.State.Determinism.CreateDigest() == member.State!.Determinism!.CreateDigest(),
                "Both platform clients must receive the same valid deterministic package.");
            await VerifyDownloadAsync(host, "host-first", hash, cancellationToken);
            await VerifyDownloadAsync(member, "member-first", hash, cancellationToken);
            string instance = host.State!.InstanceId;
            Check(Guid.TryParseExact(instance, "N", out _) && member.State!.InstanceId == instance,
                "Both peers must use the same room instance even when a public room code is recycled.");
            string stored = Path.Combine(server.Directory, "Data", "RaceWorlds", instance, "world-" + hash + ".wld");
            Check(File.Exists(stored) && Hash(stored) == hash, "The actual server must store identical world bytes in its isolated data directory.");
            await VerifyTamperedDownloadAsync(member, world, stored, cancellationToken);
            Check(!(await member.StartRaceAsync(cancellationToken)).Succeeded, "A member must not start a Race.");
            Check(!(await host.StartRaceAsync(cancellationToken)).Succeeded, "The host must not start an unprepared room.");
            Check(!(await member.SetReadyAsync(true, cancellationToken)).Succeeded, "Manual readiness must require a prepared package.");

            await PrepareAsync(host, member, cancellationToken);
            state = Success(await host.StartRaceAsync(cancellationToken));
            await VerifyStartAndProgressAsync(host, member, state, "first", cancellationToken);

            Result.DroppedTcpConnections = proxy.DropConnections() + memberProxy.DropConnections();
            Check(Result.DroppedTcpConnections >= 2, "The fault proxy must interrupt both established client transports.");
            await WaitAsync(() => Volatile.Read(ref hostReconnecting) > 0 && Volatile.Read(ref memberReconnecting) > 0,
                "Both production sessions must enter automatic reconnect after a real socket interruption.", cancellationToken);
            bool automaticallyResumed = await PollAsync(() => host.IsConnected && member.IsConnected &&
                BothPlayersConnected(host.State) && BothPlayersConnected(member.State) &&
                hostEvents.Contains("resume:host") && memberEvents.Contains("resume:member"),
                TimeSpan.FromSeconds(15), cancellationToken);
            Result.ReconnectDiagnostics = JsonSerializer.SerializeToElement(new
            {
                host = new { host.IsConnected, host.ConnectionStatus, host.State, events = hostEvents.ToArray() },
                member = new { member.IsConnected, member.ConnectionStatus, member.State, events = memberEvents.ToArray() },
                timeline = timeline.ToArray()
            });
            Check(automaticallyResumed, "Both clients must automatically resume their original identities and room.");
            if (!automaticallyResumed)
            {
                // Preserve the failure above, then recover serially so later
                // restart, kick and close checks still exercise real sessions.
                await host.LeaveLocalAsync();
                await member.LeaveLocalAsync();
                await Task.Delay(200, cancellationToken);
                Success(await host.JoinRoomAsync(proxy.Url,
                    new RaceRoomJoinRequest(roomCode, "host", RaceTerrariaCompatibility.Id), cancellationToken));
                Success(await member.JoinRoomAsync(memberProxy.Url,
                    new RaceRoomJoinRequest(roomCode, "member", RaceTerrariaCompatibility.Id), cancellationToken));
                await WaitAsync(() => BothPlayersConnected(host.State) && BothPlayersConnected(member.State),
                    "Explicit serial reconnection did not recover the test room for subsequent checks.", cancellationToken);
            }
            CheckIdentities(host.State!);
            CheckIdentities(member.State!);
            Check(host.State!.PackageRevision == firstRevision && member.State!.PackageRevision == firstRevision &&
                host.State.Players.All(player => player.CompletedSplitCount == 1) &&
                member.State.Players.All(player => player.CompletedSplitCount == 1),
                "Socket reconnection must preserve package revision and both players' progress.");
            await VerifyDownloadAsync(member, "member-after-reconnect", hash, cancellationToken);

            string firstDigest = host.State.Determinism!.CreateDigest();
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            memberProxy.HoldNewConnectionsUntil(release.Task);
            memberProxy.DropConnections();
            await WaitAsync(() => host.State?.Players.Any(player => player.Nickname == "member" &&
                player.ServerConnectionStatus == RaceServerConnectionStatus.Disconnected) == true,
                "The host did not see the member disconnect before restart.", cancellationToken);
            state = Success(await host.RestartRaceAsync(cancellationToken));
            release.SetResult();
            long secondRevision = state.PackageRevision;
            await WaitAsync(() => member.State?.PackageRevision == secondRevision &&
                member.ConnectionStatus == RaceServerConnectionStatus.Connected && BothPlayersConnected(host.State),
                "The member did not resume into the restarted package.", cancellationToken);
            Check(memberEvents.Count(item => item == "package:Restarted") == 1,
                "A missed restart must be delivered once even when the world has not changed.");
            Check(secondRevision == firstRevision + 1 && state.ScheduledStartUtc is null &&
                state.Players.All(player => player.CompletedSplitCount == 0 && !player.IsReady && player.PlayerFileStatus == RacePlayerFileStatus.Waiting),
                "Restart must increment the revision and reset progress, readiness and preparation.");
            Check(state.Determinism!.CreateDigest() != firstDigest && state.Determinism.CreateDigest() == member.State!.Determinism!.CreateDigest(),
                "Restart must distribute one new common determinism package to both clients.");
            await VerifyDownloadAsync(host, "host-restart", hash, cancellationToken);
            await VerifyDownloadAsync(member, "member-restart", hash, cancellationToken);
            await PrepareAsync(host, member, cancellationToken);
            state = Success(await host.StartRaceAsync(cancellationToken));
            Check(state.StartSequence > 1, "Restarted synchronized start must advance the start sequence.");
            await VerifyStartAndProgressAsync(host, member, state, "second", cancellationToken);
            RaceOperationResult<RaceRoomProgressState> stale = await member.ReportSplitAsync(
                new RaceSplitReport(roomCode, "member", 1, "split-1", 2000) { PackageRevision = firstRevision, RunId = "member-first" }, cancellationToken);
            Check(!stale.Succeeded && stale.ErrorCode == RaceErrors.StalePackage, "Old-package progress must remain rejected after restarting and starting again.");
            await VerifyEventIdentityAsync(host, member, state, cancellationToken);
            state = Success(await host.RestartRaceAsync(cancellationToken));
            await WaitAsync(() => memberEvents.Count(item => item == "package:Restarted") == 2,
                "An online restart must still be delivered exactly once.", cancellationToken);

            state = Success(await host.KickPlayerAsync("member", cancellationToken));
            Check(state.Players.Count == 1 && state.Players[0].Nickname == "host", "The host kick must remove the target from the authoritative room roster.");
            Check(await PollAsync(() => !member.IsInRoom, TimeSpan.FromSeconds(2), cancellationToken),
                "The kicked connected member must receive a room-exit notification and clear its local room state.");
            RaceOperationResult<RaceRoomProgressState> kickedProgress = await member.ReportSplitAsync(
                new RaceSplitReport(roomCode, "member", 1, "split-1", 2000) { PackageRevision = secondRevision, RunId = "member-second" }, cancellationToken);
            Check(!kickedProgress.Succeeded, "A kicked member must not report additional Race progress.");
            await member.LeaveLocalAsync();
            Success(await member.JoinRoomAsync(memberProxy.Url,
                new RaceRoomJoinRequest(roomCode, "member", RaceTerrariaCompatibility.Id), cancellationToken));
            await WaitAsync(() => host.State?.Players.Count == 2, "The host did not observe the new member after kick.", cancellationToken);
            state = Success(await host.CloseRoomAsync(cancellationToken));
            Check(state.Status == RaceRoomStatus.Closed, "The host close operation must close the authoritative room.");
            await WaitAsync(() => member.State?.Status == RaceRoomStatus.Closed,
                "The member did not receive the room-closed broadcast.", cancellationToken);
            Check(!Directory.Exists(Path.GetDirectoryName(stored)), "Closing the room must remove the isolated server world files.");
            Check(!(await member.DownloadWorldFileAsync(Path.Combine(directory, "after-close.wld"), cancellationToken)).Succeeded,
                "Closed rooms must no longer serve world downloads.");
            await member.LeaveLocalAsync();
            Check(!(await member.JoinRoomAsync(proxy.Url,
                new RaceRoomJoinRequest(roomCode, "member", RaceTerrariaCompatibility.Id), cancellationToken)).Succeeded,
                "A closed room must reject new joins.");
            Check(hostEvents.Contains("progress") && memberEvents.Contains("progress") &&
                hostEvents.Contains("group") && memberEvents.Contains("group"),
                "Both real sessions must receive progress and completed-group broadcasts.");
            Result.HostReconnectCount = Volatile.Read(ref hostReconnecting);
            Result.MemberReconnectCount = Volatile.Read(ref memberReconnecting);
        }

        private async Task PrepareAsync(RaceClientSession host, RaceClientSession member, CancellationToken cancellationToken)
        {
            Success(await host.UpdatePreparationStatusAsync(RacePlayerFileStatus.Ready, RaceWorldFileStatus.Ready, RaceRngControlStatus.Enabled, cancellationToken: cancellationToken));
            await WaitAsync(() => member.State?.Players.Single(player => player.Nickname == "host").PlayerFileStatus == RacePlayerFileStatus.Ready,
                "Host preparation status did not reach the member.", cancellationToken);
            Success(await member.UpdatePreparationStatusAsync(RacePlayerFileStatus.Ready, RaceWorldFileStatus.Ready, RaceRngControlStatus.Enabled, cancellationToken: cancellationToken));
            Success(await member.SetReadyAsync(true, cancellationToken));
            await WaitAsync(() => host.State?.Status == RaceRoomStatus.Ready && member.State?.Status == RaceRoomStatus.Ready,
                "Both clients must observe the fully prepared and manually ready room.", cancellationToken);
            Check(host.State!.Players.All(player => player.WorldReady && (player.IsHost || player.IsReady)),
                "The host must receive the member's preparation and manual ready state.");
        }

        private async Task VerifyStartAndProgressAsync(RaceClientSession host, RaceClientSession member, RaceRoomState state, string run, CancellationToken cancellationToken)
        {
            await WaitAsync(() => member.State?.StartSequence == state.StartSequence && member.State.Status == RaceRoomStatus.Starting,
                "The member did not receive the synchronized start.", cancellationToken);
            Check(state.StartCountdownMilliseconds > 0 && state.ScheduledStartUtc == member.State!.ScheduledStartUtc,
                "Both clients must share the original positive countdown and scheduled start instant.");
            TimeSpan remaining = state.ScheduledStartUtc!.Value - DateTimeOffset.UtcNow + TimeSpan.FromMilliseconds(50);
            if (remaining > TimeSpan.Zero)
            {
                await Task.Delay(remaining, cancellationToken);
            }

            foreach (RaceClientSession client in new[] { host, member })
            {
                Success(await client.ReportStartAsync(new RaceRunStartReport(state.RoomCode, client.Nickname!)
                    { PackageRevision = state.PackageRevision, RunId = client.Nickname + "-" + run }, cancellationToken));
                Success(await client.ReportSplitAsync(new RaceSplitReport(state.RoomCode, client.Nickname!, 0, "split-0", client == host ? 1000 : 1200)
                    { PackageRevision = state.PackageRevision, RunId = client.Nickname + "-" + run }, cancellationToken));
            }

            await WaitAsync(() => host.State?.Players.All(player => player.CompletedSplitCount == 1) == true &&
                member.State?.Players.All(player => player.CompletedSplitCount == 1) == true,
                "Each client's progress must propagate to the other client.", cancellationToken);
            Check(host.State!.Status == RaceRoomStatus.Running && member.State!.Status == RaceRoomStatus.Running,
                "Both clients must enter Running after their start reports.");
            Check(host.State.Leaderboard.Count == 2 && host.State.Leaderboard[0].Nickname == "host" &&
                member.State!.Leaderboard.Count == 2 && member.State.Leaderboard[0].Nickname == "host",
                "Both clients must receive the same progress-based leaderboard ordering.");
        }

        private async Task VerifyEventIdentityAsync(RaceClientSession host, RaceClientSession member, RaceRoomState state,
            CancellationToken cancellationToken)
        {
            var notifications = new ConcurrentQueue<string>();
            host.PlayerDied += (_, e) => notifications.Enqueue("death:" + e.InstanceId);
            host.PlayerProgressReset += (_, e) => notifications.Enqueue("reset:" + e.InstanceId);
            var report = new RaceDeathReport(state.RoomCode, "member", DeathMessage: "member died")
            {
                EventId = Guid.NewGuid(), PackageRevision = state.PackageRevision, RunId = "member-second"
            };
            Success(await member.ReportDeathAsync(report, cancellationToken));
            Success(await member.ReportDeathAsync(report, cancellationToken));
            Success(await member.ResetProgressAsync(state.PackageRevision, "member-next", cancellationToken));
            Success(await member.ResetProgressAsync(state.PackageRevision, "member-next", cancellationToken));
            // A subsequent distinct event is a FIFO barrier on the receiving connection.
            Success(await member.ReportDeathAsync(report with { EventId = Guid.NewGuid(), RunId = "member-next" }, cancellationToken));
            await WaitAsync(() => notifications.Count >= 3, "Missing death or reset broadcast.", cancellationToken);
            Check(notifications.SequenceEqual(new[] { "death:" + state.InstanceId, "reset:" + state.InstanceId,
                "death:" + state.InstanceId }), "Duplicate event delivery must preserve exactly one notification per room event.");
            var late = await member.ReportDeathAsync(report, cancellationToken);
            Check(!late.Succeeded && late.ErrorCode == RaceErrors.StaleRun, "A delayed death cannot revive a previous run.");
        }

        private async Task VerifyDownloadAsync(RaceClientSession client, string name, string expectedHash, CancellationToken cancellationToken)
        {
            string path = Path.Combine(directory, name + ".wld");
            RaceWorldFileTransferResult transfer = await client.DownloadWorldFileAsync(path, cancellationToken);
            Check(transfer.Succeeded && File.Exists(path) && Hash(path) == expectedHash,
                "World download must pass client validation and preserve SHA-256: " + name);
            Check(!Directory.EnumerateFiles(directory, "*.download-*.tmp").Any(), "Successful world download must not leave temporary transfer files.");
        }

        private async Task VerifyTamperedDownloadAsync(RaceClientSession member, string originalWorld, string storedWorld, CancellationToken cancellationToken)
        {
            string destination = Path.Combine(directory, "corrupt-download.wld");
            byte[] bytes = File.ReadAllBytes(storedWorld);
            bytes[^1] ^= 1;
            File.WriteAllBytes(storedWorld, bytes);
            try
            {
                RaceWorldFileTransferResult result = await member.DownloadWorldFileAsync(destination, cancellationToken);
                Check(!result.Succeeded && !File.Exists(destination),
                    "A real HTTP response with matching length and altered SHA-256 must be rejected without installing the corrupt world.");
                Check(!Directory.EnumerateFiles(directory, "*.download-*.tmp").Any(),
                    "A hash-mismatched download must clean its temporary transfer file.");
            }
            finally
            {
                File.Copy(originalWorld, storedWorld, overwrite: true);
            }
        }

        private void CheckIdentities(RaceRoomState state)
        {
            Check(state.Players.Single(player => player.Nickname == "host").TerrariaPlatform == hostPlatform &&
                state.Players.Single(player => player.Nickname == "host").TerrariaCompatibilityId == RaceTerrariaCompatibility.ForPlatform(hostPlatform),
                "The host must preserve its exact declared platform identity.");
            Check(state.Players.Single(player => player.Nickname == "member").TerrariaPlatform == memberPlatform &&
                state.Players.Single(player => player.Nickname == "member").TerrariaCompatibilityId == RaceTerrariaCompatibility.ForPlatform(memberPlatform),
                "The member must preserve its exact declared platform identity.");
        }

        private async Task WaitAsync(Func<bool> condition, string message, CancellationToken cancellationToken)
        {
            bool reached = await PollAsync(condition, TimeSpan.FromSeconds(15), cancellationToken);
            Check(reached, message);
            if (!reached) throw new TimeoutException(message);
        }

        private void Check(bool condition, string message)
        {
            Result.Checks++;
            if (!condition) Result.Failures.Add(message);
        }

        private void RecordEvent(string client, string kind, RaceRoomState? state)
        {
            timeline.Enqueue(new TransportEvent(
                Interlocked.Increment(ref eventSequence), DateTimeOffset.UtcNow, client, kind,
                state?.LastUpdatedAtUtc, state?.PackageRevision,
                state is null ? string.Empty : string.Join(",", state.Players.Select(player => player.Nickname + ":" + player.ServerConnectionStatus))));
        }
    }

    private static void Observe(RaceClientSession session, ConcurrentQueue<string> events, Action reconnecting,
        Action<string, RaceRoomState?> recordEvent)
    {
        session.RosterChanged += (_, update) =>
        {
            events.Enqueue(update.Kind.ToString());
            if (update.Kind == RaceRoomStateUpdateKind.RoomResumed)
            {
                events.Enqueue("resume:" + update.ActorNickname);
            }
            recordEvent("roster:" + update.Kind, update.State);
        };
        session.PackageChanged += (_, update) =>
        {
            events.Enqueue("package:" + update.Kind);
            recordEvent("package:" + update.Kind, update.State);
        };
        session.ProgressChanged += (_, _) =>
        {
            events.Enqueue("progress");
            recordEvent("progress", session.State);
        };
        session.GroupCompleted += (_, _) => events.Enqueue("group");
        session.ConnectionStatusChanged += (_, _) =>
        {
            recordEvent("connection:" + session.ConnectionStatus, session.State);
            if (session.ConnectionStatus == RaceServerConnectionStatus.Reconnecting) reconnecting();
        };
    }

    private static bool BothPlayersConnected(RaceRoomState? state) => state?.Players.Count == 2 &&
        state.Players.All(player => player.ServerConnectionStatus == RaceServerConnectionStatus.Connected);

    private static async Task<bool> PollAsync(Func<bool> condition, TimeSpan duration, CancellationToken cancellationToken)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + duration;
        while (!condition())
        {
            if (DateTimeOffset.UtcNow >= deadline) return false;
            await Task.Delay(20, cancellationToken);
        }

        return true;
    }

    private static RaceRoutePayload Route() => new("local-transport-route", "Local transport", "{}",
        [new RaceSplitDefinition(0, "split-0", "First"), new RaceSplitDefinition(1, "split-1", "Final")]);

    private static T Success<T>(RaceOperationResult<T> result) => result.Succeeded && result.Value is not null
        ? result.Value : throw new InvalidOperationException(result.ErrorCode + ": " + result.Message);

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    private static void WriteWorldFixture(string path)
    {
        using var writer = new BinaryWriter(File.Create(path), new UTF8Encoding(false));
        writer.Write(RaceTerrariaCompatibility.WorldFileVersion);
        writer.Write(27981915666277746UL | (2UL << 56));
        writer.Write(1U);
        writer.Write(0UL);
        writer.Write((short)1);
        writer.Write(32);
        writer.Write((short)0);
        writer.Write("Isolated Race Transport Fixture");
        writer.Write("1234");
        writer.Write(1UL);
        writer.Write(Guid.Parse("1edbbdfa-7a83-4f7e-9b13-7b720e31b2cb").ToByteArray());
        writer.Write(3291234);
        byte[] payload = new byte[256 * 1024];
        new Random(329).NextBytes(payload);
        writer.Write(payload);
    }

    private static string FindRepository()
    {
        for (DirectoryInfo? directory = new(Environment.CurrentDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "TerrariaSplit.slnx"))) return directory.FullName;
        }

        throw new DirectoryNotFoundException("Run the local Race tests from within the TerrariaSplit repository.");
    }

    private sealed record JourneyResult(string Name)
    {
        public string? RoomCode { get; set; }
        public string? WorldSha256 { get; set; }
        public int Checks { get; set; }
        public int HostReconnectCount { get; set; }
        public int MemberReconnectCount { get; set; }
        public int DroppedTcpConnections { get; set; }
        public JsonElement? ReconnectDiagnostics { get; set; }
        public List<string> Failures { get; } = [];
    }

    private sealed record TransportEvent(long Sequence, DateTimeOffset ReceivedAtUtc, string Client, string Kind,
        DateTimeOffset? StateUpdatedAtUtc, long? PackageRevision, string PlayerConnections);

    private sealed class InlineProgress : IProgress<int>
    {
        public ConcurrentQueue<int> Values { get; } = new();
        public void Report(int value) => Values.Enqueue(value);
    }
}
