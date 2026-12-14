using Microsoft.AspNetCore.SignalR;
using TerrariaSplit.Race.Contracts;

namespace TerrariaSplit.Race.Server;

/// <summary>One connection registry per server. Group names, files and receipts use non-recycled room keys.</summary>
public sealed class RaceRoomLifetime(
    RaceRoomManager rooms, RaceWorldUploadCoordinator uploads, IHubContext<RaceHub> hub,
    ILogger<RaceRoomLifetime> logger)
{
    private sealed record Attachment(string InstanceId, string RoomCode, string Nickname);
    private readonly object sync = new();
    private readonly Dictionary<string, Attachment> connections = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> players = new(StringComparer.OrdinalIgnoreCase);
    private static string PlayerKey(Attachment value) => value.InstanceId + ":" + value.Nickname;

    // An empty ID never identifies a room. A detached or replaced connection must
    // not fall back to looking up a new room by its recycled public code.
    internal string BoundInstance(string connectionId, string nickname)
    {
        lock (sync)
            return connections.TryGetValue(connectionId, out var current) &&
                string.Equals(current.Nickname, nickname?.Trim(), StringComparison.OrdinalIgnoreCase)
                ? current.InstanceId : string.Empty;
    }

    public async Task<RaceRoomState?> AttachAsync(string connectionId, RaceRoomState state, string nickname)
    {
        var attachment = new Attachment(state.InstanceId, state.RoomCode, nickname.Trim());
        string? previousConnection = null;
        string? previousGroup = null;
        bool attached;
        lock (sync)
        {
            attached = rooms.IsCurrent(state);
            if (attached)
            {
                if (connections.TryGetValue(connectionId, out var previous))
                {
                    players.Remove(PlayerKey(previous));
                    if (previous.InstanceId != state.InstanceId) previousGroup = previous.InstanceId;
                }
                if (players.TryGetValue(PlayerKey(attachment), out var other) && other != connectionId)
                {
                    previousConnection = other;
                    connections.Remove(other);
                }
                connections[connectionId] = attachment;
                players[PlayerKey(attachment)] = connectionId;
            }
        }
        if (!attached) return null;
        if (previousGroup is not null) await RemoveGroupAsync(connectionId, previousGroup);
        if (previousConnection is not null) await RemoveGroupAsync(previousConnection, state.InstanceId);
        await hub.Groups.AddToGroupAsync(connectionId, state.InstanceId);
        lock (sync)
        {
            if (connections.TryGetValue(connectionId, out var current) && ReferenceEquals(current, attachment))
            {
                // Subscribe before sampling. A simultaneous join or reconnect may
                // have been broadcast while SignalR was adding this connection.
                if (rooms.GetRoomState(state.RoomCode).Value is { } latest &&
                    latest.InstanceId == state.InstanceId && latest.Status != RaceRoomStatus.Closed &&
                    latest.Players.Any(player => string.Equals(player.Nickname, attachment.Nickname,
                        StringComparison.OrdinalIgnoreCase))) return latest;
                connections.Remove(connectionId);
                players.Remove(PlayerKey(attachment));
            }
            else if (current?.InstanceId == state.InstanceId) return null;
        }
        // A close or reconnect may have completed while SignalR was adding this connection.
        await RemoveGroupAsync(connectionId, state.InstanceId);
        return null;
    }

    public RaceRoomState? Disconnected(string connectionId, out string nickname)
    {
        lock (sync)
        {
            nickname = string.Empty;
            if (!connections.Remove(connectionId, out var attachment)) return null;
            players.Remove(PlayerKey(attachment));
            nickname = attachment.Nickname;
            return rooms.DisconnectPlayer(attachment.RoomCode, nickname, attachment.InstanceId).Value;
        }
    }

    public async Task<string[]> DetachAsync(RaceRoomState room, string? nickname = null)
    {
        string[] ids;
        lock (sync)
        {
            ids = connections.Where(pair => pair.Value.InstanceId == room.InstanceId &&
                    (nickname is null || string.Equals(pair.Value.Nickname, nickname.Trim(), StringComparison.OrdinalIgnoreCase)))
                .Select(pair => pair.Key).ToArray();
            foreach (var id in ids)
            {
                players.Remove(PlayerKey(connections[id]));
                connections.Remove(id);
            }
        }
        await Task.WhenAll(ids.Select(id => RemoveGroupAsync(id, room.InstanceId)));
        return ids;
    }

    private async Task RemoveGroupAsync(string id, string instanceId)
    {
        try { await hub.Groups.RemoveFromGroupAsync(id, instanceId); }
        catch (Exception ex) { logger.LogWarning(ex, "Could not remove the connection from its former Race group."); }
    }

    public async Task CloseAsync(RaceRoomState state, string actor = "")
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await hub.Clients.Group(state.InstanceId).SendAsync("RaceRosterChanged",
                new RaceRosterChanged(RaceRoomStateUpdateKind.RoomClosed, state, actor.Trim()), timeout.Token);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Race room close broadcast failed. Room={RoomCode}", state.RoomCode);
        }
        finally
        {
            await Task.WhenAll(DetachAsync(state), uploads.DeleteRoomAsync(state));
        }
    }
}
