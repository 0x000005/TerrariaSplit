using TerrariaSplit.Race.Client;
using TerrariaSplit.Race.Contracts;

namespace TerrariaSplit.UI;

internal abstract class RaceWorldFileWorkspace(ILogger logger, TimeProvider? timeProvider)
{
    protected ILogger Logger { get; } = logger;
    protected TimeProvider Clock { get; } = timeProvider ?? TimeProvider.System;
    public abstract StringComparison PathComparison { get; }

    public ValueTask<string> CreateDownloadPathAsync(RaceRoomState state, CancellationToken token)
    {
        string fileName = NormalizeFileName(state.WorldFile?.FileName);
        string stem = string.IsNullOrWhiteSpace(fileName)
            ? CreateWorldStem(state.WorldFile?.UploadedAtUtc ?? Clock.GetLocalNow())
            : Path.GetFileNameWithoutExtension(fileName);
        return CreateWorldPathAsync(stem, token);
    }

    public ValueTask<string> PrepareForUploadAsync(string sourcePath, DateTimeOffset timestamp, CancellationToken token)
    {
        if (!RaceWorldFileValidator.IsValidWorldFilePath(sourcePath))
        {
            throw new InvalidOperationException("A valid world file is required.");
        }

        return PrepareValidWorldForUploadAsync(sourcePath, timestamp, token);
    }

    public abstract void Delete(string worldPath);
    public abstract bool Exists(string? worldPath);
    protected abstract ValueTask<string> PrepareValidWorldForUploadAsync(string sourcePath, DateTimeOffset timestamp, CancellationToken token);
    protected abstract ValueTask<string> CreateWorldPathAsync(string stem, CancellationToken token);
    protected abstract string SanitizeFileStem(string stem);

    public string CreateWorldStem(DateTimeOffset timestamp) =>
        SanitizeFileStem($"TerrariaRace-{timestamp.LocalDateTime:yyyyMMddHHmmss}");

    public string CreateRevisionKey(RaceRoomState room, RaceWorldFileInfo worldFile)
    {
        string key = string.Join(
            "|",
            room.RoomCode.Trim(),
            room.InstanceId,
            room.PackageRevision.ToString(System.Globalization.CultureInfo.InvariantCulture),
            NormalizeFileName(worldFile.FileName),
            (worldFile.Sha256 ?? string.Empty).Trim(),
            worldFile.UploadedAtUtc.UtcDateTime.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return PathComparison == StringComparison.OrdinalIgnoreCase ? key.ToUpperInvariant() : key;
    }

    public string NormalizeFileName(string? fileName)
    {
        string name = Path.GetFileName((fileName ?? string.Empty).Replace('\\', '/')).Trim();
        return string.Equals(Path.GetExtension(name), ".wld", StringComparison.OrdinalIgnoreCase)
            ? name
            : string.Empty;
    }
}
