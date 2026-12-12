using Microsoft.Extensions.Logging;
using TerrariaSplit.Configuration;
using TerrariaSplit.Desktop.Overlay;
using TerrariaSplit.Infrastructure;
using TerrariaSplit.Models;
using TerrariaSplit.Race.Contracts;

namespace TerrariaSplit.Desktop.Race;

/// <summary>Prepares packaged and room-embedded textures outside the paint path.</summary>
internal sealed class RaceLeaderboardIconCache : IDisposable
{
    private readonly OverlayIconCache packaged = new();
    private readonly Dictionary<string, EmbeddedIcon> embedded = new(StringComparer.OrdinalIgnoreCase);

    public RaceLeaderboardIconCache()
    {
        packaged.LoadFailed = (path, exception) => AppLog.Event(LogLevel.Warning, "RaceLeaderboard", "race.leaderboard.icon.unavailable", new { path }, exception);
    }

    public OverlayIconFrameSet? Resolve(RaceLeaderboardEntry entry, RaceRoomState state, AppSettings settings)
    {
        RaceSplitDefinition? split = state.Route?.Splits.FirstOrDefault(candidate =>
            candidate.Index == entry.LastSplitIndex || string.Equals(candidate.Id, entry.LastSplitId, StringComparison.OrdinalIgnoreCase));
        string key = ResolveKey(entry, split);
        string fileName = ResolveFileName(entry, split, key);
        if (string.IsNullOrWhiteSpace(fileName)) return null;
        IReadOnlyList<RaceRouteIconPayload> payloads = state.Route?.Icons ?? [];
        RaceRouteIconPayload? payload = payloads.FirstOrDefault(icon =>
            string.Equals(icon.Key, key, StringComparison.OrdinalIgnoreCase) && string.Equals(icon.FileName, fileName, StringComparison.OrdinalIgnoreCase))
            ?? payloads.FirstOrDefault(icon => string.Equals(icon.FileName, fileName, StringComparison.OrdinalIgnoreCase))
            ?? payloads.FirstOrDefault(icon => !string.IsNullOrWhiteSpace(key) && string.Equals(icon.Key, key, StringComparison.OrdinalIgnoreCase));
        if (payload?.DataBase64 is string data && !string.IsNullOrWhiteSpace(data))
        {
            string cacheKey = payload.Key + "|" + payload.FileName;
            if (!embedded.TryGetValue(cacheKey, out EmbeddedIcon? cached) || !string.Equals(cached.Data, data, StringComparison.Ordinal))
            {
                cached?.Frames?.Dispose();
                OverlayIconFrameSet? frames = null;
                try
                {
                    frames = OverlayIconFrameSet.Decode(Convert.FromBase64String(data), string.IsNullOrWhiteSpace(payload.Key) ? key : payload.Key);
                }
                catch (Exception exception) when (exception is FormatException or ArgumentException or IOException or NotSupportedException)
                {
                    AppLog.Event(LogLevel.Warning, "RaceLeaderboard", "race.leaderboard.embedded-icon.invalid", new { key = payload.Key, fileName = payload.FileName }, exception);
                }
                cached = new EmbeddedIcon(data, frames);
                embedded[cacheKey] = cached;
            }
            if (cached.Frames is not null) return cached.Frames;
        }

        var definition = new SplitDefinition(entry.LastSplitId ?? key, entry.LastIconDisplayName ?? entry.LastSplitId ?? key,
            SplitCondition.All([]), [fileName], [key], [key]);
        packaged.Prepare([SplitStatusSnapshot.FromDefinition(definition)], settings, prepareLighting: false);
        return packaged.GetFrames(definition, 0, lit: true, current: false);
    }

    public void Clear()
    {
        packaged.Clear();
        foreach (EmbeddedIcon image in embedded.Values) image.Frames?.Dispose();
        embedded.Clear();
    }

    public void Dispose()
    {
        Clear();
        packaged.Dispose();
    }

    private static string ResolveKey(RaceLeaderboardEntry entry, RaceSplitDefinition? split)
    {
        if (split is not null)
        {
            if (!string.IsNullOrWhiteSpace(entry.LastTargetId) && split.IconKeys.Any(key => string.Equals(key, entry.LastTargetId, StringComparison.OrdinalIgnoreCase)))
                return entry.LastTargetId.Trim();
            if (split.IconKeys.Count == 1) return split.IconKeys[0];
        }
        if (!string.IsNullOrWhiteSpace(entry.LastTargetId)) return entry.LastTargetId.Trim();
        if (!string.IsNullOrWhiteSpace(entry.LastFactKey) && SplitCatalog.TryGetTargetByFactKey(entry.LastFactKey, out SplitTargetDefinition target)) return target.Id;
        return entry.LastSplitId?.Trim() ?? string.Empty;
    }

    private static string ResolveFileName(RaceLeaderboardEntry entry, RaceSplitDefinition? split, string key)
    {
        if (!string.IsNullOrWhiteSpace(entry.LastIconFileName)) return entry.LastIconFileName.Trim();
        if (split is not null)
        {
            for (int index = 0; index < split.IconKeys.Count && index < split.IconFileNames.Count; index++)
                if (string.Equals(split.IconKeys[index], key, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(split.IconFileNames[index]))
                    return split.IconFileNames[index];
            if ((uint)entry.LastConditionIndex < (uint)split.Conditions.Count && !string.IsNullOrWhiteSpace(split.Conditions[entry.LastConditionIndex].IconFileName))
                return split.Conditions[entry.LastConditionIndex].IconFileName!;
            if (split.IconFileNames.Count == 1 && !string.IsNullOrWhiteSpace(split.IconFileNames[0])) return split.IconFileNames[0];
        }
        if (!string.IsNullOrWhiteSpace(entry.LastTargetId) && SplitCatalog.TryGetTarget(entry.LastTargetId, out SplitTargetDefinition target)) return target.IconFileName;
        if (!string.IsNullOrWhiteSpace(entry.LastFactKey) && SplitCatalog.TryGetTargetByFactKey(entry.LastFactKey, out SplitTargetDefinition factTarget)) return factTarget.IconFileName;
        return !string.IsNullOrWhiteSpace(key) && SplitCatalog.TryGetReferenceIconFileName(key, out string reference) ? reference : string.Empty;
    }

    private sealed record EmbeddedIcon(string Data, OverlayIconFrameSet? Frames);
}
