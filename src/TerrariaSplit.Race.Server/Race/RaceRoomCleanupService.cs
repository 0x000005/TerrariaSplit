namespace TerrariaSplit.Race.Server;

public sealed class RaceRoomCleanupService(
    RaceRoomManager rooms,
    RaceRoomLifetime lifetime,
    ILogger<RaceRoomCleanupService> logger,
    TimeProvider timeProvider) : BackgroundService
{
    private static readonly TimeSpan ScanInterval = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan MaximumIdleTime = TimeSpan.FromHours(24);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(ScanInterval, timeProvider);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            var closed = rooms.CloseInactiveRooms(timeProvider.GetUtcNow() - MaximumIdleTime);
            foreach (var room in closed)
            {
                try { await lifetime.CloseAsync(room); }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Race room cleanup failed. Room={RoomCode}", room.RoomCode);
                }
            }
        }
    }
}
