namespace TerrariaSplit.Terraria.Automation;

public sealed record TerrariaRaceWorldGenerationResult(bool Succeeded, string WorldPath, string Message, bool Retryable)
{
    public static TerrariaRaceWorldGenerationResult Success(string worldPath) => new(true, worldPath, string.Empty, false);
    public static TerrariaRaceWorldGenerationResult Failure(string message, bool retryable = false) => new(false, string.Empty, message, retryable);
}

public sealed record TerrariaRaceSeedFilterCandidate(string SeedText, int BatchIndex, string Detail);

public sealed record TerrariaRaceSeedFilterBatchResult(
    IReadOnlyList<TerrariaRaceSeedFilterCandidate> AcceptedCandidates,
    int EvaluatedCount,
    string FatalError,
    string Detail,
    int ConsecutiveCandidateFailures)
{
    public bool HasFatalError => !string.IsNullOrWhiteSpace(FatalError);

    public static TerrariaRaceSeedFilterBatchResult Complete(
        IReadOnlyList<TerrariaRaceSeedFilterCandidate> acceptedCandidates, int evaluatedCount,
        string detail, int consecutiveCandidateFailures) =>
        new(acceptedCandidates, evaluatedCount, string.Empty, detail, consecutiveCandidateFailures);

    public static TerrariaRaceSeedFilterBatchResult Fatal(int evaluatedCount, string error, int consecutiveCandidateFailures = 0) =>
        new(Array.Empty<TerrariaRaceSeedFilterCandidate>(), evaluatedCount, error, error, consecutiveCandidateFailures);

    internal static TerrariaRaceSeedFilterBatchResult Classify(
        IReadOnlyList<string> seedTexts, IReadOnlyList<WorldSeedFilterPrediction> predictions,
        int initialConsecutiveCandidateFailures = 0)
    {
        if (seedTexts.Count != predictions.Count)
            throw new ArgumentException("Seed texts and filter evaluations must have equal lengths.");
        var batch = WorldSeedFilterFailurePolicy.Classify(predictions.Count, initialConsecutiveCandidateFailures,
            i => predictions[i], i => new TerrariaRaceSeedFilterCandidate(seedTexts[i], i, predictions[i].Detail));
        return batch.Available
            ? Complete(batch.Accepted, predictions.Count, batch.Diagnostic, batch.ConsecutiveCandidateFailures)
            : Fatal(predictions.Count, batch.Diagnostic, batch.ConsecutiveCandidateFailures);
    }
}
