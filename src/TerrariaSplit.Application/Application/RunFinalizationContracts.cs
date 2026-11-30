namespace TerrariaSplit.Application;

public sealed record PersonalBestSnapshotRequest(
    IReadOnlyDictionary<string, string> Splits,
    string BossName,
    string PreviousTime,
    string NewTime);

public sealed record PersonalBestFinalizationPlan(
    long PlanId,
    bool RequiresConfirmation,
    string ConfirmationText,
    IReadOnlyDictionary<string, string>? SegmentBestValues,
    PersonalBestSnapshotRequest? SegmentSnapshot,
    IReadOnlyDictionary<string, string>? PersonalBestTimes,
    PersonalBestSnapshotRequest? TimeSnapshot,
    string RouteId = "",
    string TargetTimeSet = "",
    string TargetSegmentSet = "",
    IReadOnlyList<SplitRouteEntry>? RouteEntries = null);

public sealed record PersonalBestFinalizationResult(
    long PlanId,
    bool Approved,
    ReferenceSplitSet? SegmentSnapshot,
    ReferenceSplitSet? TimeSnapshot,
    IReadOnlyList<OperationResult> Failures,
    RouteComparisonData? LatestData = null)
{
    public static PersonalBestFinalizationResult Declined(long planId)
    {
        return new PersonalBestFinalizationResult(planId, false, null, null, []);
    }
}
