using TerrariaSplit.Race.Client;
using TerrariaSplit.Race.Contracts;

namespace TerrariaSplit.UI;

internal abstract class RaceWorldFileWorkspace(ILogger logger, TimeProvider? timeProvider)
{
    protected ILogger Logger { get; } = logger;
    protected TimeProvider Clock { get; } = timeProvider ?? TimeProvider.System;
    public abstract StringComparison PathComparison { get; }

    public string CreateDownloadPath(RaceRoomState state)
    {
        string fileName = NormalizeFileName(state.WorldFile?.FileName);
        string stem = string.IsNullOrWhiteSpace(fileName)
            ? CreateWorldStem(state.WorldFile?.UploadedAtUtc ?? Clock.GetLocalNow())
            : Path.GetFileNameWithoutExtension(fileName);
        return CreateWorldPath(stem);
    }

    public string PrepareForUpload(string sourcePath, DateTimeOffset timestamp)
    {
        if (!RaceWorldFileValidator.IsValidWorldFilePath(sourcePath))
        {
            throw new InvalidOperationException("A valid world file is required.");
        }

        return PrepareValidWorldForUpload(sourcePath, timestamp);
    }

    public abstract void Delete(string worldPath);
    public abstract bool Exists(string? worldPath);
    protected abstract string PrepareValidWorldForUpload(string sourcePath, DateTimeOffset timestamp);
    protected abstract string CreateWorldPath(string stem);
    protected abstract string SanitizeFileStem(string stem);

    public string CreateWorldStem(DateTimeOffset timestamp) =>
        SanitizeFileStem($"TerrariaRace-{timestamp.LocalDateTime:yyyyMMddHHmmss}");

    public string CreateRevisionKey(string roomCode, RaceWorldFileInfo worldFile)
    {
        string key = string.Join(
            "|",
            roomCode.Trim(),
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
