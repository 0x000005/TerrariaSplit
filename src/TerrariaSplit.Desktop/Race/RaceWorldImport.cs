using TerrariaSplit.Terraria.Automation;
using TerrariaSplit.Localization;
using TerrariaSplit.Race.Contracts;

namespace TerrariaSplit.Desktop.Race;

internal sealed class RacePanelException(string key, Exception? inner = null, string? detail = null)
    : InvalidOperationException(Format(key, false, detail), inner)
{
    public string Localize(bool isChinese) => Format(key, isChinese, detail);

    private static string Format(string key, bool isChinese, string? detail)
    {
        string message = Localizer.Get(key, isChinese);
        return detail is null ? message : string.Format(message, detail);
    }
}

internal sealed record RaceWorldImport(RaceWorldSettings WorldSettings, string SeedText)
{
    public static RaceWorldImport Read(string path, RaceWorldSettings preferences)
    {
        try
        {
            // Keep the validated file stable while the shared readers inspect its
            // race format, complete metadata and identity.
            using FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!RaceWorldFileValidator.TryValidateWorldFile(path, out string diagnostic) ||
                !TerrariaWorldFileMetadataReader.TryRead(path, out var metadata, out diagnostic) ||
                !RaceWorldFileValidator.TryReadWorldIdentity(path, out var identity, out diagnostic) ||
                identity is null)
            {
                throw new InvalidDataException(diagnostic);
            }

            return new RaceWorldImport(preferences with
            {
                WorldName = identity.Name,
                SizeCode = metadata.SizeCode,
                DifficultyCode = metadata.DifficultyCode,
                PlayerDifficultyCode = RacePlayerDifficultyCodes.ForWorldDifficulty(metadata.DifficultyCode),
                HasCrimson = metadata.HasCrimson,
                SpecialSeedMask = metadata.SpecialSeedMask,
                SecretSeeds = string.Empty,
                Cheats = RaceCheatSettings.Disabled
            }, metadata.SeedText);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
        {
            throw new RacePanelException("Race world import failed", exception, exception.Message);
        }
    }
}
