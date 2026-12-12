using System.Text.Json;
using System.Text.Json.Serialization;
using TerrariaSplit.Compatibility;

namespace TerrariaSplit.Terraria.WorldGeneration;

internal static class ResourceJudgeProtocolSerializer
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter() }
    };

    public static ResourceJudgeResult DeserializeResponse(string responseJson, string expectedRequestId,
        TerrariaResourceJudgeVersion expectedVersion = TerrariaResourceJudgeVersion.Version1461)
    {
        ResourceJudgeResult result;
        try
        {
            result = JsonSerializer.Deserialize<ResourceJudgeResult>(responseJson, JsonOptions)
                ?? throw new InvalidDataException("World filter returned an empty JSON value.");
        }
        catch (JsonException ex) { throw new InvalidDataException("World filter returned invalid protocol JSON.", ex); }
        TerrariaResourceJudgeBuild build = TerrariaResourceJudgeBuilds.ForVersion(expectedVersion);
        if (result.ProtocolVersion != ResourceJudgeProtocol.Version || result.CompatibilityId != build.CompatibilityId)
            throw new InvalidDataException("World Filter protocol/compatibility mismatch.");
        if ((result.Complete || result.TerrariaVersion is not null) && result.TerrariaVersion != build.TerrariaVersion)
            throw new InvalidDataException($"World Filter Terraria version mismatch: expected {build.TerrariaVersion}, got {result.TerrariaVersion ?? "missing"}.");
        if ((result.Complete || result.GenerationCompatibilityId is not null) && result.GenerationCompatibilityId != build.GenerationCompatibilityId)
            throw new InvalidDataException($"World Filter generation compatibility mismatch: expected {build.GenerationCompatibilityId}, got {result.GenerationCompatibilityId ?? "missing"}.");
        if (result.RequestId != expectedRequestId) throw new InvalidDataException("World Filter requestId mismatch.");
        if (!Enum.IsDefined(result.Status))
            throw new InvalidDataException("World Filter returned an unknown status.");
        if (result.Status == ResourceJudgeStatus.Complete && !ValidDecision(result))
            throw new InvalidDataException("Complete World Filter response has invalid decision data.");
        return result;
    }

    private static bool ValidDecision(ResourceJudgeResult r)
    {
        if (!r.Complete || r.Decision is not (ResourceJudgeDecision.Accepted or ResourceJudgeDecision.Rejected) || string.IsNullOrEmpty(r.SeedText) || string.IsNullOrEmpty(r.Reason) ||
            r.RequestedThreads is < 0 or > WorldFilterThreadPolicy.MaximumThreads || r.AvailableThreads < 1 ||
            r.Threads != WorldFilterThreadPolicy.Select(r.RequestedThreads, r.AvailableThreads) ||
            r.PlannedEndPass is not (29 or 32 or 40 or 42 or 53 or 59 or 69 or 93 or 97) ||
            !double.IsFinite(r.DurationMs) || r.DurationMs < 0 || !double.IsFinite(r.GenerationMs) || r.GenerationMs < 0)
            return false;
        bool fast = r.ExecutionPath == "PyramidFast";
        if (!fast && r.ExecutionPath != "FullPrefix") return false;
        if (fast && r.PlannedEndPass != 40) return false;
        if (r.EarlyRejected != (r.Decision == ResourceJudgeDecision.Rejected && r.CheckpointPassIndex < r.PlannedEndPass)) return false;
        if (r.CheckpointPassIndex > r.PlannedEndPass) return false;
        if (r.Decision != ResourceJudgeDecision.Rejected) return r.CheckpointPassIndex == r.PlannedEndPass;
        return fast ? r.CheckpointPassIndex is 2 or 32 or 40 : r.CheckpointPassIndex is 1 or 2 or 29 or 32 or 40 or 42 or 53 or 59 or 69 or 93 or 97;
    }
}
