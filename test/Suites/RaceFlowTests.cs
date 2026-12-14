using System.Text.Json;
using TerrariaSplit.Race.Client;
using TerrariaSplit.Race.Determinism;
using TerrariaSplit.Race.InGame;
using TerrariaSplit.Terraria;
using TerrariaSplit.Terraria.Automation;
using TerrariaSplit.MemoryBridge.Payload;
using TerrariaSplit.UI;

namespace TerrariaSplit.Tests;

internal static class RaceFlowTests
{
    public static IEnumerable<TestCase> All()
    {
        yield return TestCase.Sync("race room journey covers preparation, synchronized start, reconnect, host restart and a fresh run", TestSuite.Flow, CompleteRoomJourney);
        yield return TestCase.Async("race penalty retries commit only confirmed defeats and isolate each settlement and race", TestSuite.Flow, BossPenaltyRetries);
        yield return TestCase.Sync("race partial condition reaches the report pipeline without a split event", TestSuite.Flow, PartialProgress);
        yield return TestCase.Async("race random world carries the accepted seed through generation retries and publication", TestSuite.Flow, RandomWorldJourney);
        yield return TestCase.Async("race transport orders progress across reset, retries lost replies and cancels stale runs", TestSuite.Flow, ProgressJourney);
        yield return TestCase.Async("race preparation waits for cleanup before replacing jobs or disposing", TestSuite.Flow, PreparationLifetime);
        yield return TestCase.Async("race shutdown joins a pending room exit and restores the UI even after a cleanup failure", TestSuite.Flow, RoomExit);
        yield return TestCase.Sync("race server rejects invalid identities, stale progress and unauthorized host actions", TestSuite.Flow, PermissionAndStalenessBoundaries);
        yield return TestCase.Sync("race package survives transport serialization with route, world and leaderboard intact", TestSuite.Flow, TransportRoundTrip);
        yield return TestCase.Sync("race route carries host all-icon customizations to the member and cleans its cache", TestSuite.Flow, HostAllIconsReachMember);
        yield return TestCase.Sync("in-game race protocol preserves bounded multilingual snapshots and ordered actions", TestSuite.Core, InGameProtocolRoundTrip);
        yield return TestCase.Sync("in-game race navigation follows host, member and room lifecycle journeys", TestSuite.Flow, InGameNavigationJourney);
        yield return TestCase.Sync("race client rejects late updates from a room left before joining another room", TestSuite.Flow, CrossRoomUpdateIsolation);
        yield return TestCase.Sync("race deterministic core derives stable domains, counts events, rolls independent chances and accumulates fixed chances", TestSuite.Core, DeterministicCore);
        yield return TestCase.Async("race voice announces main and attached groups once, queues players in order and clears obsolete work", TestSuite.Flow, VoiceAnnouncementJourney);
        yield return TestCase.Sync("race rooms share a 146x rule profile across game patches and reject incompatible protocols", TestSuite.Core, TerrariaCompatibilityBoundary);
    }

    private static async Task RandomWorldJourney(CancellationToken token)
    {
        var service = new GenerationProbe();
        var log = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        using var generator = new RaceWorldGenerator(service, new WindowsRaceWorldFileWorkspace(log), log);
        var world = Publish("1234", "host", "probe").WorldSettings;
        var result = await generator.GenerateAsync(world, null, "English", new Progress<int>(), token);
        Check.True(result.Succeeded);
        Check.Equal(2, service.Generated);
        Check.Equal(service.Candidate, result.Seed!.SeedText);
        var manager = new RaceRoomManager(new InMemoryRaceRecordStore());
        var created = Success(manager.CreateRoom(new RaceRoomCreateRequest("host", RaceTerrariaCompatibility.Id)));
        var state = Success(manager.PublishWorldFile(Publish(created.RoomCode, "host", "probe") with { Seed = result.Seed }));
        Check.Equal(new RaceSeedAssignment(service.Candidate, RaceSeedSource.HostGenerated), state.Seed);
        var fixedResult = await generator.GenerateAsync(world, "fixed-42", "English", new Progress<int>(), token);
        Check.Equal(new RaceSeedAssignment("fixed-42", RaceSeedSource.Fixed), fixedResult.Seed);
        Check.Equal(2, service.Batches);
    }

    private sealed class GenerationProbe : ITerrariaRaceWorldGenerationService
    {
        public string Candidate = "";
        public int Generated;
        public int Batches;

        public Task<TerrariaRaceSeedFilterBatchResult> FilterSeedBatchAsync(AutoCreateWorldSettings settings,
            IReadOnlyList<string> seeds, CancellationToken token, int initialConsecutiveCandidateFailures = 0)
        {
            Batches++;
            Check.Equal(Math.Max(1, Environment.ProcessorCount * 4 / 5), seeds.Count);
            Check.True(settings.EnablePyramidFilter);
            Check.Equal(AutoCreatePyramidFilterItem.FlyingCarpetMask, settings.PyramidFilterItemMask);
            Candidate = seeds[^1];
            var predictions = seeds.Select(_ => WorldSeedFilterPrediction.Rejected("not matched", null)).ToArray();
            predictions[^1] = WorldSeedFilterPrediction.Accepted("matched", null);
            return Task.FromResult(TerrariaRaceSeedFilterBatchResult.Classify(seeds, predictions, initialConsecutiveCandidateFailures));
        }

        public Task<TerrariaRaceWorldGenerationResult> GenerateAndInstallAsync(AutoCreateWorldSettings settings,
            string seed, string name, string? language, CancellationToken token, IProgress<int>? progress = null,
            int progressMaximum = 80, bool seedFilterAlreadyAccepted = false)
        {
            if (seed == "fixed-42")
            {
                Check.False(seedFilterAlreadyAccepted);
                return Task.FromResult(TerrariaRaceWorldGenerationResult.Success(name + ".wld"));
            }
            Check.True(seedFilterAlreadyAccepted);
            Check.Equal(Candidate, seed);
            if (++Generated == 1) return Task.FromResult(TerrariaRaceWorldGenerationResult.Failure("retry", true));
            return Task.FromResult(TerrariaRaceWorldGenerationResult.Success(name + ".wld"));
        }

        public void Dispose() { }
    }

    private static async Task RoomExit(CancellationToken token)
    {
        await using var connection = new RaceClientSession();
        var unblocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        List<string> order = [];
        var room = new RaceRoomSession(connection, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
            async () => { await unblocked.Task.WaitAsync(token); order.Add("stopped"); },
            () => { order.Add("unlock"); throw new IOException("test cleanup failure"); },
            () => { order.Add("restored"); return Task.CompletedTask; });
        var first = room.ExitAsync(RoomExitReason.RemoteExit);
        Check.True(ReferenceEquals(first, room.ExitAsync(RoomExitReason.Leave)));
        Check.True(room.Exiting);
        var join = await room.JoinAsync("", new("0123", "member", RaceTerrariaCompatibility.Id));
        Check.Equal("busy", join.ErrorCode);
        var shutdown = room.StopAsync();
        Check.False(shutdown.IsCompleted);
        unblocked.SetResult();
        await shutdown.WaitAsync(token);
        Check.Sequence(new[] { "stopped", "unlock", "restored" }, order);
    }

    private static async Task PreparationLifetime(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var lane = new RacePreparation(Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, "test");
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int duplicate = 0;
        lane.Start("first", async token =>
        {
            started.SetResult();
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { await release.Task.WaitAsync(timeout.Token); }
        });
        await started.Task.WaitAsync(timeout.Token);
        lane.Start("first", _ => { Interlocked.Increment(ref duplicate); return Task.CompletedTask; });
        lane.Start("second", _ => { entered.SetResult(); return Task.CompletedTask; });
        Check.False(entered.Task.IsCompleted);
        release.SetResult();
        await entered.Task.WaitAsync(timeout.Token);
        await lane.StopAsync();
        Check.Equal(0, duplicate);

        var host = new RaceHostOperation();
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var generating = host.RunAsync(async token =>
        {
            try { await Task.Delay(Timeout.Infinite, token); }
            catch (OperationCanceledException) { await cleanup.Task.WaitAsync(timeout.Token); }
            return "cancelled";
        }, "busy");
        Check.Equal("busy", await host.RunAsync(_ => Task.FromResult("duplicate"), "busy"));
        var stopping = host.StopAsync();
        Check.False(stopping.IsCompleted);
        cleanup.SetResult();
        await stopping.WaitAsync(timeout.Token);
        Check.Equal("cancelled", await generating);
    }

    private static async Task ProgressJourney(CancellationToken cancellationToken)
    {
        var manager = new RaceRoomManager(new InMemoryRaceRecordStore());
        var room = Success(manager.CreateRoom(new RaceRoomCreateRequest("host", RaceTerrariaCompatibility.Id)));
        var preparing = Success(manager.PublishWorldFile(Publish(room.RoomCode, "host", "transport")));
        var running = preparing with { ScheduledStartUtc = DateTimeOffset.UtcNow, Status = RaceRoomStatus.Running };
        var session = new ProgressSession(running);
        var failures = new System.Collections.Concurrent.ConcurrentQueue<string>();
        await using var transport = new RaceProgressTransport(session, _ => { }, (ex, text) => failures.Enqueue(text + ex));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task first = transport.Reset(preparing, "host", token => ready.Task.WaitAsync(token));
        Task fromWorldInstall = transport.Reset(preparing, "host");
        Check.True(ReferenceEquals(first, fromWorldInstall));
        var statuses = ApplicationFlowTests.CreateFinalMainStatuses(ApplicationFlowTests.CreateFinalMainRouteSettings(false), 1, null);
        transport.QueueDeath(room.RoomCode, "host", "lost");
        transport.QueueReports(room.RoomCode, "host", statuses, true);
        transport.QueueReports(room.RoomCode, "host", statuses, true);
        Check.Equal(0, session.Events.Count);
        ready.SetResult(true);
        await session.DeathPending.Task.WaitAsync(timeout.Token);
        await session.FirstSplit.Task.WaitAsync(timeout.Token);
        Check.Sequence(new[] { "reset", "start", "split" }, session.Events);
        Check.Equal(2, session.DeathIds.Count);
        Check.True(session.DeathIds[0] != Guid.Empty && session.DeathIds[0] == session.DeathIds[1]);
        await transport.Reset(running, "host");
        await session.NextRun.Task.WaitAsync(timeout.Token);
        Check.Sequence(new[] { "reset", "start", "split", "cancel", "reset" }, session.Events);
        Check.True(session.RunIds[0] != session.RunIds[1]);
        Check.True(failures.IsEmpty);
        var rejected = new ProgressSession(running) { RejectStart = true, LostFinalReplies = 5 };
        await using var dropped = new RaceProgressTransport(rejected, _ => { },
            (ex, text) => failures.Enqueue(text + ex), new AcceleratedRetryClock());
        await dropped.Reset(running, "host");
        dropped.QueueReports(room.RoomCode, "host", statuses, true);
        await rejected.FirstSplit.Task.WaitAsync(timeout.Token);
        var next = ApplicationFlowTests.CreateFinalMainStatuses(ApplicationFlowTests.CreateFinalMainRouteSettings(false), 1, 2);
        dropped.QueueReports(room.RoomCode, "host", next, true);
        await rejected.FinalSplit.Task.WaitAsync(timeout.Token);
        Check.Sequence(new[] { "reset", "start", "split" }.Concat(Enumerable.Repeat("split", 6)), rejected.Events);
        Check.Equal(1, rejected.FinalAttempts.Distinct().Count());
        Check.True(failures.IsEmpty);
    }

    private sealed class AcceleratedRetryClock : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            base.CreateTimer(callback, state, TimeSpan.FromMilliseconds(1), period);
    }

    private static void PartialProgress()
    {
        var settings = AppSettingsDefaults.Create();
        var controller = new ApplicationController(settings, new SettingsSnapshotFactory());
        controller.HandleSystemEvent(new RaceModeSystemEvent(true));
        controller.HandleSystemEvent(new RacePackageSystemEvent("ROOM", "7"));
        var statuses = controller.ViewState.DisplayStatuses.ToArray();
        int index = Array.FindIndex(statuses, s => s.Definition.IconFileNames.Count > 1 &&
            s.Definition.IconKeys.Count > 1 && s.Definition.IconLightingConditions.Count == 0);
        Check.True(index >= 0);
        var status = new SplitStatus(statuses[index].Definition);
        var fact = status.Definition.Condition.GetFactConditions().First();
        status.TryComplete(CoreAndRunTests.Facts((fact.FactKey, true)), TimeSpan.FromSeconds(12), index);
        statuses[index] = SplitStatusSnapshot.FromStatus(status);
        var world = ApplicationFlowTests.Snapshot(CoreAndRunTests.Facts());
        var snapshot = new RuntimeRunSnapshot(new(SplitTimerPhase.Running, TimeSpan.Zero, 1), statuses, index, 10, 1);
        var update = new RuntimeWatcherSystemEvent(new WatcherPollNotification(world, world,
            TerrariaSplit.Application.Diagnostics.TerrariaWatcherDiagnosticsDefaults.Empty, snapshot,
            [], controller.MinimumAcceptedRuntimeCommandSequence, 10, null));
        Check.True(controller.HandleSystemEvent(update).Effects is [QueueRaceProgressReportsEffect(false, false)]);
        var report = RaceSplitReportFactory.CreateProgressReports("ROOM", "host",
            controller.ViewState.DisplayStatuses, DateTimeOffset.UtcNow).Single();
        Check.False(report.IsSplitComplete);
        Check.Equal(12000L, report.ElapsedMilliseconds);
        Check.Equal(0, controller.HandleSystemEvent(update).Effects.Count);
    }

    private sealed class ProgressSession(RaceRoomState room) : IRaceProgressSession
    {
        public bool IsInRoom => true;
        public RaceServerConnectionStatus ConnectionStatus => RaceServerConnectionStatus.Connected;
        public readonly TaskCompletionSource DeathPending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource FirstSplit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource FinalSplit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool RejectStart { get; init; }
        public int LostFinalReplies { get; init; }
        public readonly List<RaceSplitReport> FinalAttempts = [];
        public readonly TaskCompletionSource NextRun = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly List<Guid> DeathIds = new();
        public readonly List<string> RunIds = new();
        public readonly System.Collections.Concurrent.ConcurrentQueue<string> Events = new();
        private readonly RaceRoomProgressState state = new(room.RoomCode, room.Status, [], [], room.LastUpdatedAtUtc);

        public Task<RaceOperationResult<RaceRoomProgressState>> ResetProgressAsync(long revision, string id, CancellationToken token)
        {
            Events.Enqueue("reset");
            RunIds.Add(id);
            if (RunIds.Count == 2) NextRun.TrySetResult();
            return Task.FromResult(RaceOperationResult<RaceRoomProgressState>.Success(state));
        }

        public Task<RaceOperationResult<RaceRoomProgressState>> ReportStartAsync(RaceRunStartReport report, CancellationToken token)
        {
            Events.Enqueue("start");
            if (RejectStart) return Task.FromResult(RaceOperationResult<RaceRoomProgressState>.Failure(RaceErrors.InvalidRequest, "test"));
            return Task.FromResult(RaceOperationResult<RaceRoomProgressState>.Success(state));
        }

        public Task<RaceOperationResult<RaceRoomProgressState>> ReportSplitAsync(RaceSplitReport report, CancellationToken token)
        {
            Events.Enqueue("split");
            FirstSplit.TrySetResult();
            if (report.SplitIndex == 2)
            {
                FinalAttempts.Add(report);
                if (FinalAttempts.Count <= LostFinalReplies)
                {
                    if (FinalAttempts.Count % 2 == 0) throw new TimeoutException("Lost final reply");
                    return Task.FromResult(RaceOperationResult<RaceRoomProgressState>.Failure(RaceErrors.ServerCapacity, "busy"));
                }
                FinalSplit.TrySetResult();
            }
            return Task.FromResult(RaceOperationResult<RaceRoomProgressState>.Success(state));
        }

        public async Task<RaceOperationResult<RaceRoomState>> ReportDeathAsync(RaceDeathReport report, CancellationToken token)
        {
            DeathIds.Add(report.EventId);
            if (DeathIds.Count == 1) throw new TimeoutException("Lost response");
            DeathPending.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { Events.Enqueue("cancel"); }
            return RaceOperationResult<RaceRoomState>.Success(room);
        }
    }

    private static async Task BossPenaltyRetries(CancellationToken cancellationToken)
    {
        var manager = new RaceRoomManager(new InMemoryRaceRecordStore());
        RaceRoomState room = Success(manager.CreateRoom(new RaceRoomCreateRequest("host", RaceTerrariaCompatibility.Id)));
        RaceRoomState published = Success(manager.PublishWorldFile(Publish(room.RoomCode, "host", "penalty")));
        RaceRoomState running = published with
        {
            Status = RaceRoomStatus.Running,
            StartSequence = 1,
            WorldSettings = published.WorldSettings! with { BossFailurePenaltyEnabled = true }
        };
        var settlements = new RaceCoordinator.BossPenaltySettlements();
        string digest = running.Determinism!.CreateDigest();
        const RaceBossPenaltyKind kind = RaceBossPenaltyKind.WallOfFlesh;
        string first = RaceBossPenalty.CreateActionValue(kind, digest, 540_000, 7);
        string second = RaceBossPenalty.CreateActionValue(RaceBossPenaltyKind.Twins, digest, 450_000, 8);
        string combined = RaceBossPenalty.CreateActionValue(kind | RaceBossPenaltyKind.Twins, digest, 990_000, 10);
        string disabled = RaceBossPenalty.CreateActionValue(RaceBossPenaltyKind.Plantera, digest, 630_000, 9);
        var timer = new WatcherRuntimeProcessor(TimeSpan.Zero);
        const string defeat = "event:penalty-defeat";
        timer.SetDefinitions([
            new SplitDefinition("wall", "Wall", SplitCondition.Fact(defeat), [], [], []),
            new SplitDefinition("twins", "Twins", SplitCondition.Fact("event:twins"), [], [], [])]);
        var won = ApplicationFlowTests.Snapshot(CoreAndRunTests.Facts((defeat, true)));
        Task<bool> Apply(TimeSpan penalty, Task<bool> confirmation, CancellationToken token)
        {
            var receipt = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            timer.ApplyCommand(RuntimeCommand.AddElapsedPenalty(penalty) with { PenaltyConfirmation = confirmation },
                1000, receipt);
            return receipt.Task;
        }
        TimeSpan Elapsed() => timer.CaptureSnapshot(1000).ElapsedAt(1000);

        RaceCoordinator.BossPenaltySettlements.Entry? Begin(RaceRoomState state, string value) =>
            settlements.Begin(state, value, Apply, cancellationToken);

        int confirmations = 0;
        int defeats = 0;
        var request = new GameThreadRequest<TerrariaRaceWorldLockResult>();
        Task<TerrariaRaceWorldLockResult> Settle(RaceBossPenaltyKind bosses, string package, long id, CancellationToken token)
        {
            Check.Equal(kind, bosses);
            Check.Equal(digest, package);
            Check.Equal(7L, id);
            confirmations++;
            if (request.TryBegin())
            {
                defeats++;
                var beforeReceipt = timer.Tick(won, 1000, []);
                Check.False(beforeReceipt.Snapshot.Statuses[0].IsCompleted);
                Check.False(request.TryCancelBeforeStart(TerrariaRaceWorldLockResult.Failure("late timeout")));
                request.Complete(TerrariaRaceWorldLockResult.Success());
                throw new IOException("The first game receipt was lost.");
            }
            return request.Completion;
        }

        Check.True(Begin(running with { WorldSettings = published.WorldSettings }, first) is null);
        Check.True(Begin(running, disabled) is null);
        Check.True(Begin(running, combined) is null);
        Check.True(Begin(running, first.Replace(digest, "old-digest")) is null);
        Check.Equal(TimeSpan.Zero, Elapsed());
        var pending = Begin(running, first)!;
        Check.True(ReferenceEquals(pending, Begin(running, first)));
        Check.True(await pending.SettleAsync(() => running, Settle, cancellationToken) is null);
        Check.Equal(0, confirmations);
        timer.ApplyCommand(RuntimeCommand.CompleteNextSplitManually(), 1000);
        timer.Tick(ApplicationFlowTests.Snapshot(CoreAndRunTests.Facts((defeat, false))), 1000, []);
        var charged = Begin(running, first)!;
        Check.True(await charged.Reserved);
        Check.Equal(TimeSpan.Zero, Elapsed());
        Check.True(Begin(running, RaceBossPenalty.CreateActionValue(kind, digest, 500_000, 7)) is null);
        Check.True(await charged.SettleAsync(() => running, Settle, cancellationToken) is { Succeeded: true });
        Check.Equal(2, confirmations);
        Check.Equal(1, defeats);
        Check.True(Begin(running, first) is null);
        var other = Begin(running, second)!;
        var delayed = new GameThreadRequest<TerrariaRaceWorldLockResult>();
        Check.True(await other.SettleAsync(() => running,
            (_, _, _, _) =>
            {
                delayed.TryCancelBeforeStart(TerrariaRaceWorldLockResult.Failure("no game callback"));
                return delayed.Completion;
            },
            cancellationToken) is { Succeeded: false });
        if (delayed.TryBegin()) defeats++;
        Check.Equal(1, defeats);
        var afterReceipt = timer.Tick(won, 1000, []);
        Check.Equal(TimeSpan.FromSeconds(540), afterReceipt.Snapshot.Statuses[0].Time);
        Check.Equal(1, afterReceipt.Events.Count(item => item.Kind == RunEventKind.SplitCompleted));
        Check.Equal(TimeSpan.FromSeconds(540), Elapsed());
        Check.False(RaceBossPenalty.CultistDisengaged(true, false, 3360, 4480));
        Check.True(RaceBossPenalty.CultistDisengaged(true, false, 3360, 4481));
        Check.True(RaceBossPenalty.CultistDisengaged(true, true, 0, 0));
        Check.True(RaceBossPenalty.CultistDisengaged(false, false, 0, 0));
        Check.True(RaceBossPenalty.TryCreateSchedule(new int[RaceBossPenalty.ScheduleValueCount], out var zero));
        var free = running with { WorldSettings = running.WorldSettings! with { BossPenaltySchedule = zero!.Encode() } };
        string zeroAction = RaceBossPenalty.CreateActionValue(zero, kind, digest, 0, 11);
        Check.True(Begin(running, zeroAction) is null);
        var noCharge = Begin(free, zeroAction)!;
        Check.True(await noCharge.Reserved);
        Check.True(await noCharge.SettleAsync(() => free, (_, _, _, _) =>
            Task.FromResult(TerrariaRaceWorldLockResult.Success()), cancellationToken) is { Succeeded: true });
        timer.Tick(won, 1000, []);
        Check.True(Begin(free, zeroAction) is null);
        Check.Equal(TimeSpan.FromSeconds(540), Elapsed());
        var restarted = running with { StartSequence = 2 };
        Check.False(charged.Race.Matches(restarted));
        var retry = Begin(running, second)!;
        Check.True(await retry.SettleAsync(() => restarted, Settle, cancellationToken) is null);
        timer.Tick(ApplicationFlowTests.Snapshot(CoreAndRunTests.Facts()), 1000, []);
        Check.Equal(TimeSpan.FromSeconds(540), Elapsed());
        Check.True(Begin(restarted, first) is not null);
    }

    private static void TerrariaCompatibilityBoundary()
    {
        var manager = new RaceRoomManager(new InMemoryRaceRecordStore());
        RaceOperationResult<RaceRoomState> obsoleteCreate = manager.CreateRoom(
            new RaceRoomCreateRequest("obsolete", "terraria-1.4.5.6-win-x86-mvid-obsolete"));
        Check.Equal(RaceErrors.IncompatibleTerraria, obsoleteCreate.ErrorCode);

        RaceRoomState created = Success(manager.CreateRoom(
            new RaceRoomCreateRequest("host", RaceTerrariaCompatibility.Id)));
        RaceOperationResult<RaceRoomState> obsoleteJoin = manager.JoinRoom(
            new RaceRoomJoinRequest(created.RoomCode, "obsolete", "terraria-1.4.5.6-win-x86-mvid-obsolete"));
        Check.Equal(RaceErrors.IncompatibleTerraria, obsoleteJoin.ErrorCode);
        Check.True(RaceTerrariaCompatibility.IsSupportedVersion(" 1.4.6.1 "));
        Check.True(RaceTerrariaCompatibility.IsSupportedVersion("1.4.6.2"));
        Check.True(RaceTerrariaCompatibility.IsSupportedVersion("1.4.6.99"));
        Check.False(RaceTerrariaCompatibility.IsSupportedVersion("1.4.7.0"));
        Check.False(RaceTerrariaCompatibility.IsSupportedVersion("1.4.5.8"));
        Check.Equal(RaceErrors.IncompatibleTerraria, manager.JoinRoom(new RaceRoomJoinRequest(created.RoomCode, "old1458",
            "terraria-1.4.5.8-win-x86-mvid-2c29f6c34bd94add9c58da159804e083")).ErrorCode);
        Check.False(RaceTerrariaCompatibility.IsSupportedVersion("1.4.5.7"));
        Check.Equal(RaceTerrariaCompatibility.Id, RaceDeterminismProtocol.TerrariaCompatibilityId);
        Check.Equal(RaceErrors.IncompatibleTerraria, manager.JoinRoom(new RaceRoomJoinRequest(created.RoomCode, "old1461",
            "terraria-1.4.6.1-win-x86-mvid-316ae3eded524207a7cf8c70fc902a47")).ErrorCode);
        RaceRoomState joined = Success(manager.JoinRoom(new RaceRoomJoinRequest(created.RoomCode, "member1462", RaceTerrariaCompatibility.Id)));
        Check.Equal(2, joined.Players.Count);
        foreach (string version in new[] { "1.4.6.1", "1.4.6.2", "1.4.6.99" })
        {
            RaceWorldFilePublishRequest request = Publish(created.RoomCode, "host", "mixed");
            RaceRoomState published = Success(manager.PublishWorldFile(request with { WorldSettings = request.WorldSettings with { TerrariaVersion = version } }));
            Check.Equal(version, published.WorldSettings!.TerrariaVersion);
            Check.Equal(RaceTerrariaCompatibility.Id, published.Determinism!.TerrariaCompatibilityId);
        }
    }

    private static void InGameProtocolRoundTrip()
    {
        string longValue = "玩家 name with spaces " + new string('界', 12_000);
        var snapshot = new RaceInGameSnapshot(
            42,
            true,
            RaceInGamePageKind.Progress,
            "Race 设置",
            "正在生成 world",
            "返回",
            [
                new RaceInGameControl(
                    "nickname",
                    RaceInGameControlKind.TextField,
                    "用户名",
                    longValue,
                    true,
                    false,
                    0,
                    20,
                    false,
                    "identity",
                    "Images/UI/WorldCreation/IconRandomSeed",
                    "支持中文 description"),
                new RaceInGameControl(
                    "progress",
                    RaceInGameControlKind.Progress,
                    "进度",
                    string.Empty,
                    false,
                    false,
                    73,
                    0,
                    true,
                    string.Empty)
            ]);

        RaceInGameSnapshot decoded = RaceInGameProtocol.DecodeSnapshot(
            RaceInGameProtocol.EncodeSnapshot(snapshot));
        Check.Equal(42L, decoded.Revision);
        Check.Equal(RaceInGamePageKind.Progress, decoded.PageKind);
        Check.Equal("Race 设置", decoded.Title);
        Check.Equal("返回", decoded.CloseLabel);
        Check.Equal(longValue, decoded.Controls[0].Value);
        Check.Equal("identity", decoded.Controls[0].LayoutGroup);
        Check.Equal(
            "Images/UI/WorldCreation/IconRandomSeed",
            decoded.Controls[0].IconPath);
        Check.Equal("支持中文 description", decoded.Controls[0].Description);
        Check.Equal(73, decoded.Controls[1].ProgressValue);

        RaceInGameAction[] actions = RaceInGameProtocol.DecodeActions(
            RaceInGameProtocol.EncodeActions(
            [
                new RaceInGameAction(7, 42, "nickname", RaceInGameActionKind.TextSubmitted, "新 玩家"),
                new RaceInGameAction(8, 42, "join", RaceInGameActionKind.Activate, string.Empty)
            ]));
        Check.Sequence([7L, 8L], actions.Select(action => action.ActionId));
        Check.True(actions.All(action => action.SnapshotRevision == 42));
        Check.Throws<InvalidDataException>(() => RaceInGameProtocol.DecodeSnapshot("not-base64"));
        Check.Throws<InvalidDataException>(() => RaceInGameProtocol.EncodeSnapshot(
            new RaceInGameSnapshot(
                43,
                true,
                RaceInGamePageKind.WorldFilters,
                "Race",
                string.Empty,
                "Back",
                [
                    new RaceInGameControl(
                        "too-long",
                        RaceInGameControlKind.Label,
                        new string('x', 70_000),
                        string.Empty,
                        false,
                        false,
                        0,
                        0,
                        true,
                        string.Empty)
                ])));

        (RaceBossPenaltyKind Kind, int Life, int MaximumLife, int GameMode, long Expected)[] cases =
        [
            (RaceBossPenaltyKind.Skeletron, 50, 100, 0, 210_000L),
            (RaceBossPenaltyKind.Skeletron, 50, 100, 1, 262_500L),
            (RaceBossPenaltyKind.Skeletron, 50, 100, 2, 315_000L),
            (RaceBossPenaltyKind.Skeletron, 50, 100, 3, 105_000L),
            (RaceBossPenaltyKind.Skeletron, 150, 100, 0, 300_000L),
            (RaceBossPenaltyKind.WallOfFlesh, 50, 100, 0, 240_000L),
            (RaceBossPenaltyKind.WallOfFlesh, 50, 100, 1, 300_000L),
            (RaceBossPenaltyKind.WallOfFlesh, 50, 100, 2, 360_000L),
            (RaceBossPenaltyKind.WallOfFlesh, 50, 100, 3, 120_000L),
            (RaceBossPenaltyKind.WallOfFlesh, 150, 100, 0, 360_000L),
            (RaceBossPenaltyKind.WallOfFlesh, 0, 100, 2, 0L),
            (RaceBossPenaltyKind.SkeletronPrime, 50, 100, 0, 180_000L),
            (RaceBossPenaltyKind.Twins, 50, 100, 0, 210_000L),
            (RaceBossPenaltyKind.Destroyer, 50, 100, 0, 150_000L),
            (RaceBossPenaltyKind.Plantera, 50, 100, 0, 300_000L),
            (RaceBossPenaltyKind.Golem, 50, 100, 0, 300_000L),
            (RaceBossPenaltyKind.LunaticCultist, 50, 100, 0, 300_000L)
        ];
        foreach ((RaceBossPenaltyKind kind, int life, int maximumLife, int gameMode, long expected) in cases)
        {
            Check.Equal(
                expected,
                RaceBossPenalty.CalculateMilliseconds(kind, life, maximumLife, gameMode));
        }

        foreach (var classic in cases.Where(c => c.GameMode == 0 && c.Life == 50))
        {
            foreach (var (mode, percent) in new[] { (0, 100), (1, 125), (2, 150), (3, 50) })
            {
                Check.Equal(classic.Expected * percent / 100,
                    RaceBossPenalty.CalculateMilliseconds(classic.Kind, 50, 100, mode));
                Check.Equal(0L, RaceBossPenalty.CalculateMilliseconds(classic.Kind, 0, 100, mode));
            }
            int withoutKind = RaceBossPenalty.AllKindsMask & ~(int)classic.Kind;
            Check.False(RaceBossPenalty.AreKindsEnabled(withoutKind, classic.Kind));
            foreach (var other in cases.Where(c => c.GameMode == 0 && c.Life == 50 && c.Kind != classic.Kind))
                Check.True(RaceBossPenalty.AreKindsEnabled(withoutKind, other.Kind));
        }

        string encodedSchedule = RaceBossPenalty.DefaultSchedule.Encode();
        Check.Equal(
            encodedSchedule,
            RaceBossPenaltyConfiguration.Encode(new RaceBossPenaltySettings()));
        Check.True(RaceBossPenalty.TryParseSchedule(encodedSchedule, out RaceBossPenaltySchedule? parsedSchedule));
        Check.Equal(encodedSchedule, parsedSchedule.Encode());
        Check.False(RaceBossPenalty.TryParseSchedule("1;1,2,3", out _));
        Check.True(RaceBossPenalty.TryCreateSchedule(
            Enumerable.Repeat(1, RaceBossPenalty.ScheduleValueCount).ToArray(),
            out RaceBossPenaltySchedule? customSchedule));
        Check.Equal(RaceBossPenalty.AllKindsMask, RaceBossPenalty.NormalizeEnabledKinds(-1));
        Check.True(RaceBossPenalty.AreKindsEnabled(
            RaceBossPenalty.AllKindsMask & ~(int)RaceBossPenaltyKind.Plantera,
            RaceBossPenaltyKind.Skeletron));
        Check.False(RaceBossPenalty.AreKindsEnabled(
            RaceBossPenalty.AllKindsMask & ~(int)RaceBossPenaltyKind.Plantera,
            RaceBossPenaltyKind.Plantera));
        Check.Equal(
            1_500L,
            RaceBossPenalty.CalculateMilliseconds(
                customSchedule,
                RaceBossPenaltyKind.Skeletron,
                50,
                100,
                3));

        Check.True(RaceBossPenalty.IsValidMilliseconds(RaceBossPenaltyKind.Skeletron, 450_000L));
        Check.False(RaceBossPenalty.IsValidMilliseconds(RaceBossPenaltyKind.Skeletron, 450_001L));
        Check.True(RaceBossPenalty.IsValidMilliseconds(RaceBossPenaltyKind.WallOfFlesh, 540_000L));
        Check.False(RaceBossPenalty.IsValidMilliseconds(RaceBossPenaltyKind.WallOfFlesh, 540_001L));
        Check.True(RaceBossPenalty.IsValidMilliseconds(RaceBossPenaltyKind.Plantera, 630_000L));
        Check.False(RaceBossPenalty.IsValidMilliseconds(RaceBossPenaltyKind.Plantera, 630_001L));
        RaceBossPenaltyKind penaltyKinds =
            RaceBossPenaltyKind.WallOfFlesh |
            RaceBossPenaltyKind.Twins;
        Check.True(RaceBossPenalty.IsValidMilliseconds(penaltyKinds, 990_000L));
        Check.False(RaceBossPenalty.IsValidMilliseconds(penaltyKinds, 990_001L));
        string penaltyAction = RaceBossPenalty.CreateActionValue(
            penaltyKinds,
            "CURRENT",
            600_000L,
            17L);
        Check.True(RaceBossPenalty.TryParseActionValue(
            penaltyAction,
            "CURRENT",
            out RaceBossPenaltyKind parsedKind,
            out long parsedPenalty,
            out long parsedSettlementId));
        Check.Equal(penaltyKinds, parsedKind);
        Check.Equal(600_000L, parsedPenalty);
        Check.Equal(17L, parsedSettlementId);
        Check.False(RaceBossPenalty.TryParseActionValue(
            penaltyAction,
            "STALE",
            out _,
            out _,
            out _));
    }

    private static void CrossRoomUpdateIsolation()
    {
        Check.True(RaceClientSession.IsRoomUpdateForCurrentRoom(null, "OLD1"));
        Check.True(RaceClientSession.IsRoomUpdateForCurrentRoom("NEW2", "new2"));
        Check.False(RaceClientSession.IsRoomUpdateForCurrentRoom("NEW2", "OLD1"));

        var manager = new RaceRoomManager(new InMemoryRaceRecordStore());
        RaceRoomState room = Success(manager.CreateRoom(new RaceRoomCreateRequest("host", RaceTerrariaCompatibility.Id)));
        Check.True(room.MatchesPackage(room.RoomCode, room.InstanceId, room.PackageRevision));
        Check.False(room.MatchesPackage(room.RoomCode, Guid.NewGuid().ToString("N"), room.PackageRevision));
        Check.False(room.MatchesPackage(room.RoomCode, room.InstanceId, room.PackageRevision + 1));
        RaceOperationResult<RaceRoomState> missingRoom =
            RaceOperationResult<RaceRoomState>.Failure(
                "room_not_found",
                "Room no longer exists.");
        Check.True(RaceClientSession.ShouldClearRoomAfterResumeFailure(
            room,
            "host",
            room.RoomCode,
            "host",
            missingRoom));
        Check.False(RaceClientSession.ShouldClearRoomAfterResumeFailure(
            room,
            "host",
            "OTHER",
            "host",
            missingRoom));
        Check.False(RaceClientSession.ShouldClearRoomAfterResumeFailure(
            room,
            "host",
            room.RoomCode,
            "host",
            RaceOperationResult<RaceRoomState>.Success(room)));
    }

    private static void HostAllIconsReachMember()
    {
        using var directory = new TestDirectory();
        string hostIconDirectory = directory.Combine("房主 图标");
        Directory.CreateDirectory(hostIconDirectory);
        string eyeIconPath = Path.Combine(hostIconDirectory, "眼球 自定义.png");
        string eaterIconPath = Path.Combine(hostIconDirectory, "世界吞噬者 自定义.png");
        byte[] eyeIconData = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
        byte[] eaterIconData = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAusB9Y9Z1pEAAAAASUVORK5CYII=");
        File.WriteAllBytes(eyeIconPath, eyeIconData);
        File.WriteAllBytes(eaterIconPath, eaterIconData);

        var hostSettings = new AppSettings
        {
            Route = new RouteSettings
            {
                SplitRoute =
                [
                    new SplitRouteEntry
                    {
                        Id = "pre-hardmode-bosses",
                        Enabled = true,
                        DisplayName = "Pre-hardmode bosses",
                        Condition = SplitCondition.All(
                        [
                            SplitCondition.Fact("boss:eye-of-cthulhu:defeated"),
                            SplitCondition.Fact("boss:eater-of-worlds:defeated")
                        ]),
                        IconTargetIds = ["boss:eye-of-cthulhu", "boss:eater-of-worlds"],
                        IconOverride = new SplitIconOverride
                        {
                            Source = SplitIconOverrideSource.All,
                            FilePath = directory.Combine("hidden-host-only.png"),
                            AllIconFilePaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                            {
                                ["boss:eye-of-cthulhu"] = eyeIconPath,
                                ["boss:eater-of-worlds"] = eaterIconPath
                            }
                        }
                    }
                ]
            }
        };

        RaceRoutePayload payload = RaceRoutePayloadFactory.Create(hostSettings);
        Check.False(payload.SerializedRouteJson.Contains(hostIconDirectory, StringComparison.OrdinalIgnoreCase));
        Check.False(payload.SerializedRouteJson.Contains("hidden-host-only.png", StringComparison.OrdinalIgnoreCase));
        Check.Equal(
            Convert.ToBase64String(eyeIconData),
            payload.Icons.Single(icon => icon.Key == "boss:eye-of-cthulhu").DataBase64);
        Check.Equal(
            Convert.ToBase64String(eaterIconData),
            payload.Icons.Single(icon => icon.Key == "boss:eater-of-worlds").DataBase64);

        string memberCache = directory.Combine("member", "Data", "RaceIcons");
        var controller = new RaceRouteOverrideController(new CloningSettingsSnapshotFactory(), memberCache);
        bool applied = controller.TryApply(
            new AppSettings(),
            payload,
            out AppSettings memberSettings,
            out string detail);
        if (!applied)
        {
            throw new InvalidOperationException(detail);
        }

        SplitRouteEntry memberEntry = memberSettings.Route.SplitRoute.Single();
        string memberEyePath = memberEntry.IconOverride.AllIconFilePaths["boss:eye-of-cthulhu"];
        string memberEaterPath = memberEntry.IconOverride.AllIconFilePaths["boss:eater-of-worlds"];
        Check.True(memberEyePath.StartsWith(memberCache, StringComparison.OrdinalIgnoreCase));
        Check.True(memberEaterPath.StartsWith(memberCache, StringComparison.OrdinalIgnoreCase));
        Check.Sequence(eyeIconData, File.ReadAllBytes(memberEyePath));
        Check.Sequence(eaterIconData, File.ReadAllBytes(memberEaterPath));
        Check.Sequence(
            [memberEyePath, memberEaterPath],
            SplitCatalog.Build(memberSettings).Single().IconFileNames);

        string routeCacheDirectory = Path.GetDirectoryName(memberEyePath)!;
        Check.True(controller.Clear());
        Check.False(Directory.Exists(routeCacheDirectory));
    }

    private static void InGameNavigationJourney()
    {
        var navigation = new RaceInGameNavigator();
        Check.Equal(RaceInGamePage.Entry, navigation.Current);
        Check.True(navigation.TryMove(RaceInGameTransition.SelectHost, isHost: false));
        Check.True(navigation.TryMove(RaceInGameTransition.SelectRandomWorld, isHost: false));
        Check.True(navigation.TryMove(RaceInGameTransition.OpenSeedSettings, isHost: false));
        Check.True(navigation.TryMove(RaceInGameTransition.BackToWorldSettings, isHost: false));
        Check.True(navigation.TryMove(RaceInGameTransition.OpenFilterSettings, isHost: false));
        Check.True(navigation.TryMove(RaceInGameTransition.RoomPrepared, isHost: true));
        Check.Equal(
            RaceInGamePage.RoomPreparation,
            navigation.Resolve(RacePanelRole.Host, roomOpen: true, isHost: true));
        Check.True(navigation.TryMove(RaceInGameTransition.RaceStarted, isHost: true));
        Check.True(navigation.TryMove(RaceInGameTransition.OpenRoomManagement, isHost: true));
        Check.True(navigation.TryMove(RaceInGameTransition.RoomPrepared, isHost: true));
        Check.True(navigation.TryMove(RaceInGameTransition.RoomExited, isHost: true));
        Check.Equal(RaceInGamePage.Entry, navigation.Current);

        navigation.Reset(roomOpen: false);
        Check.True(navigation.TryMove(RaceInGameTransition.SelectMember, isHost: false));
        Check.True(navigation.TryMove(RaceInGameTransition.RoomPrepared, isHost: false));
        Check.True(navigation.TryMove(RaceInGameTransition.RaceStarted, isHost: false));
        Check.False(navigation.TryMove(RaceInGameTransition.OpenRoomManagement, isHost: false));
        Check.Equal(
            RaceInGamePage.RoomHome,
            navigation.Resolve(RacePanelRole.Member, roomOpen: true, isHost: false));
        Check.True(navigation.TryMove(RaceInGameTransition.RoomExited, isHost: false));
        Check.Equal(
            RaceInGamePage.Entry,
            navigation.Resolve(RacePanelRole.Member, roomOpen: false, isHost: false));

        navigation.Reset(roomOpen: true, raceStarted: false);
        Check.Equal(RaceInGamePage.RoomPreparation, navigation.Current);
        navigation.Reset(roomOpen: true, raceStarted: true);
        Check.Equal(RaceInGamePage.RoomHome, navigation.Current);
    }

    private static void CompleteRoomJourney()
    {
        var store = new InMemoryRaceRecordStore();
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 7, 15, 12, 0, 0, TimeSpan.Zero));
        var manager = new RaceRoomManager(store, timeProvider: clock);
        RaceRoomState created = Success(manager.CreateRoom(new RaceRoomCreateRequest("host", RaceTerrariaCompatibility.Id)));
        string room = created.RoomCode;
        Check.Equal(RaceRoomCodeRules.Length, room.Length);
        Check.True(room.All(character => character is >= '0' and <= '9'));
        Success(manager.JoinRoom(new RaceRoomJoinRequest(room, "guest", RaceTerrariaCompatibility.Id)));
        RaceRoomState uploaded = Success(manager.PublishWorldFile(Publish(room, "host", revisionName: "first")));
        Check.Equal(RaceRoomStatus.WorldUploaded, uploaded.Status);
        Check.True(uploaded.Determinism!.TryValidate(out _));
        Check.Equal(
            RaceDeterminismCapability.WorldLock |
            RaceDeterminismCapability.NpcDirectDrops |
            RaceDeterminismCapability.PlayerTriggeredResults |
            RaceDeterminismCapability.AlchemyAndLuck |
            RaceDeterminismCapability.WorldTransitions |
            RaceDeterminismCapability.StardustTownAndNaturalEvents,
            uploaded.Determinism.EnabledCapabilities);
        RacePlayerState uploadedHost = uploaded.Players.Single(player => player.IsHost);
        Check.Equal(RaceWorldFileStatus.Ready, uploadedHost.WorldFileStatus);
        Check.Equal(RaceRngControlStatus.Closed, uploadedHost.RngControlStatus);
        Success(manager.UpdatePreparationStatus(Ready(room, "host", 1)));
        RaceRoomState technicallyReady = Success(manager.UpdatePreparationStatus(Ready(room, "guest", 1)));
        Check.Equal(RaceRoomStatus.WorldUploaded, technicallyReady.Status);
        Check.False(technicallyReady.Players.Single(player => player.Nickname == "guest").IsReady);
        Check.Equal(
            RaceErrors.PlayersNotReady,
            manager.StartRace(new RaceHostActionRequest(room, "host", 1)).ErrorCode);
        RaceRoomState ready = Success(manager.SetPlayerReady(PlayerReady(room, "guest", 1, true)));
        Check.Equal(RaceRoomStatus.Ready, ready.Status);
        Check.True(ready.Players.Single(player => player.Nickname == "guest").IsReady);
        RaceRoomState notReady = Success(manager.SetPlayerReady(PlayerReady(room, "guest", 1, false)));
        Check.Equal(RaceRoomStatus.WorldUploaded, notReady.Status);
        Check.False(notReady.Players.Single(player => player.Nickname == "guest").IsReady);
        Success(manager.SetPlayerReady(PlayerReady(room, "guest", 1, true)));
        RaceRoomState disconnectedBeforeStart = Success(manager.DisconnectPlayer(room, "guest"));
        Check.False(disconnectedBeforeStart.Players.Single(player => player.Nickname == "guest").IsReady);
        RaceRoomState resumedBeforeStart = Success(manager.ResumeRoom(room, "guest"));
        Check.False(resumedBeforeStart.Players.Single(player => player.Nickname == "guest").IsReady);
        Check.Equal(
            RaceErrors.InvalidRequest,
            manager.SetPlayerReady(PlayerReady(room, "host", 1, true)).ErrorCode);
        ready = Success(manager.SetPlayerReady(PlayerReady(room, "guest", 1, true)));
        Check.True(ready.Players.All(player => player.WorldReady));
        Check.True(ready.Players.All(player => player.PlayerFileStatus == RacePlayerFileStatus.Ready));
        Check.True(ready.Players.All(player => player.WorldFileStatus == RaceWorldFileStatus.Ready));
        Check.True(ready.Players.All(player => player.RngControlStatus == RaceRngControlStatus.Enabled));

        Check.Equal(
            RaceErrors.RaceNotStarted,
            manager.ReportStart(new RaceRunStartReport(room, "guest") { PackageRevision = 1, RunId = "guest-run" }).ErrorCode);
        Check.False(manager.StartRace(new RaceHostActionRequest(room, "guest", 1)).Succeeded);
        RaceRoomState starting = Success(manager.StartRace(new RaceHostActionRequest(room, "host", 1)));
        Check.Equal(RaceRoomStatus.Starting, starting.Status);
        Check.Equal(clock.GetUtcNow() + TimeSpan.FromSeconds(7), starting.ScheduledStartUtc);
        Check.Equal(7000, starting.StartCountdownMilliseconds);
        Check.Equal(1L, starting.StartSequence);
        Check.Equal(
            RaceErrors.RaceAlreadyStarted,
            manager.JoinRoom(new RaceRoomJoinRequest(room, "late-during-race", RaceTerrariaCompatibility.Id)).ErrorCode);
        Check.Equal(
            RaceErrors.RaceNotStarted,
            manager.ReportStart(new RaceRunStartReport(room, "guest") { PackageRevision = 1, RunId = "guest-run" }).ErrorCode);
        Check.Equal(
            RaceErrors.RaceNotStarted,
            manager.ReportDeath(Death(room, "guest", "guest-run"), out _).ErrorCode);
        clock.Advance(TimeSpan.FromSeconds(7));
        Success(manager.ReportStart(new RaceRunStartReport(room, "guest") { PackageRevision = 1, RunId = "guest-run" }));
        Success(manager.ReportDeath(
            Death(
                room,
                "guest",
                "guest-run",
                deathMessage: "guest was slain by Zombie."),
            out RacePlayerDied? guestDeath));
        Check.Equal("guest", guestDeath!.Nickname);
        Check.Equal(1L, guestDeath.PackageRevision);
        Check.Equal("guest-run", guestDeath.RunId);
        Check.Equal("guest was slain by Zombie.", guestDeath.DeathMessage);
        var distinctDeath = Death(room, "guest", "guest-run") with { EventId = Guid.NewGuid() };
        Success(manager.ReportDeath(distinctDeath, out var firstDeath));
        Success(manager.ReportDeath(distinctDeath, out var retriedDeath));
        Check.True(firstDeath is not null && retriedDeath is null);
        Success(manager.ReportDeath(distinctDeath with { EventId = Guid.NewGuid() }, out var secondDeath));
        Check.True(secondDeath is not null);
        RaceRoomState hostFirstState = Success(manager.ReportSplit(
            Report(room, "host", 0, 4_000, "host-run"),
            out RaceGroupCompleted? hostFirst));
        Check.Equal("host", hostFirst!.Nickname);
        Check.Equal(0, hostFirst.SplitIndex);
        Check.Equal(4_000L, hostFirst.ElapsedMilliseconds);
        Success(manager.ReportSplit(
            Report(room, "host", 0, 4_000, "host-run"),
            out RaceGroupCompleted? duplicateHostFirst));
        Check.True(duplicateHostFirst is null);
        Check.Equal(1, hostFirstState.Players.Single(player => player.Nickname == "host").CompletedSplitCount);
        var duplicateReset = Success(manager.ResetPlayerProgress(new RaceProgressResetRequest(room, "host", 1, "host-run")));
        Check.Equal(1, duplicateReset.Players.Single(player => player.Nickname == "host").CompletedSplitCount);
        RaceRoomState first = Success(manager.ReportSplit(Report(room, "guest", 0, 5_000, "guest-run")));
        Check.Equal("host", first.Leaderboard[0].Nickname);
        Success(manager.ReportSplit(
            Report(room, "guest", 1, 7_000, "guest-run"),
            out RaceGroupCompleted? guestAttached));
        Check.True(guestAttached is not null);
        Check.Equal(1, guestAttached!.SplitIndex);
        RaceRoomState ranked = Success(manager.ReportSplit(Report(room, "host", 1, 8_000, "host-run")));
        Check.Equal("guest", ranked.Leaderboard[0].Nickname);

        RaceRoomState disconnected = Success(manager.DisconnectPlayer(room, "guest"));
        RacePlayerState disconnectedGuest = disconnected.Players.Single(player => player.Nickname == "guest");
        Check.Equal(RaceServerConnectionStatus.Disconnected, disconnectedGuest.ServerConnectionStatus);
        Check.Equal(2, disconnectedGuest.CompletedSplitCount);
        Check.Equal(RaceErrors.NicknameTaken, manager.JoinRoom(new RaceRoomJoinRequest(room, "guest", RaceTerrariaCompatibility.Id)).ErrorCode);
        RaceRoomState resumed = Success(manager.ResumeRoom(room, "guest"));
        RacePlayerState resumedGuest = resumed.Players.Single(player => player.Nickname == "guest");
        Check.Equal(RaceServerConnectionStatus.Connected, resumedGuest.ServerConnectionStatus);
        Check.Equal(2, resumedGuest.CompletedSplitCount);

        string firstDigest = ranked.Determinism!.CreateDigest();
        Check.False(manager.RestartRace(new RaceHostActionRequest(room, "guest", 1)).Succeeded);
        RaceRoomState restarted = Success(manager.RestartRace(new RaceHostActionRequest(room, "host", 1)));
        Check.Equal(RaceRoomStatus.WorldUploaded, restarted.Status);
        Check.Equal(2L, restarted.PackageRevision);
        Check.True(restarted.ScheduledStartUtc is null);
        Check.Equal(0, restarted.StartCountdownMilliseconds);
        Check.False(string.Equals(firstDigest, restarted.Determinism!.CreateDigest(), StringComparison.Ordinal));
        Check.True(restarted.Players.All(player => player.CompletedSplitCount == 0));
        Check.True(restarted.Players.All(player => player.PlayerFileStatus == RacePlayerFileStatus.Waiting));
        Check.True(restarted.Players.All(player => player.WorldFileStatus == RaceWorldFileStatus.Waiting));
        Success(manager.JoinRoom(new RaceRoomJoinRequest(room, "post-restart", RaceTerrariaCompatibility.Id)));
        Success(manager.KickPlayer(new RacePlayerKickRequest(room, "host", "post-restart")));

        Success(manager.UpdatePreparationStatus(Ready(room, "host", 2)));
        Success(manager.UpdatePreparationStatus(Ready(room, "guest", 2)));
        Success(manager.SetPlayerReady(PlayerReady(room, "guest", 2, true)));
        RaceRoomState secondStarting = Success(manager.StartRace(new RaceHostActionRequest(room, "host", 2)));
        Check.Equal(2L, secondStarting.StartSequence);
        clock.Advance(TimeSpan.FromSeconds(7));
        RaceRoomState secondRun = Success(manager.ReportSplit(Report(room, "host", 0, 3_500, "host-run-2", 2)));
        Check.Equal(RaceRoomStatus.Running, secondRun.Status);
        Check.Equal(1, secondRun.Players.Single(player => player.Nickname == "host").CompletedSplitCount);

        RaceRoomState kicked = Success(manager.KickPlayer(new RacePlayerKickRequest(room, "host", "guest")));
        Check.Equal(1, kicked.Players.Count);

        RaceWorldFilePublishRequest rngDisabledRequest = Publish(room, "host", "rng-disabled") with
        {
            WorldSettings = Publish(room, "host", "rng-disabled").WorldSettings with
            {
                RngControlEnabled = false
            }
        };
        RaceRoomState rngDisabled = Success(manager.PublishWorldFile(rngDisabledRequest));
        Check.Equal(RaceDeterminismCapability.WorldLock, rngDisabled.Determinism!.EnabledCapabilities);
        Check.Equal(RaceRngControlStatus.NotEnabled, rngDisabled.Players.Single().RngControlStatus);
        RaceRoomState lateJoin = Success(manager.JoinRoom(new RaceRoomJoinRequest(room, "late", RaceTerrariaCompatibility.Id)));
        Check.Equal(
            RaceRngControlStatus.NotEnabled,
            lateJoin.Players.Single(player => player.Nickname == "late").RngControlStatus);
        Success(manager.UpdatePreparationStatus(Ready(room, "host", 3)));
        RaceRoomState rngDisabledReady = Success(manager.UpdatePreparationStatus(Ready(room, "late", 3)));
        rngDisabledReady = Success(manager.SetPlayerReady(PlayerReady(room, "late", 3, true)));
        Check.Equal(RaceRoomStatus.Ready, rngDisabledReady.Status);
        Check.True(rngDisabledReady.Players.All(player => player.RngControlStatus == RaceRngControlStatus.NotEnabled));

        Success(manager.CloseRoom(room, "host"));
        Check.Equal(1, store.Records.Count);
        Check.Equal(RaceErrors.RoomNotFound, manager.GetRoomState(room).ErrorCode);
    }

    private static void PermissionAndStalenessBoundaries()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 7, 15, 12, 0, 0, TimeSpan.Zero));
        var manager = new RaceRoomManager(new InMemoryRaceRecordStore(), timeProvider: clock);
        RaceRoomState created = Success(manager.CreateRoom(new RaceRoomCreateRequest("host", RaceTerrariaCompatibility.Id)));
        string room = created.RoomCode;
        Success(manager.JoinRoom(new RaceRoomJoinRequest(room, "guest", RaceTerrariaCompatibility.Id)));
        Check.Equal(RaceErrors.NicknameTaken, manager.JoinRoom(new RaceRoomJoinRequest(room, "guest", RaceTerrariaCompatibility.Id)).ErrorCode);
        Check.Equal(RaceErrors.NicknameTaken, manager.ResumeRoom(room, "guest").ErrorCode);
        Success(manager.LeaveRoom(room, "guest"));
        Success(manager.JoinRoom(new RaceRoomJoinRequest(room, "guest", RaceTerrariaCompatibility.Id)));
        Check.False(manager.PublishWorldFile(Publish(room, "guest", "forbidden")).Succeeded);
        RaceWorldFilePublishRequest invalidDifficulty = Publish(room, "host", "invalid-difficulty") with
        {
            WorldSettings = Publish(room, "host", "invalid-difficulty").WorldSettings with
            {
                PlayerDifficultyCode = 99
            }
        };
        Check.Equal(RaceErrors.InvalidRequest, manager.PublishWorldFile(invalidDifficulty).ErrorCode);
        Success(manager.PublishWorldFile(Publish(room, "host", "first"), out RaceWorldFileInfo? initialWorld));
        Check.True(initialWorld is null);
        Check.Equal(RaceErrors.RaceNotStarted, manager.ReportSplit(Report(room, "host", 0, 1_000, "run-1")).ErrorCode);
        Check.Equal(RaceErrors.PlayersNotReady, manager.StartRace(new RaceHostActionRequest(room, "host", 1)).ErrorCode);
        Success(manager.UpdatePreparationStatus(Ready(room, "host", 1)));
        Success(manager.UpdatePreparationStatus(Ready(room, "guest", 1)));
        Success(manager.SetPlayerReady(PlayerReady(room, "guest", 1, true)));
        Success(manager.StartRace(new RaceHostActionRequest(room, "host", 1)));
        clock.Advance(TimeSpan.FromSeconds(7));
        Success(manager.ReportSplit(Report(room, "host", 0, 1_000, "run-1")));
        Success(manager.PublishWorldFile(Publish(room, "host", "second"), out RaceWorldFileInfo? replacedWorld));
        Check.Equal("first.wld", replacedWorld!.FileName);
        Success(manager.UpdatePreparationStatus(Ready(room, "host", 2)));
        Success(manager.UpdatePreparationStatus(Ready(room, "guest", 2)));
        Success(manager.SetPlayerReady(PlayerReady(room, "guest", 2, true)));
        Success(manager.StartRace(new RaceHostActionRequest(room, "host", 2)));
        clock.Advance(TimeSpan.FromSeconds(7));
        Check.Equal(RaceErrors.StalePackage, manager.ReportSplit(Report(room, "host", 0, 2_000, "run-1")).ErrorCode);
        Check.Equal(
            RaceErrors.StalePackage,
            manager.ReportDeath(Death(room, "host", "run-1"), out _).ErrorCode);
        Check.False(manager.KickPlayer(new RacePlayerKickRequest(room, "guest", "host")).Succeeded);
        Check.False(manager.CloseRoom(room, "guest").Succeeded);

        Success(manager.DisconnectPlayer(room, "guest"));
        Check.Equal(RaceErrors.NicknameTaken, manager.JoinRoom(new RaceRoomJoinRequest(room, "guest", RaceTerrariaCompatibility.Id)).ErrorCode);
        RaceRoomState rejoined = Success(manager.ResumeRoom(room, "guest"));
        RacePlayerState rejoinedGuest = rejoined.Players.Single(player => player.Nickname == "guest");
        Check.Equal(0, rejoinedGuest.CompletedSplitCount);
        Check.Equal(RaceServerConnectionStatus.Connected, rejoinedGuest.ServerConnectionStatus);

        Success(manager.DisconnectPlayer(room, "host"));
        RaceRoomState hostRejoined = Success(manager.ResumeRoom(room, "host"));
        Check.True(hostRejoined.Players.Single(player => player.Nickname == "host").IsHost);
        Check.Equal("second.wld", hostRejoined.WorldFile!.FileName);
    }

    private static void TransportRoundTrip()
    {
        var manager = new RaceRoomManager(new InMemoryRaceRecordStore());
        RaceRoomState created = Success(manager.CreateRoom(new RaceRoomCreateRequest("host", RaceTerrariaCompatibility.Id)));
        RaceRoomState uploaded = Success(manager.PublishWorldFile(Publish(created.RoomCode, "host", "transport")));
        string json = JsonSerializer.Serialize(uploaded);
        RaceRoomState restored = JsonSerializer.Deserialize<RaceRoomState>(json)!;
        Check.Equal(uploaded.RoomCode, restored.RoomCode);
        Check.Equal(2, restored.Route!.Splits.Count);
        Check.Equal("transport.wld", restored.WorldFile!.FileName);
        Check.True(restored.WorldSettings!.Cheats.Enabled);
        Check.Equal(RacePlayerDifficultyCodes.Softcore, restored.WorldSettings.PlayerDifficultyCode);
        Check.Equal(
            AutoCreatePlayerDifficulty.Softcore,
            RaceWorldSettingsFactory.ToPlayerDifficulty(restored.WorldSettings.PlayerDifficultyCode));
        Check.Equal(8, restored.WorldSettings.Cheats.LifeCrystalMinimum);
        Check.Equal(AutoCreateJungleRouteDepth.VeryDeep, restored.WorldSettings.Cheats.JungleRouteDepth);
        Check.Equal(2, restored.WorldSettings.Cheats.PyramidCoinPileMinimum);
        Check.True(restored.WorldSettings.RngControlEnabled);
        Check.False(restored.WorldSettings.BossFailurePenaltyEnabled);
        Check.Equal(
            RaceBossPenalty.DefaultSchedule.Encode(),
            restored.WorldSettings.BossPenaltySchedule);
        Check.Equal(
            RaceBossPenaltyKinds.All & ~RaceBossPenaltyKinds.Plantera,
            restored.WorldSettings.BossPenaltyEnabledKinds);
        Check.True(RaceWorldSettingsFactory.HasCompatibleJourneyDifficulties(restored.WorldSettings));
        Check.False(RaceWorldSettingsFactory.HasCompatibleJourneyDifficulties(
            restored.WorldSettings with { PlayerDifficultyCode = RacePlayerDifficultyCodes.Journey }));
        Check.True(RaceWorldSettingsFactory.HasCompatibleJourneyDifficulties(
            restored.WorldSettings with
            {
                DifficultyCode = 4,
                PlayerDifficultyCode = RacePlayerDifficultyCodes.Journey
            }));
        Check.True(RaceWorldSettingsFactory.HasActiveFilters(restored.WorldSettings));
        AutoCreateWorldSettings generatedSettings = RaceWorldSettingsFactory.ToAutoCreateWorldSettings(restored.WorldSettings);
        Check.True(generatedSettings.EnableSeedFiltering);
        Check.True(generatedSettings.EnablePyramidFilter);
        Check.True(generatedSettings.RequireCrimsonBetweenDungeonAndSpawn);
        Check.Equal(AutoCreateCrimsonDistance.Near, generatedSettings.CrimsonDistance);
        Check.Equal(2, generatedSettings.PyramidFilterCoinPileMinimum);
        Check.Equal(AutoCreateJungleRouteDepth.VeryDeep, generatedSettings.JungleRouteDepth);
        Check.Equal(AutoCreateResourceFilterItem.BoomstickMask, generatedSettings.ResourceFilterItemMask);
        Check.Equal(6, generatedSettings.ResourceFilterLifeCrystalMinimum);
        Check.Equal(2, generatedSettings.ResourceFilterSpelunkerPotionMinimum);
        Check.Equal(1, generatedSettings.ResourceFilterFeatherfallPotionMinimum);
        RaceWorldSettings unsupportedAdvancedFilters = restored.WorldSettings with
        {
            SizeCode = 2,
            Cheats = restored.WorldSettings.Cheats with { PyramidEnabled = false }
        };
        Check.True(RaceWorldSettingsFactory.HasActiveFilters(unsupportedAdvancedFilters));
        AutoCreateWorldSettings unsupportedGeneratedSettings =
            RaceWorldSettingsFactory.ToAutoCreateWorldSettings(unsupportedAdvancedFilters);
        Check.True(unsupportedGeneratedSettings.RequireCrimsonBetweenDungeonAndSpawn);
        Check.Equal(AutoCreateJungleRouteDepth.VeryDeep, unsupportedGeneratedSettings.JungleRouteDepth);
        Check.Equal(AutoCreateResourceFilterItem.BoomstickMask, unsupportedGeneratedSettings.ResourceFilterItemMask);
        Check.Equal(6, unsupportedGeneratedSettings.ResourceFilterLifeCrystalMinimum);
        Check.True(RaceWorldSettingsFactory.HasActiveFilters(
            unsupportedAdvancedFilters with
            {
                Cheats = unsupportedAdvancedFilters.Cheats with { PyramidEnabled = true }
            }));
        Check.False(RaceWorldSettingsFactory.HasActiveFilters(
            restored.WorldSettings with { Cheats = restored.WorldSettings.Cheats with { Enabled = false } }));
        Check.Equal(uploaded.PackageRevision, restored.PackageRevision);
        Check.Equal(uploaded.Determinism!.CreateDigest(), restored.Determinism!.CreateDigest());
        Check.Equal("host", restored.Leaderboard.Single().Nickname);

        RaceWorldFilePublishRequest journeyRequest = Publish(
            created.RoomCode,
            "host",
            "journey") with
        {
            WorldSettings = Publish(created.RoomCode, "host", "journey").WorldSettings with
            {
                DifficultyCode = 4,
                PlayerDifficultyCode = RacePlayerDifficultyCodes.Softcore
            }
        };
        RaceRoomState journey = Success(manager.PublishWorldFile(journeyRequest));
        Check.Equal(
            RacePlayerDifficultyCodes.Journey,
            journey.WorldSettings!.PlayerDifficultyCode);
        Check.Equal(
            AutoCreatePlayerDifficulty.Journey,
            RaceWorldSettingsFactory.ToPlayerDifficultyForWorld(journey.WorldSettings));
    }

    private static RacePreparationStatusRequest Ready(
        string roomCode,
        string nickname,
        long packageRevision)
    {
        return new RacePreparationStatusRequest(
            roomCode,
            nickname,
            RacePlayerFileStatus.Ready,
            RaceWorldFileStatus.Ready,
            RaceRngControlStatus.Enabled,
            PackageRevision: packageRevision);
    }

    private static RacePlayerReadyRequest PlayerReady(
        string roomCode,
        string nickname,
        long packageRevision,
        bool isReady)
    {
        return new RacePlayerReadyRequest(roomCode, nickname, packageRevision, isReady);
    }

    private static void DeterministicCore()
    {
        byte[] entropy = Enumerable.Range(0, 32).Select(static value => (byte)value).ToArray();
        byte[] seed = DeterministicDomainSeed.Derive(entropy, 1, "npc-direct-drop", "13|1");
        Check.Equal(
            "C3A020B01EE944BF262DA2FBFB3663C50F6DA0451C4EAD337E4E82546AC9D237",
            Convert.ToHexString(seed));

        var counters = new DeterministicEventCounter();
        Check.Equal(1L, counters.Next("npc-direct-drop", "13"));
        Check.Equal(2L, counters.Next("npc-direct-drop", "13"));
        Check.Equal(1L, counters.Next("npc-direct-drop", "50"));

        string bossSource = DeterministicEventIdentity.NpcDropCounterSource(126, isBossDrop: true);
        string[] lootCategories = ["npc-direct-drop", "npc-boss-supplies", "npc-money", "npc-heals"];
        foreach (string category in lootCategories)
        {
            Check.Equal(1L, counters.Next(category, bossSource));
        }
        Check.Equal(2L, counters.Next("npc-boss-supplies", bossSource));

        string skeletronHandSource = DeterministicEventIdentity.NpcDropCounterSource(36, isBossDrop: false);
        string skeletronHeadSource = DeterministicEventIdentity.NpcDropCounterSource(35, isBossDrop: true);
        Check.False(string.Equals(skeletronHandSource, skeletronHeadSource, StringComparison.Ordinal));
        Check.Equal("npc|36|1", DeterministicEventIdentity.NpcDropEventKey(36, isBossDrop: false, 1));
        Check.Equal("boss|35|1", DeterministicEventIdentity.NpcDropEventKey(35, isBossDrop: true, 1));
        Check.Equal("boss|125|1", DeterministicEventIdentity.NpcDropEventKey(125, isBossDrop: true, 1));
        Check.Equal("boss|125|1", DeterministicEventIdentity.NpcDropEventKey(126, isBossDrop: true, 1));
        Check.Equal("boss|13|1", DeterministicEventIdentity.NpcDropEventKey(13, isBossDrop: true, 1));
        Check.Equal("boss|13|1", DeterministicEventIdentity.NpcDropEventKey(14, isBossDrop: true, 1));
        Check.Equal("boss|13|1", DeterministicEventIdentity.NpcDropEventKey(15, isBossDrop: true, 1));
        int[][] multipartBossGroups =
        [
            [13, 14, 15],
            [35, 36],
            [113, 114],
            [125, 126],
            [127, 128, 129, 130, 131],
            [134, 135, 136],
            [245, 246, 247, 248, 249],
            [396, 397, 398, 400, 401]
        ];
        foreach (int[] group in multipartBossGroups)
        {
            Check.Equal(1, group
                .Select(type => DeterministicEventIdentity.NpcDropCounterSource(type, isBossDrop: true))
                .Distinct(StringComparer.Ordinal)
                .Count());
            Check.Equal(group.Length, group
                .Select(type => DeterministicEventIdentity.NpcDropCounterSource(type, isBossDrop: false))
                .Distinct(StringComparer.Ordinal)
                .Count());
            Check.Equal(1, group
                .Select(type => DeterministicEventIdentity.NpcDropEventKey(type, isBossDrop: true, 1))
                .Distinct(StringComparer.Ordinal)
                .Count());
        }
        Check.False(string.Equals(
            DeterministicEventIdentity.NpcDropCounterSource(127, isBossDrop: true),
            DeterministicEventIdentity.NpcDropCounterSource(128, isBossDrop: false),
            StringComparison.Ordinal));
        Check.Equal(
            "world-identity",
            DeterministicEventIdentity.HardmodeAltarCounterSource("world-identity"));
        string destroyerContext = "npc-direct-drop|boss|134|1";
        string destroyerGlobalRule = DeterministicEventIdentity.NpcDropRuleEventKey(destroyerContext, 0);
        string destroyerHallowedBarsRule = DeterministicEventIdentity.NpcDropRuleEventKey(destroyerContext, 17);
        Check.Equal("npc-direct-drop|boss|134|1|rule|0", destroyerGlobalRule);
        Check.Equal("npc-direct-drop|boss|134|1|rule|17", destroyerHallowedBarsRule);
        Check.False(DeterministicDomainSeed.Derive(entropy, RaceDeterminismProtocol.CurrentVersion, "npc-drop-rule/main", destroyerGlobalRule)
            .SequenceEqual(DeterministicDomainSeed.Derive(entropy, RaceDeterminismProtocol.CurrentVersion, "npc-drop-rule/main", destroyerHallowedBarsRule)));
        Check.Equal(6, RaceDeterminismProtocol.CurrentVersion);
        Check.Equal(4, RaceDeterminismProtocol.CurrentChancePolicyVersion);
        string luckKey = DeterministicEventIdentity.LuckEventKey("boss-drop", "RollLuck", 0);
        Check.Equal("luck|boss-drop|RollLuck|0", luckKey);
        Check.False(luckKey == DeterministicEventIdentity.LuckEventKey("boss-drop", "RollBadLuck", 0));
        Check.False(luckKey == DeterministicEventIdentity.LuckEventKey("boss-drop", "RollLuck", 1));
        Check.Throws<ArgumentException>(() => DeterministicEventIdentity.LuckEventKey("boss-drop", "Unknown", 0));

        bool repeatedRoll = DeterministicChanceRoller.Roll(entropy, 1, "alchemy-craft", "1|28|9|1", 1, 3);
        Check.Equal(
            repeatedRoll,
            DeterministicChanceRoller.Roll(entropy, 1, "alchemy-craft", "1|28|9|1", 1, 3));
        int independentSuccesses = 0;
        int nonGuaranteedBlocks = 0;
        for (int check = 0; check < 3_000; check++)
        {
            if (DeterministicChanceRoller.Roll(entropy, 1, "alchemy-craft", $"1|28|9|{check + 1}", 1, 3))
            {
                independentSuccesses++;
            }

            if (check % 3 == 2)
            {
                int blockSuccesses = Enumerable.Range(check - 2, 3).Count(index =>
                    DeterministicChanceRoller.Roll(entropy, 1, "alchemy-craft", $"block|{index + 1}", 1, 3));
                if (blockSuccesses != 1)
                {
                    nonGuaranteedBlocks++;
                }
            }
        }
        Check.True(independentSuccesses is > 900 and < 1_100);
        Check.True(nonGuaranteedBlocks > 0);

        var accumulator = new IntegerChanceAccumulator(0);
        int successes = 0;
        for (int tick = 1; tick <= 300; tick++)
        {
            bool success = accumulator.Step(1, 300);
            successes += success ? 1 : 0;
            Check.Equal(tick == 300, success);
        }

        Check.Equal(1, successes);

        accumulator = new IntegerChanceAccumulator(17);
        successes = 0;
        for (int check = 0; check < 300; check++)
        {
            if (accumulator.Step(1, 3))
            {
                successes++;
            }
        }
        Check.Equal(100, successes);
    }

    private static async Task VoiceAnnouncementJourney(CancellationToken cancellationToken)
    {
        Check.Equal(
            "玩家完成分段：月亮领主，用时一小时一分二秒。",
            RaceSpeechTextFormatter.FormatPreview(isChinese: true));
        Check.Equal(
            "Player completed split: Moon Lord. Time: one hour, one minute, two seconds.",
            RaceSpeechTextFormatter.FormatPreview(isChinese: false));
        Check.Equal(
            "玩家完成分段：月亮领主，用时1:01:02.03。",
            RaceSpeechTextFormatter.FormatGameMessage(
                "玩家",
                "月亮领主",
                3_662_030,
                isChinese: true));
        Check.Equal(
            "Player completed split: Moon Lord. Time: 1:01:02.03.",
            RaceSpeechTextFormatter.FormatGameMessage(
                "Player",
                "Moon Lord",
                3_662_030,
                isChinese: false));

        var engine = new ControlledRaceSpeechEngine();
        using var speech = new RaceSpeechCoordinator(engine);
        speech.ApplySettings(new RaceVoiceSettings
        {
            Enabled = true,
            SpeedPercent = 125,
            Volume = 80
        });

        RaceSpeechQueueItem playerA = VoiceItem("room", 1, "run-a", "Player A", 0, "Eye", 10_010, 1);
        RaceSpeechQueueItem playerB = VoiceItem("room", 1, "run-b", "Player B", 0, "Eye", 10_020, 2);
        Check.True(speech.Enqueue(playerA));
        Check.True(speech.Enqueue(playerB));
        Check.False(speech.Enqueue(playerA));

        await engine.WaitForCallCountAsync(1, cancellationToken);
        engine.CompleteNext();
        await engine.WaitForCallCountAsync(2, cancellationToken);
        Check.Sequence(
            new[]
            {
                "Player A completed split: Eye. Time: ten seconds.",
                "Player B completed split: Eye. Time: ten seconds."
            },
            engine.Calls.Select(static call => call.Text));

        RaceSpeechQueueItem obsolete = VoiceItem("room", 1, "old-run", "Player C", 1, "Bee", 20_000, 3);
        RaceSpeechQueueItem retained = VoiceItem("room", 1, "run-d", "Player D", 1, "Bee", 21_000, 4);
        Check.True(speech.Enqueue(obsolete));
        Check.True(speech.Enqueue(retained));
        speech.RemovePendingForPlayer(new RacePlayerProgressReset("room", 1, "new-run", "Player C"));
        engine.CompleteNext();
        await engine.WaitForCallCountAsync(3, cancellationToken);
        Check.True(engine.Calls[2].Text.StartsWith("Player D completed split", StringComparison.Ordinal));
        Check.Equal(125, engine.Calls[2].Settings.SpeedPercent);
        Check.Equal(80, engine.Calls[2].Settings.Volume);

        speech.Clear();
        speech.Preview(new RaceVoiceSettings
        {
            Enabled = true,
            SpeedPercent = 150,
            Volume = 70
        }, isChinese: true);
        await engine.WaitForCallCountAsync(4, cancellationToken);
        Check.Equal("玩家完成分段：月亮领主，用时一小时一分二秒。", engine.Calls[3].Text);
        Check.Equal(150, engine.Calls[3].Settings.SpeedPercent);

        RaceSpeechQueueItem priority = VoiceItem("room", 1, "run-e", "Player E", 2, "Wall", 30_000, 5);
        Check.True(speech.Enqueue(priority));
        await engine.WaitForCallCountAsync(5, cancellationToken);
        Check.True(engine.Calls[4].Text.StartsWith("Player E completed split", StringComparison.Ordinal));
        Check.Equal(125, engine.Calls[4].Settings.SpeedPercent);
        speech.Clear();
    }

    private static RaceSpeechQueueItem VoiceItem(
        string room,
        long revision,
        string runId,
        string nickname,
        int splitIndex,
        string splitName,
        long elapsed,
        long sequence)
    {
        return new RaceSpeechQueueItem(
            new RaceGroupCompleted(
                room,
                revision,
                runId,
                nickname,
                splitIndex,
                $"split-{splitIndex}",
                elapsed,
                sequence),
            splitName,
            IsChinese: false);
    }

    private static RaceWorldFilePublishRequest Publish(string room, string nickname, string revisionName) =>
        new(room, nickname, Route(), new RaceWorldSettings(
                "1.4.6.1",
                1,
                1,
                true,
                0,
                new RaceCheatSettings(
                    true,
                    true,
                    AutoCreatePyramidFilterItem.FlyingCarpetMask,
                    true,
                    AutoCreateCrimsonDistance.Near,
                    AutoCreateResourceFilterItem.BoomstickMask,
                    8,
                    2,
                    1,
                    AutoCreateJungleRouteDepth.VeryDeep,
                    2),
                "race",
                PlayerDifficultyCode: RacePlayerDifficultyCodes.Hardcore,
                BossFailurePenaltyEnabled: false,
                BossPenaltySchedule: RaceBossPenalty.DefaultSchedule.Encode(),
                BossPenaltyEnabledKinds:
                    RaceBossPenaltyKinds.All & ~RaceBossPenaltyKinds.Plantera),
            new RaceSeedAssignment("1234", RaceSeedSource.Fixed),
            new RaceWorldFileInfo(revisionName + ".wld", 128, revisionName, DateTimeOffset.UnixEpoch, nickname));

    private static RaceRoutePayload Route() => new("route-hash", "Route", "{}",
    [
        new RaceSplitDefinition(0, "split-0", "First"),
        new RaceSplitDefinition(1, "split-1", "Final", IsAttached: true)
    ]);

    private static RaceSplitReport Report(
        string room,
        string nickname,
        int index,
        long elapsed,
        string runId,
        long packageRevision = 1) =>
        new(room, nickname, index, $"split-{index}", elapsed)
        {
            PackageRevision = packageRevision,
            RunId = runId
        };

    private static RaceDeathReport Death(
        string room,
        string nickname,
        string runId,
        long packageRevision = 1,
        string deathMessage = "") =>
        new(room, nickname, DateTimeOffset.UnixEpoch, deathMessage)
        {
            PackageRevision = packageRevision,
            RunId = runId
        };

    private sealed class MutableTimeProvider : TimeProvider
    {
        private DateTimeOffset utcNow;

        public MutableTimeProvider(DateTimeOffset utcNow)
        {
            this.utcNow = utcNow;
        }

        public override DateTimeOffset GetUtcNow() => utcNow;

        public void Advance(TimeSpan elapsed) => utcNow += elapsed;
    }

    private sealed class CloningSettingsSnapshotFactory : ISettingsSnapshotFactory
    {
        public AppSettings CreateSnapshot(AppSettings settings) => AppSettingsCloner.Clone(settings);
    }

    private static T Success<T>(RaceOperationResult<T> result)
    {
        if (!result.Succeeded || result.Value is null) throw new InvalidOperationException($"{result.ErrorCode}: {result.Message}");
        return result.Value;
    }

    private sealed class ControlledRaceSpeechEngine : IRaceSpeechEngine
    {
        private readonly SemaphoreSlim completions = new(0);
        private readonly List<SpeechCall> calls = [];

        public IReadOnlyList<SpeechCall> Calls
        {
            get
            {
                lock (calls)
                {
                    return calls.ToArray();
                }
            }
        }

        public IReadOnlyList<RaceVoiceOption> GetInstalledVoices() => [];

        public async Task SpeakAsync(string text, RaceVoiceSettings settings, CancellationToken cancellationToken)
        {
            lock (calls)
            {
                calls.Add(new SpeechCall(text, new RaceVoiceSettings
                {
                    Enabled = settings.Enabled,
                    VoiceName = settings.VoiceName,
                    SpeedPercent = settings.SpeedPercent,
                    Volume = settings.Volume
                }));
            }

            await completions.WaitAsync(cancellationToken);
        }

        public void CompleteNext()
        {
            completions.Release();
        }

        public async Task WaitForCallCountAsync(int count, CancellationToken cancellationToken)
        {
            while (Calls.Count < count)
            {
                await Task.Delay(5, cancellationToken);
            }
        }

        public sealed record SpeechCall(string Text, RaceVoiceSettings Settings);
    }
}
