using System.Globalization;
using Microsoft.Extensions.Logging;
using TerrariaSplit.Race.Client;
using TerrariaSplit.Race.Contracts;
using TerrariaSplit.Race.InGame;
using TerrariaSplit.Terraria;
using TerrariaSplit.Terraria.Automation;

namespace TerrariaSplit.UI;

internal abstract partial class RaceCoordinator
{
    private static readonly TimeSpan InGameMenuPollInterval = TimeSpan.FromMilliseconds(25);
    private static readonly TimeSpan InGameMenuReconnectInterval = TimeSpan.FromSeconds(1);
    private CancellationTokenSource? inGameMenuCancellation;
    private CancellationTokenSource? inGameOperationCancellation;
    private Task? inGameMenuPump;
    private RaceWorldSetupSettings? inGameWorldSetup;
    private string inGameMenuStatus = string.Empty;
    private int inGameMenuProgress;
    private int inGameMenuBusy;
    private int inGameMenuDedicatedProgress;
    private int inGameMenuDirty;
    private int inGameMenuOpening;
    private int inGameMenuFailureReported;
    private int inGameMenuAttachedOnce;
    private long inGameMenuRevision;
    private long inGameMenuSentRevision;
    private long inGameMenuLastActionId;
    private long inGameOperationId;
    private readonly object inGameActionSnapshotsLock = new();
    private readonly Dictionary<long, RaceInGameSnapshot> inGameActionSnapshots = [];
    private readonly Queue<long> inGameActionSnapshotOrder = [];
    private RaceInGameSnapshot? currentInGameActionSnapshot;
    private readonly BossPenaltySettlements bossPenalties;

    public void OpenInGameMenu()
    {
        if (disposed)
        {
            return;
        }

        if (inGameMenuPump is { IsCompleted: false })
        {
            MarkInGameMenuDirty();
            _ = ReopenInGameMenuAsync();
            return;
        }

        if (Interlocked.Exchange(ref inGameMenuOpening, 1) != 0)
        {
            return;
        }

        inGameWorldSetup = AppSettingsCloner.CloneRaceWorldSetup(getSettings().Race?.WorldSetup);
        ResetInGameNavigation();
        inGameMenuStatus = string.Empty;
        inGameMenuProgress = 0;
        Interlocked.Exchange(ref inGameMenuFailureReported, 0);
        ResetInGameActionSnapshots();
        inGameMenuCancellation = new CancellationTokenSource();
        inGameMenuPump = RunInGameMenuAsync(inGameMenuCancellation.Token);
    }

    public void OpenRaceEntryPoint()
    {
        OpenPanel();
    }

    private async Task ReopenInGameMenuAsync()
    {
        try
        {
            RaceInGameSnapshot snapshot = BuildInGameSnapshot(NextInGameMenuRevision());
            TerrariaRaceMenuExchangeResult result = await worldLock.OpenRaceMenuAsync(snapshot);
            if (result.Succeeded)
            {
                Interlocked.Exchange(ref inGameMenuAttachedOnce, 1);
                RecordSentInGameSnapshot(snapshot);
            }
            else
            {
                if (ShouldRecoverInGameMenu(result.Message))
                {
                    PrepareInGameMenuForHookRecovery(result.Message);
                }
                else
                {
                    HandleInGameMenuFailure(result.Message);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException)
        {
            if (ShouldRecoverInGameMenu(ex.Message))
            {
                PrepareInGameMenuForHookRecovery(ex.Message);
            }
            else
            {
                HandleInGameMenuFailure(ex.Message);
            }
        }
    }

    private async Task RunInGameMenuAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    RaceInGameSnapshot initial = BuildInGameSnapshot(NextInGameMenuRevision());
                    TerrariaRaceMenuExchangeResult opened = await worldLock.OpenRaceMenuAsync(
                        initial,
                        cancellationToken).ConfigureAwait(false);
                    if (!opened.Succeeded)
                    {
                        if (!ShouldRecoverInGameMenu(opened.Message))
                        {
                            HandleInGameMenuFailure(opened.Message);
                            return;
                        }

                        PrepareInGameMenuForHookRecovery(opened.Message);
                        await Task.Delay(InGameMenuReconnectInterval, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    Interlocked.Exchange(ref inGameMenuAttachedOnce, 1);
                    Interlocked.Exchange(ref inGameMenuFailureReported, 0);
                    RecordSentInGameSnapshot(initial);
                    await HandleInGameActionsAsync(opened.Actions, cancellationToken).ConfigureAwait(false);

                    bool reconnect = false;
                    while (!cancellationToken.IsCancellationRequested)
                    {
                        RaceInGameSnapshot? snapshot = null;
                        if (Interlocked.Exchange(ref inGameMenuDirty, 0) != 0)
                        {
                            snapshot = BuildInGameSnapshot(NextInGameMenuRevision());
                        }

                        TerrariaRaceMenuExchangeResult exchange = await worldLock.ExchangeRaceMenuAsync(
                            Volatile.Read(ref inGameMenuSentRevision),
                            snapshot,
                            cancellationToken).ConfigureAwait(false);
                        if (!exchange.Succeeded)
                        {
                            if (!ShouldRecoverInGameMenu(exchange.Message))
                            {
                                HandleInGameMenuFailure(exchange.Message);
                                return;
                            }

                            PrepareInGameMenuForHookRecovery(exchange.Message);
                            reconnect = true;
                            break;
                        }

                        if (snapshot is not null)
                        {
                            RecordSentInGameSnapshot(snapshot);
                        }

                        await HandleInGameActionsAsync(exchange.Actions, cancellationToken).ConfigureAwait(false);
                        await Task.Delay(InGameMenuPollInterval, cancellationToken).ConfigureAwait(false);
                    }

                    if (reconnect)
                    {
                        await Task.Delay(InGameMenuReconnectInterval, cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (
                    ex is IOException or
                    InvalidOperationException or
                    ObjectDisposedException or
                    System.ComponentModel.Win32Exception)
                {
                    if (!ShouldRecoverInGameMenu(ex.Message))
                    {
                        HandleInGameMenuFailure(ex.Message);
                        return;
                    }

                    PrepareInGameMenuForHookRecovery(ex.Message);
                    await Task.Delay(InGameMenuReconnectInterval, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            Interlocked.Exchange(ref inGameMenuOpening, 0);
            CancellationTokenSource? cancellation = Interlocked.Exchange(ref inGameMenuCancellation, null);
            cancellation?.Dispose();
        }
    }

    private static bool IsDetachedRaceMenu(string message)
    {
        return message.Contains(
            "Race menu is not attached",
            StringComparison.OrdinalIgnoreCase);
    }

    private bool ShouldRecoverInGameMenu(string message)
    {
        if (!IsRaceEnabled ||
            (Volatile.Read(ref inGameMenuAttachedOnce) == 0 && !IsInRoom))
        {
            return false;
        }

        return IsTerrariaProcessUnavailable(message) ||
            IsDetachedRaceMenu(message) ||
            message.Contains("pipe", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("connection reset", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("not connected", StringComparison.OrdinalIgnoreCase);
    }

    private void PrepareInGameMenuForHookRecovery(string message)
    {
        logger.LogInformation("Terraria Race hook is offline; waiting to reattach. " + message);
        ResetInGameNavigation();
        ResetInGameActionSnapshots();
        Volatile.Write(ref inGameMenuLastActionId, 0);
        Volatile.Write(ref inGameMenuSentRevision, 0);
        Interlocked.Exchange(ref inGameMenuDirty, 1);
    }

    private async Task HandleInGameActionsAsync(
        IReadOnlyList<RaceInGameAction> actions,
        CancellationToken cancellationToken)
    {
        foreach (RaceInGameAction action in actions.OrderBy(item => item.ActionId))
        {
            if (action.ActionId <= Volatile.Read(ref inGameMenuLastActionId))
            {
                continue;
            }

            Volatile.Write(ref inGameMenuLastActionId, action.ActionId);
            if (action.Kind == RaceInGameActionKind.Close)
            {
                await InvokeOwnerThreadAsync(() => SaveRaceEnabled(false)).ConfigureAwait(false);
                return;
            }

            if (action.Kind == RaceInGameActionKind.Activate &&
                string.Equals(action.ControlId, "race-player-died", StringComparison.Ordinal))
            {
                QueueLocalDeathReport(action.Value);
                continue;
            }

            if (action.Kind == RaceInGameActionKind.Activate &&
                string.Equals(action.ControlId, RaceBossPenalty.ActionControlId, StringComparison.Ordinal))
            {
                await ApplyBossPenaltyAsync(action.Value, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (!IsActionValidForCurrentSnapshot(action))
            {
                continue;
            }

            await InvokeOwnerThreadAsync(() => HandleInGameAction(action)).ConfigureAwait(false);
        }
    }

    private void QueueLocalDeathReport(string deathMessage)
    {
        progress.Death(deathMessage);
    }

    private async Task ApplyBossPenaltyAsync(
        string value,
        CancellationToken cancellationToken)
    {
        BossPenaltySettlements.Entry? entry = null;
        await InvokeOwnerThreadAsync(() =>
        {
            if (IsRaceEnabled && session.IsInRoom && !cancellationToken.IsCancellationRequested)
            {
                entry = bossPenalties.Begin(session.State, value, applyRacePenalty, cancellationToken);
            }
        }).ConfigureAwait(false);
        if (entry is null)
        {
            AppLog.Debug("race.penalty.ignored", new { reason = "Disabled, invalid, duplicate, or outside an active race." });
            return;
        }

        using var operation = AppLog.BeginOperation("Boss penalty settlement", new
        {
            room = entry.Race.RoomCode, entry.Kinds, entry.PenaltyMilliseconds, entry.SettlementId
        });
        TerrariaRaceWorldLockResult? settled = await entry.SettleAsync(
            () => IsRaceEnabled && session.IsInRoom ? session.State : null,
            worldLock.SettleBossPenaltyAsync,
            cancellationToken).ConfigureAwait(false);
        if (settled is null)
        {
            if (entry.Reserved.IsCompletedSuccessfully && !entry.Reserved.Result)
            {
                AppLog.Failure("Race", "race.penalty.apply.failed", "Could not apply the boss time penalty.",
                    "The timer rejected the penalty command.");
            }
            return;
        }

        if (!settled.Succeeded)
        {
            AppLog.Failure("Race", "race.penalty.settlement.failed",
                "The boss defeat was not confirmed; the time penalty was not applied.", settled.Message);
        }
        else
        {
            AppLog.Event(LogLevel.Information, "Race", "race.penalty.settled",
                new { entry.Kinds, entry.PenaltyMilliseconds, entry.SettlementId });
        }
    }

    internal sealed class BossPenaltySettlements(Func<DateTimeOffset>? clock = null)
    {
        internal sealed record RaceKey(string RoomCode, long PackageRevision, long StartSequence, string PackageDigest)
        {
            internal bool Matches(RaceRoomState? state) =>
                state is { Status: not RaceRoomStatus.Closed, WorldSettings.BossFailurePenaltyEnabled: true } &&
                (state.Status == RaceRoomStatus.Running || state.ScheduledStartUtc is not null) && state.RoomCode == RoomCode &&
                state.PackageRevision == PackageRevision && state.StartSequence == StartSequence &&
                state.Determinism?.CreateDigest() == PackageDigest;
        }

        internal sealed record Entry(
            RaceKey Race, long SettlementId, RaceBossPenaltyKind Kinds, long PenaltyMilliseconds,
            Task<bool> Reserved, TaskCompletionSource<bool> Confirmation)
        {
            internal bool Settled { get; private set; }

            internal async Task<TerrariaRaceWorldLockResult?> SettleAsync(
                Func<RaceRoomState?> activeRace,
                Func<RaceBossPenaltyKind, string, long, CancellationToken, Task<TerrariaRaceWorldLockResult>> settle,
                CancellationToken cancellationToken)
            {
                if (Confirmation.Task.IsCompleted) return null;
                using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                budget.CancelAfter(TimeSpan.FromSeconds(5));
                try
                {
                    if (!await Reserved.WaitAsync(budget.Token).ConfigureAwait(false)) return null;
                    for (int attempt = 1; ; attempt++)
                    {
                        budget.Token.ThrowIfCancellationRequested();
                        if (!Race.Matches(activeRace())) return null;
                        TerrariaRaceWorldLockResult result;
                        try
                        {
                            result = await settle(Kinds, Race.PackageDigest, SettlementId, budget.Token)
                                .WaitAsync(budget.Token).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is IOException or TimeoutException)
                        {
                            result = TerrariaRaceWorldLockResult.Failure(ex.Message);
                        }
                        if (result.Succeeded)
                        {
                            Settled = Race.Matches(activeRace());
                            return Settled ? result : null;
                        }
                        if (attempt >= 3) return result;
                        await Task.Delay(100, budget.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && budget.IsCancellationRequested)
                {
                    return TerrariaRaceWorldLockResult.Failure("Boss settlement timed out.");
                }
                finally
                {
                    Confirmation.TrySetResult(Settled);
                }
            }
        }

        private RaceKey? race;
        private readonly Dictionary<long, Entry> entries = [];

        // The menu pump serializes actions. Replayed notifications may reserve
        // again after a failure, but must never charge a successful settlement twice.
        internal Entry? Begin(
            RaceRoomState? state,
            string value,
            Func<TimeSpan, Task<bool>, CancellationToken, Task<bool>> apply,
            CancellationToken cancellationToken)
        {
            if (state is not { Status: not RaceRoomStatus.Closed, Determinism: { } determinism,
                    WorldSettings: { BossFailurePenaltyEnabled: true } settings } || !IsRaceEntryAllowed(state, clock?.Invoke() ?? DateTimeOffset.UtcNow))
            {
                return null;
            }

            string digest = determinism.CreateDigest();
            var schedule = RaceBossPenalty.ParseScheduleOrDefault(settings.BossPenaltySchedule ?? string.Empty);
            if (!RaceBossPenalty.TryParseActionValue(
                    schedule,
                    value, digest, out RaceBossPenaltyKind kinds, out long milliseconds, out long id) ||
                !RaceBossPenalty.AreKindsEnabled(settings.BossPenaltyEnabledKinds, kinds) ||
                (milliseconds == 0 && !schedule.IsFree(kinds, settings.DifficultyCode - 1)))
            {
                return null;
            }

            var current = new RaceKey(state.RoomCode, state.PackageRevision, state.StartSequence, digest);
            if (race != current)
            {
                entries.Clear();
                race = current;
            }

            if (entries.TryGetValue(id, out Entry? existing))
            {
                if (existing.Settled || existing.Kinds != kinds || existing.PenaltyMilliseconds != milliseconds)
                {
                    return null;
                }

                if (!existing.Confirmation.Task.IsCompleted) return existing;
            }

            var confirmation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var entry = new Entry(current, id, kinds, milliseconds,
                apply(TimeSpan.FromMilliseconds(milliseconds), confirmation.Task, cancellationToken), confirmation);
            entries[id] = entry;
            return entry;
        }
    }

    private void RecordSentInGameSnapshot(RaceInGameSnapshot snapshot)
    {
        const int retainedSnapshotCount = 64;
        lock (inGameActionSnapshotsLock)
        {
            currentInGameActionSnapshot = snapshot;
            inGameActionSnapshots[snapshot.Revision] = snapshot;
            inGameActionSnapshotOrder.Enqueue(snapshot.Revision);
            while (inGameActionSnapshotOrder.Count > retainedSnapshotCount)
            {
                long expiredRevision = inGameActionSnapshotOrder.Dequeue();
                inGameActionSnapshots.Remove(expiredRevision);
            }
        }

        Volatile.Write(ref inGameMenuSentRevision, snapshot.Revision);
    }

    private bool IsActionValidForCurrentSnapshot(RaceInGameAction action)
    {
        lock (inGameActionSnapshotsLock)
        {
            RaceInGameSnapshot? current = currentInGameActionSnapshot;
            if (current is null ||
                !inGameActionSnapshots.TryGetValue(
                    action.SnapshotRevision,
                    out RaceInGameSnapshot? source) ||
                source.PageKind != current.PageKind)
            {
                return false;
            }

            RaceInGameControl? sourceControl = source.Controls.FirstOrDefault(
                control => string.Equals(
                    control.Id,
                    action.ControlId,
                    StringComparison.Ordinal));
            RaceInGameControl? currentControl = current.Controls.FirstOrDefault(
                control => string.Equals(
                    control.Id,
                    action.ControlId,
                    StringComparison.Ordinal));
            if (sourceControl is null ||
                currentControl is null ||
                !sourceControl.Enabled ||
                !currentControl.Enabled ||
                sourceControl.Kind != currentControl.Kind ||
                sourceControl.Kind == RaceInGameControlKind.Toggle &&
                sourceControl.Selected != currentControl.Selected)
            {
                return false;
            }

            if (action.Kind == RaceInGameActionKind.TextSubmitted)
            {
                return currentControl.Kind == RaceInGameControlKind.TextField;
            }

            return action.Kind == RaceInGameActionKind.Activate &&
                currentControl.Kind is
                    RaceInGameControlKind.Button or
                    RaceInGameControlKind.Toggle;
        }
    }

    private void ResetInGameActionSnapshots()
    {
        lock (inGameActionSnapshotsLock)
        {
            currentInGameActionSnapshot = null;
            inGameActionSnapshots.Clear();
            inGameActionSnapshotOrder.Clear();
        }
    }

    private void HandleInGameAction(RaceInGameAction action)
    {
        if (action.Kind == RaceInGameActionKind.TextSubmitted)
        {
            HandleInGameText(action.ControlId, action.Value);
            MarkInGameMenuDirty();
            return;
        }

        if (action.Kind != RaceInGameActionKind.Activate)
        {
            return;
        }

        string id = action.ControlId;
        if (id == "flow-host")
        {
            SaveDraftState(draftState with
            {
                Role = RacePanelRole.Host
            });
            _ = TransitionInGameMenu(RaceInGameTransition.SelectHost);
        }
        else if (id == "nav-home")
        {
            _ = TransitionInGameMenu(RaceInGameTransition.BackToEntry);
        }
        else if (id == "room-management")
        {
            _ = TransitionInGameMenu(RaceInGameTransition.OpenRoomManagement);
        }
        else if (id == "room-back")
        {
            _ = TransitionInGameMenu(RaceInGameTransition.BackToRoomHome);
        }
        else if (id == "host-world-next")
        {
            _ = TransitionInGameMenu(RaceInGameTransition.OpenFilterSettings);
        }
        else if (id == "host-world-seeds")
        {
            _ = TransitionInGameMenu(RaceInGameTransition.OpenSeedSettings);
        }
        else if (id == "nav-host-source")
        {
            _ = TransitionInGameMenu(RaceInGameTransition.BackToWorldSource);
        }
        else if (id == "nav-host-world")
        {
            _ = TransitionInGameMenu(RaceInGameTransition.BackToWorldSettings);
        }
        else if (id == "host-seeds-apply")
        {
            _ = TransitionInGameMenu(RaceInGameTransition.BackToWorldSettings);
        }
        else if (id == "source-random")
        {
            RaceWorldSetupSettings setup = EnsureInGameWorldSetup();
            setup.Source = RacePreferredWorldSource.Random;
            setup.SeedText = string.Empty;
            PersistInGameWorldSetup();
            _ = TransitionInGameMenu(RaceInGameTransition.SelectRandomWorld);
        }
        else if (id.StartsWith("world-size:", StringComparison.Ordinal))
        {
            EnsureInGameWorldSetup().WorldSize = id["world-size:".Length..];
            PersistInGameWorldSetup();
        }
        else if (id.StartsWith("world-difficulty:", StringComparison.Ordinal))
        {
            EnsureInGameWorldSetup().WorldDifficulty = id["world-difficulty:".Length..];
            PersistInGameWorldSetup();
        }
        else if (id.StartsWith("world-evil:", StringComparison.Ordinal))
        {
            EnsureInGameWorldSetup().WorldEvil = id["world-evil:".Length..];
            PersistInGameWorldSetup();
        }
        else if (id.StartsWith("special-seed:", StringComparison.Ordinal))
        {
            ToggleSpecialSeed(id["special-seed:".Length..]);
        }
        else if (id == "rng")
        {
            RaceWorldSetupSettings setup = EnsureInGameWorldSetup();
            setup.RngControlEnabled = !setup.RngControlEnabled;
            PersistInGameWorldSetup();
        }
        else if (id == "boss-failure-penalty")
        {
            RaceWorldSetupSettings setup = EnsureInGameWorldSetup();
            setup.BossFailurePenaltyEnabled = !setup.BossFailurePenaltyEnabled;
            PersistInGameWorldSetup();
        }
        else if (id.StartsWith("boss-penalty-kind:", StringComparison.Ordinal))
        {
            RaceWorldSetupSettings setup = EnsureInGameWorldSetup();
            if (setup.BossFailurePenaltyEnabled)
            {
                string key = id["boss-penalty-kind:".Length..];
                RaceBossPenaltyDescriptor? boss = RaceBossPenaltyConfiguration.Bosses.FirstOrDefault(
                    item => string.Equals(item.Key, key, StringComparison.Ordinal));
                if (boss is not null)
                {
                    setup.BossPenaltyEnabledKinds = RaceBossPenalty.NormalizeEnabledKinds(
                        setup.BossPenaltyEnabledKinds ^ (int)boss.Kind);
                }
            }
            PersistInGameWorldSetup();
        }
        else if (id == "pyramid")
        {
            RaceWorldSetupSettings setup = EnsureInGameWorldSetup();
            setup.PyramidEnabled = !setup.PyramidEnabled;
            PersistInGameWorldSetup();
        }
        else if (id.StartsWith("pyramid-item:", StringComparison.Ordinal))
        {
            ToggleMask(
                AutoCreatePyramidFilterItem.Mask(id["pyramid-item:".Length..]),
                static setup => setup.PyramidItemMask,
                static (setup, value) => setup.PyramidItemMask = value);
        }
        else if (id == "pyramid-coin-piles")
        {
            RaceWorldSetupSettings setup = EnsureInGameWorldSetup();
            if (setup.PyramidEnabled)
            {
                setup.PyramidCoinPileMinimum = setup.PyramidCoinPileMinimum > 0 ? 0 : setup.FilterLevels.PyramidCoins;
            }
            PersistInGameWorldSetup();
        }
        else if (id.StartsWith("pyramid-coin-pile-min:", StringComparison.Ordinal) &&
            int.TryParse(
                id["pyramid-coin-pile-min:".Length..],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out int pyramidCoinPileMinimum) &&
            AutoCreatePyramidCoinPileMinimum.All.Contains(pyramidCoinPileMinimum) &&
            pyramidCoinPileMinimum > 0)
        {
            RaceWorldSetupSettings setup = EnsureInGameWorldSetup();
            if (setup.PyramidEnabled)
            {
                setup.PyramidCoinPileMinimum = pyramidCoinPileMinimum;
            }
            PersistInGameWorldSetup();
        }
        else if (id == "crimson")
        {
            RaceWorldSetupSettings setup = EnsureInGameWorldSetup();
            if (AutoCreateAdvancedFilterEligibility.IsEligible(setup) && AutoCreateAdvancedFilterEligibility.IsCrimsonEligible(setup.WorldEvil))
            {
                setup.CrimsonEnabled = !setup.CrimsonEnabled;
            }
            PersistInGameWorldSetup();
        }
        else if (id.StartsWith("crimson-distance:", StringComparison.Ordinal))
        {
            RaceWorldSetupSettings setup = EnsureInGameWorldSetup();
            if (AutoCreateAdvancedFilterEligibility.IsEligible(setup) && AutoCreateAdvancedFilterEligibility.IsCrimsonEligible(setup.WorldEvil))
            {
                setup.CrimsonDistance = id["crimson-distance:".Length..];
            }
            PersistInGameWorldSetup();
        }
        else if (id.StartsWith("jungle-depth:", StringComparison.Ordinal))
        {
            RaceWorldSetupSettings setup = EnsureInGameWorldSetup();
            if (AutoCreateAdvancedFilterEligibility.IsEligible(setup))
            {
                setup.JungleRouteDepth = id["jungle-depth:".Length..];
            }
            PersistInGameWorldSetup();
        }
        else if (id == "jungle-route")
        {
            RaceWorldSetupSettings setup = EnsureInGameWorldSetup();
            if (AutoCreateAdvancedFilterEligibility.IsEligible(setup))
            {
                setup.JungleRouteDepth =
                    AutoCreateJungleRouteDepth.Normalize(setup.JungleRouteDepth) ==
                    AutoCreateJungleRouteDepth.None
                        ? setup.FilterLevels.JungleDepth
                        : AutoCreateJungleRouteDepth.None;
            }
            PersistInGameWorldSetup();
        }
        else if (id.StartsWith("pyramid-depth:", StringComparison.Ordinal) && int.TryParse(id[14..], out int depth) && AutoCreatePyramidFilterDepth.All.Contains(depth))
        {
            RaceWorldSetupSettings setup = EnsureInGameWorldSetup();
            if (setup.PyramidEnabled && AutoCreateAdvancedFilterEligibility.IsEligible(setup))
                setup.PyramidMaximumDepth = depth != 0 ? depth : setup.PyramidMaximumDepth > 0 ? 0 : setup.FilterLevels.PyramidDepth;
            PersistInGameWorldSetup();
        }
        else if ((id.StartsWith("starfury-distance:", StringComparison.Ordinal) || id.StartsWith("finch-staff-distance:", StringComparison.Ordinal)) &&
            int.TryParse(id[(id.IndexOf(':') + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int itemDistance))
        {
            RaceWorldSetupSettings setup = EnsureInGameWorldSetup();
            bool starfury = id.StartsWith("starfury-distance:", StringComparison.Ordinal);
            int[] values = starfury ? AutoCreateItemDistance.Starfury : AutoCreateItemDistance.FinchStaff;
            if (AutoCreateAdvancedFilterEligibility.IsEligible(setup) && values.Contains(itemDistance))
            {
                int current = starfury ? setup.StarfuryMaximumDistance : setup.FinchStaffMaximumDistance;
                if (itemDistance == 0 || current > 0)
                {
                    int previous = starfury ? setup.FilterLevels.Starfury : setup.FilterLevels.FinchStaff;
                    int next = itemDistance != 0 ? itemDistance : current > 0 ? 0 : previous;
                    if (starfury) setup.StarfuryMaximumDistance = next;
                    else setup.FinchStaffMaximumDistance = next;
                }
            }
            PersistInGameWorldSetup();
        }
        else if (id.StartsWith("dungeon-entrance:", StringComparison.Ordinal) &&
            int.TryParse(id["dungeon-entrance:".Length..], out int entranceBit) && AutoCreateDungeonEntrance.Bits.Contains(entranceBit))
        {
            if (AutoCreateAdvancedFilterEligibility.IsEligible(EnsureInGameWorldSetup()))
                ToggleMask(entranceBit, static s => s.DungeonEntranceMask, static (s, value) => s.DungeonEntranceMask = value);
        }
        else if (id.StartsWith("tree-score:", StringComparison.Ordinal) &&
            int.TryParse(id["tree-score:".Length..], out int score) && AutoCreateSpawnTree.Minimums.Contains(score))
        {
            RaceWorldSetupSettings setup = EnsureInGameWorldSetup();
            if (AutoCreateAdvancedFilterEligibility.IsEligible(setup))
                setup.TreeScoreMinimum = score != 0 ? score : setup.TreeScoreMinimum > 0 ? 0 : setup.FilterLevels.TreeScore;
            PersistInGameWorldSetup();
        }
        else if (id.StartsWith("hook-gem:", StringComparison.Ordinal) &&
            int.TryParse(id["hook-gem:".Length..], out int rank) && AutoCreateHookGem.Ranks.Contains(rank))
        {
            RaceWorldSetupSettings setup = EnsureInGameWorldSetup();
            if (AutoCreateAdvancedFilterEligibility.IsEligible(setup))
                setup.HookGemMask = rank == 0 && setup.HookGemMask != 0 ? 0 :
                    AutoCreateHookGem.AtOrAbove(rank == 0 ? setup.FilterLevels.HookGemRank : rank);
            PersistInGameWorldSetup();
        }
        else if (id.StartsWith("resource-item:", StringComparison.Ordinal))
        {
            if (AutoCreateAdvancedFilterEligibility.IsEligible(EnsureInGameWorldSetup()))
                ToggleMask(AutoCreateResourceFilterItem.Mask(id[14..]), static s => s.ResourceItemMask, static (s, v) => s.ResourceItemMask = v);
        }
        else if ((id.StartsWith("spelunker-min:", StringComparison.Ordinal) || id.StartsWith("featherfall-min:", StringComparison.Ordinal)) &&
            int.TryParse(id[(id.IndexOf(':') + 1)..], out int minimum) && AutoCreateResourceMinimum.Potions.Contains(minimum))
        {
            RaceWorldSetupSettings setup = EnsureInGameWorldSetup();
            if (AutoCreateAdvancedFilterEligibility.IsEligible(setup))
            {
                bool spelunker = id.StartsWith("spelunker", StringComparison.Ordinal);
                int current = spelunker ? setup.SpelunkerPotionMinimum : setup.FeatherfallPotionMinimum;
                int previous = spelunker ? setup.FilterLevels.Spelunker : setup.FilterLevels.Featherfall;
                int next = minimum != 0 ? minimum : current > 0 ? 0 : previous;
                if (spelunker) setup.SpelunkerPotionMinimum = next;
                else setup.FeatherfallPotionMinimum = next;
            }
            PersistInGameWorldSetup();
        }
        else if (id == "life-crystal")
        {
            RaceWorldSetupSettings setup = EnsureInGameWorldSetup();
            if (AutoCreateAdvancedFilterEligibility.IsEligible(setup))
            {
                setup.LifeCrystalMinimum = setup.LifeCrystalMinimum > 0 ? 0 : setup.FilterLevels.LifeCrystals;
            }

            PersistInGameWorldSetup();
        }
        else if (id.StartsWith("life-crystal-min:", StringComparison.Ordinal) &&
            int.TryParse(
                id["life-crystal-min:".Length..],
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out int lifeCrystalMinimum) &&
            AutoCreateResourceMinimum.LifeCrystals.Contains(lifeCrystalMinimum) &&
            lifeCrystalMinimum > 0)
        {
            RaceWorldSetupSettings setup = EnsureInGameWorldSetup();
            if (AutoCreateAdvancedFilterEligibility.IsEligible(setup))
            {
                setup.LifeCrystalMinimum = lifeCrystalMinimum;
            }

            PersistInGameWorldSetup();
        }
        else if (id == "host-generate")
        {
            _ = RunHostWorldOperationAsync();
        }
        else if (id == "join")
        {
            _ = RunJoinOperationAsync();
        }
        else if (id == "cancel")
        {
            CancelInGameOperation();
            CancelWorldGeneration();
        }
        else if (id.StartsWith("kick:", StringComparison.Ordinal))
        {
            _ = RunSimpleOperationAsync(
                Localize("Kicking player..."),
                async () =>
                {
                    await KickPlayerAsync(id["kick:".Length..]).ConfigureAwait(false);
                    return null;
                });
        }
        else if (id == "start")
        {
            _ = RunSimpleOperationAsync(Localize("Starting Race..."), async () => await StartAsync());
        }
        else if (id == "ready")
        {
            RacePlayerState? localPlayer = session.State?.Players.FirstOrDefault(player =>
                string.Equals(player.Nickname, session.Nickname, StringComparison.OrdinalIgnoreCase));
            bool nextReady = localPlayer?.IsReady != true;
            _ = RunSimpleOperationAsync(
                Localize(nextReady ? "Ready" : "Not Ready"),
                async () =>
                {
                    return await SetReadyAsync(nextReady).ConfigureAwait(false);
                });
        }
        else if (id is "restart" or "room-restart")
        {
            _ = RunSimpleOperationAsync(
                Localize("Restarting..."),
                async () =>
                {
                    RaceOperationResult<RaceRoomState> result = await RestartAsync().ConfigureAwait(false);
                    if (result.Succeeded)
                    {
                        _ = TransitionInGameMenu(RaceInGameTransition.RoomPrepared);
                    }

                    return result;
                });
        }
        else if (id == "room-close")
        {
            _ = RunSimpleOperationAsync(
                Localize("Closing room..."),
                async () =>
                {
                    await CloseRoomAsync().ConfigureAwait(false);
                    return null;
                });
        }
        else if (id == "leave-room")
        {
            _ = RunSimpleOperationAsync(
                IsHostInCurrentRoom ? Localize("Closing room...") : Localize("Leaving room..."),
                async () =>
                {
                    if (IsHostInCurrentRoom)
                    {
                        await CloseRoomAsync().ConfigureAwait(false);
                    }
                    else
                    {
                        await LeaveAsync().ConfigureAwait(false);
                    }
                    return null;
                });
        }

        MarkInGameMenuDirty();
    }

    private void HandleInGameText(string id, string value)
    {
        switch (id)
        {
            case "flow-member":
                SaveDraftState(draftState with
                {
                    Role = RacePanelRole.Member,
                    RoomCode = value
                });
                if (!RaceRoomCodeRules.IsValid(value))
                {
                    inGameMenuStatus = Localize("Room code must be four digits.");
                    break;
                }

                inGameMenuStatus = string.Empty;
                _ = RunJoinOperationAsync();
                break;
            case "room-code":
                SaveDraftState(draftState with { RoomCode = value });
                break;
            case "seed":
                RaceWorldSetupSettings setup = EnsureInGameWorldSetup();
                setup.SeedText = value;
                setup.Source = string.IsNullOrWhiteSpace(value)
                    ? RacePreferredWorldSource.Random
                    : RacePreferredWorldSource.CustomSeed;
                PersistInGameWorldSetup();
                break;
            case "fixed-seed":
                if (string.IsNullOrWhiteSpace(value))
                {
                    inGameMenuStatus = Localize("A fixed seed is required.");
                    break;
                }

                RaceWorldSetupSettings fixedSetup = EnsureInGameWorldSetup();
                fixedSetup.Source = RacePreferredWorldSource.CustomSeed;
                fixedSetup.SeedText = value.Trim();
                fixedSetup.SpecialSeeds = string.Empty;
                fixedSetup.SecretSeeds = string.Empty;
                PersistInGameWorldSetup();
                inGameMenuStatus = string.Empty;
                _ = RunHostWorldOperationAsync();
                break;
            case "secret-seeds":
                EnsureInGameWorldSetup().SecretSeeds = value;
                PersistInGameWorldSetup();
                break;
        }
    }

    private async Task RunHostWorldOperationAsync()
    {
        RaceWorldSetupSettings setup = AppSettingsCloner.CloneRaceWorldSetup(EnsureInGameWorldSetup());
        RaceWorldSettings worldSettings = BuildInGameWorldSettings(setup);
        bool filtersSeeds =
            string.Equals(
                setup.Source,
                RacePreferredWorldSource.Random,
                StringComparison.OrdinalIgnoreCase) &&
            RaceWorldSettingsFactory.HasActiveFilters(worldSettings);
        string initialStatus = filtersSeeds
            ? Localize("Filtering seeds")
            : FormatInGameProgressStatus("Generating world", 0);
        if (!TryBeginInGameOperation(
                initialStatus,
                out long operationId,
                out CancellationToken token,
                true))
        {
            return;
        }

        // Publish the first stage before filtering or world generation can
        // replace it with a later progress update.
        await Task.Delay(
            InGameMenuPollInterval + TimeSpan.FromMilliseconds(25),
            token).ConfigureAwait(false);

        string? generatedPath = null;
        try
        {
            if (!RaceWorldSettingsFactory.HasCompatibleJourneyDifficulties(worldSettings))
            {
                SetInGameOperationFailure(
                    operationId,
                    Localize("Journey characters can only be used with Journey worlds."));
                return;
            }

            var progress = new Progress<int>(value =>
            {
                if (operationId != Volatile.Read(ref inGameOperationId))
                {
                    return;
                }

                int generationPercent = Math.Clamp(
                    (int)Math.Round(Math.Clamp(value, 0, 90) * 100d / 90d),
                    0,
                    100);
                Volatile.Write(ref inGameMenuProgress, generationPercent);
                inGameMenuStatus = filtersSeeds && value <= 0
                    ? Localize("Filtering seeds")
                    : FormatInGameProgressStatus("Generating world", generationPercent);
                MarkInGameMenuDirty();
            });
            RacePanelWorldGenerationResult generation =
                string.Equals(setup.Source, RacePreferredWorldSource.CustomSeed, StringComparison.OrdinalIgnoreCase)
                    ? await GenerateCustomSeedWorldAsync(worldSettings, setup.SeedText, progress).ConfigureAwait(false)
                    : await GenerateRandomWorldAsync(worldSettings, progress).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (!generation.Succeeded || string.IsNullOrWhiteSpace(generation.WorldPath) || generation.Seed is null)
            {
                SetInGameOperationFailure(
                    operationId,
                    generation.Succeeded
                        ? Localize("World generation completed without a world file.")
                        : generation.Message);
                return;
            }

            generatedPath = generation.WorldPath;
            SetInGameOperationState(
                operationId,
                FormatInGameProgressStatus("Uploading", 0),
                0);
            var uploadProgress = new Progress<int>(value =>
            {
                if (operationId != Volatile.Read(ref inGameOperationId))
                {
                    return;
                }

                int uploadPercent = Math.Clamp(value, 0, 100);
                Volatile.Write(ref inGameMenuProgress, uploadPercent);
                inGameMenuStatus = FormatInGameProgressStatus("Uploading", uploadPercent);
                MarkInGameMenuDirty();
            });
            RaceOperationResult<RaceRoomState> upload = await UploadAssignedWorldAsync(
                draftState.ServerUrl,
                draftState.Nickname,
                generatedPath,
                worldSettings,
                generation.Seed,
                uploadProgress,
                token).ConfigureAwait(false);
            if (!upload.Succeeded)
            {
                SetInGameOperationFailure(operationId, upload.Message);
                return;
            }

            _ = TransitionInGameMenu(RaceInGameTransition.RoomPrepared);
            SetInGameOperationState(
                operationId,
                Localize("World uploaded. Preparing Race environment..."),
                100);
        }
        catch (OperationCanceledException)
        {
            SetInGameOperationFailure(operationId, Localize("Canceled."));
            if (!string.IsNullOrWhiteSpace(generatedPath))
            {
                await DiscardLocalWorldAsync(generatedPath).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or HttpRequestException or TimeoutException)
        {
            logger.LogError(ex, "In-game Race world preparation failed.");
            SetInGameOperationFailure(operationId, ex.Message);
        }
        finally
        {
            EndInGameOperation(operationId);
        }
    }

    private string FormatInGameProgressStatus(string key, int percent)
    {
        return Localize(key) +
            " " +
            Math.Clamp(percent, 0, 100).ToString(CultureInfo.InvariantCulture) +
            "%";
    }

    private async Task RunJoinOperationAsync()
    {
        if (!TryBeginInGameOperation(
                Localize("Joining room..."),
                out long operationId,
                out CancellationToken token,
                true))
        {
            return;
        }

        try
        {
            RaceOperationResult<RaceRoomState> result = await JoinRoomAsync(
                draftState.ServerUrl,
                draftState.RoomCode,
                draftState.Nickname).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (result.Succeeded)
            {
                _ = TransitionInGameMenu(
                    HasRaceStarted(result.Value)
                        ? RaceInGameTransition.RaceStarted
                        : RaceInGameTransition.RoomPrepared);
            }

            SetInGameOperationState(
                operationId,
                result.Succeeded ? Localize("Joined room.") : result.Message,
                result.Succeeded ? 100 : 0);
        }
        catch (OperationCanceledException)
        {
            SetInGameOperationFailure(operationId, Localize("Canceled."));
        }
        finally
        {
            EndInGameOperation(operationId);
        }
    }

    private async Task RunSimpleOperationAsync(
        string status,
        Func<Task<RaceOperationResult<RaceRoomState>?>> operation)
    {
        if (!TryBeginInGameOperation(status, out long operationId, out _))
        {
            return;
        }

        try
        {
            RaceOperationResult<RaceRoomState>? result = await operation().ConfigureAwait(false);
            SetInGameOperationState(
                operationId,
                result is { Succeeded: false } ? result.Message : string.Empty,
                result is { Succeeded: false } ? 0 : 100);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or HttpRequestException or OperationCanceledException or TimeoutException)
        {
            SetInGameOperationFailure(operationId, ex.Message);
        }
        finally
        {
            EndInGameOperation(operationId);
        }
    }
}
