using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TerrariaSplit.Terraria.Automation;

internal static class TerrariaServerGeneration
{
    private static readonly Regex ServerProgressPattern = new(
        @"^\s*(\d{1,3}(?:\.\d+)?)\s*%\s+-\s+.+\s+-\s+\d{1,3}(?:\.\d+)?\s*%\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string BuildConfig(string worldPath, AutoCreateWorldSettings settings, string seedText,
        string? requestedName, string? appLanguage, int port, TerrariaWorldSeedMetadata? effectiveSeed = null)
    {
        string worldName = ResolveWorldName(requestedName, appLanguage);
        if (seedText.IndexOfAny(['\r', '\n']) >= 0 || worldPath.IndexOfAny(['\r', '\n']) >= 0)
            throw new InvalidDataException("Server configuration values cannot contain line breaks.");

        // An absent world= target is required for autocreate; otherwise the server waits on stdin.
        return new StringBuilder()
            .AppendLine("world=" + worldPath)
            .AppendLine("autocreate=" + (effectiveSeed?.SizeCode ?? TerrariaWorldSeedOptions.SizeCode(settings.WorldSize)).ToString(CultureInfo.InvariantCulture))
            .AppendLine("worldname=" + worldName)
            .AppendLine("worldpath=" + Path.GetDirectoryName(worldPath) + Path.DirectorySeparatorChar)
            .AppendLine("difficulty=" + (effectiveSeed?.DifficultyCode - 1 ?? TerrariaWorldSeedOptions.ServerDifficultyCode(settings.WorldDifficulty)).ToString(CultureInfo.InvariantCulture))
            .AppendLine("seed=" + seedText)
            .AppendLine("maxplayers=1")
            .AppendLine("port=" + port.ToString(CultureInfo.InvariantCulture))
            .AppendLine("language=" + TerrariaLanguageCodes.FromAppLanguage(appLanguage))
            .AppendLine("secure=0")
            .AppendLine("upnp=0")
            .ToString();
    }

    private static string ResolveWorldName(string? requestedName, string? appLanguage)
    {
        if (requestedName?.Any(char.IsControl) == true)
            throw new InvalidDataException("The world name must not contain control characters.");
        string name = string.IsNullOrWhiteSpace(requestedName)
            ? TerrariaWorldNameGenerator.Create(appLanguage)
            : requestedName.Trim();
        if (name is "." or ".." || name.Any(char.IsControl) ||
            name.IndexOfAny(['/', '\\', ':']) >= 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException("The world name must be a single filename stem without paths or control characters.");
        return name;
    }

    internal static bool TryParseServerProgressPercent(string line, out int percent)
    {
        percent = 0;
        Match match = ServerProgressPattern.Match(line);
        if (!match.Success ||
            !double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double rawPercent))
        {
            return false;
        }

        percent = Math.Clamp((int)Math.Round(rawPercent, MidpointRounding.AwayFromZero), 0, 100);
        return true;
    }
}
