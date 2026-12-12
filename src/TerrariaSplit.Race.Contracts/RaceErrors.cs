namespace TerrariaSplit.Race.Contracts;

public static class RaceErrors
{
    public const string InvalidRequest = "invalid_request";
    public const string IncompatibleTerraria = "incompatible_terraria";
    public const string RoomNotFound = "room_not_found";
    public const string RoomClosed = "room_closed";
    public const string NicknameTaken = "nickname_taken";
    public const string PlayerNotFound = "player_not_found";
    public const string HostOnly = "host_only";
    public const string CannotKickHost = "cannot_kick_host";
    public const string SeedRequired = "seed_required";
    public const string WorldRequired = "world_required";
    public const string WorldUploadRequired = "world_upload_required";
    public const string UploadOperationConflict = "upload_operation_conflict";
    public const string RouteRequired = "route_required";
    public const string InvalidSplit = "invalid_split";
    public const string StalePackage = "stale_package";
    public const string StaleRun = "stale_run";
    public const string PlayersNotReady = "players_not_ready";
    public const string RaceNotStarted = "race_not_started";
    public const string RaceAlreadyStarted = "race_already_started";
    public const string ServerCapacity = "server_capacity";
    public const string SeedGenerationFailed = "seed_generation_failed";
}
