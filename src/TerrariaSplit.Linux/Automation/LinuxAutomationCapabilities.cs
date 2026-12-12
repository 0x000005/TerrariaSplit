using TerrariaSplit.Configuration;

namespace TerrariaSplit.Linux.Automation;

public interface ILinuxWorldSeedFilter
{
    Task<LinuxSeedFilterResult> EvaluateAsync(
        AutoCreateWorldSettings settings,
        TerrariaWorldSeedMetadata metadata,
        string serverVersion,
        CancellationToken cancellationToken);
}

public readonly record struct LinuxSeedFilterResult(bool Available, bool Accepted, string Diagnostic, bool CandidateFailure = false);

public readonly record struct LinuxWorldSeedCandidate(AutoCreateWorldSettings Settings, TerrariaWorldSeedMetadata Metadata);

public interface ILinuxWorldSeedBatchFilter : ILinuxWorldSeedFilter
{
    Task<IReadOnlyList<LinuxSeedFilterResult>> EvaluateBatchAsync(
        IReadOnlyList<LinuxWorldSeedCandidate> candidates,
        string serverVersion,
        CancellationToken cancellationToken);
}

public readonly record struct LinuxWorldGenerationResult(
    bool Succeeded,
    bool Rejected,
    string WorldPath,
    TerrariaWorldSeedMetadata Metadata,
    string Diagnostic)
{
    public static LinuxWorldGenerationResult Failure(string diagnostic) =>
        new(false, false, string.Empty, default, diagnostic);
}
