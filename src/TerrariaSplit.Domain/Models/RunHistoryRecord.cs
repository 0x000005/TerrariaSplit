using System.Text.Json.Serialization;

namespace TerrariaSplit.Models;

public sealed record RunHistoryRoute(
    string Id,
    string Name,
    IReadOnlyList<SplitRouteEntry> Entries,
    ReferenceSplitSet? Reference = null);

public sealed class RunHistoryRecord
{
    public string Name { get; set; } = string.Empty;
    public Dictionary<string, string> Splits { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RunHistoryRoute? Route { get; set; }
}
