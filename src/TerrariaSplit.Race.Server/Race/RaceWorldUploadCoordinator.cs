using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using TerrariaSplit.Race.Contracts;

namespace TerrariaSplit.Race.Server;

public sealed record RaceWorldUploadRequest(
    Guid OperationId,
    string RoomCode,
    string Nickname,
    string FileName,
    RaceRoutePayload Route,
    RaceWorldSettings WorldSettings,
    RaceSeedAssignment? Seed,
    string? InstanceId = null);

public sealed record RaceWorldUploadOutcome(
    RaceOperationResult<RaceRoomState> Result,
    bool PackageChanged);

public sealed class RaceWorldUploadCoordinator
{
    private const int MaximumRememberedOperationsPerRoom = 64;
    private readonly ConcurrentDictionary<string, RoomUploadState> roomStates =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly RaceRoomManager rooms;
    private readonly RaceWorldFileStore worldFiles;

    public RaceWorldUploadCoordinator(
        RaceRoomManager rooms,
        RaceWorldFileStore worldFiles)
    {
        this.rooms = rooms;
        this.worldFiles = worldFiles;
    }

    public async Task<RaceWorldUploadOutcome> PublishAsync(
        RaceWorldUploadRequest request,
        Stream source,
        CancellationToken cancellationToken)
    {
        if (request.OperationId == Guid.Empty)
        {
            return Failure(RaceErrors.InvalidRequest, "Upload operation id is required.");
        }

        string roomCode = NormalizeRoomCode(request.RoomCode);
        var authorization = rooms.AuthorizeWorldUpload(roomCode, request.Nickname);
        if (authorization.Value is not { } room)
            return new(authorization, PackageChanged: false);
        if (request.InstanceId is not null && room.InstanceId != request.InstanceId)
            return Failure(RaceErrors.RoomClosed, "The original room was closed.");
        RoomUploadState roomState = roomStates.GetOrAdd(room.InstanceId, static _ => new RoomUploadState());
        await roomState.Gate.WaitAsync(cancellationToken);
        RaceStoredWorldFile? stored = null;
        try
        {
            if (!rooms.IsCurrent(room))
            {
                roomStates.TryRemove(new KeyValuePair<string, RoomUploadState>(room.InstanceId, roomState));
                return Failure(RaceErrors.RoomClosed, "The original room was closed.");
            }

            stored = await worldFiles.SaveAsync(
                room.InstanceId,
                request.Nickname,
                request.FileName,
                source,
                cancellationToken);
            string fingerprint = CreateFingerprint(request, stored.Info);

            if (roomState.TryGetReceipt(request.OperationId, out string previousFingerprint))
            {
                DiscardStagedFileIfUnreferenced(room, stored);
                if (!string.Equals(previousFingerprint, fingerprint, StringComparison.Ordinal))
                {
                    return Failure(
                        RaceErrors.UploadOperationConflict,
                        "The upload operation id was already used for different package content.");
                }

                RaceOperationResult<RaceRoomState> current = rooms.GetRoomState(roomCode);
                if (current.Value?.InstanceId != room.InstanceId)
                    return Failure(RaceErrors.RoomClosed, "The original room was closed.");
                return new RaceWorldUploadOutcome(current, PackageChanged: false);
            }

            RaceOperationResult<RaceRoomState> result = rooms.PublishWorldFile(
                new RaceWorldFilePublishRequest(
                    roomCode,
                    request.Nickname,
                    request.Route,
                    request.WorldSettings,
                    request.Seed,
                    stored.Info),
                out RaceWorldFileInfo? replacedWorldFile, room.InstanceId);
            if (!result.Succeeded)
            {
                DiscardStagedFileIfUnreferenced(room, stored);
                return new RaceWorldUploadOutcome(result, PackageChanged: false);
            }

            roomState.Remember(request.OperationId, fingerprint);
            if (replacedWorldFile is not null &&
                !HasSameStorageIdentity(replacedWorldFile, stored.Info))
            {
                worldFiles.DeleteStoredFile(room.InstanceId, replacedWorldFile);
            }

            return new RaceWorldUploadOutcome(result, PackageChanged: true);
        }
        catch
        {
            if (stored is not null)
            {
                DiscardStagedFileIfUnreferenced(room, stored);
            }

            throw;
        }
        finally
        {
            roomState.Gate.Release();
        }
    }

    public async Task DeleteRoomAsync(RaceRoomState room)
    {
        if (room.Status != RaceRoomStatus.Closed || !Guid.TryParseExact(room.InstanceId, "N", out _))
            throw new InvalidOperationException("Only closed room instances can be removed.");

        if (roomStates.TryRemove(room.InstanceId, out var uploads))
        {
            await uploads.Gate.WaitAsync().ConfigureAwait(false);
            try { worldFiles.DeleteRoom(room.InstanceId); }
            finally { uploads.Gate.Release(); }
        }
        else
        {
            worldFiles.DeleteRoom(room.InstanceId);
        }
    }

    private void DiscardStagedFileIfUnreferenced(
        RaceRoomState room,
        RaceStoredWorldFile stored)
    {
        if (!stored.WasCreated)
        {
            return;
        }

        RaceOperationResult<RaceRoomState> current = rooms.GetRoomState(room.RoomCode);
        if (current.Value?.InstanceId == room.InstanceId &&
            current.Value?.WorldFile is RaceWorldFileInfo currentWorldFile &&
            HasSameStorageIdentity(currentWorldFile, stored.Info))
        {
            return;
        }

        worldFiles.DeleteStoredFile(stored);
    }

    private static string CreateFingerprint(
        RaceWorldUploadRequest request,
        RaceWorldFileInfo worldFile)
    {
        var payload = new UploadFingerprintPayload(
            request.Nickname.Trim(),
            worldFile.FileName,
            worldFile.Length,
            worldFile.Sha256,
            request.Route,
            request.WorldSettings,
            request.Seed);
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(payload);
        return Convert.ToHexString(SHA256.HashData(json));
    }

    private static bool HasSameStorageIdentity(
        RaceWorldFileInfo left,
        RaceWorldFileInfo right)
    {
        return left.Length == right.Length &&
            string.Equals(left.Sha256, right.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    private static RaceWorldUploadOutcome Failure(string errorCode, string message)
    {
        return new RaceWorldUploadOutcome(
            RaceOperationResult<RaceRoomState>.Failure(errorCode, message),
            PackageChanged: false);
    }

    private static string NormalizeRoomCode(string value)
    {
        return value.Trim().ToUpperInvariant();
    }

    private sealed class RoomUploadState
    {
        private readonly Dictionary<Guid, string> receipts = [];
        private readonly Queue<Guid> receiptOrder = [];

        public SemaphoreSlim Gate { get; } = new(1, 1);

        public bool TryGetReceipt(Guid operationId, out string fingerprint)
        {
            return receipts.TryGetValue(operationId, out fingerprint!);
        }

        public void Remember(Guid operationId, string fingerprint)
        {
            if (!receipts.TryAdd(operationId, fingerprint))
            {
                return;
            }

            receiptOrder.Enqueue(operationId);
            while (receiptOrder.Count > MaximumRememberedOperationsPerRoom)
            {
                receipts.Remove(receiptOrder.Dequeue());
            }
        }

    }

    private sealed record UploadFingerprintPayload(
        string Nickname,
        string FileName,
        long Length,
        string Sha256,
        RaceRoutePayload Route,
        RaceWorldSettings WorldSettings,
        RaceSeedAssignment? Seed);
}
