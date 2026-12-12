using System.Diagnostics;

namespace TerrariaSplit.Terraria.Automation;

internal sealed class TerrariaVisibleSeedReader(
    IProcessMemoryReader memory,
    TerrariaWorldCreationSeedMemoryLayout layout,
    Func<TimeSpan, CancellationToken, Task> delayAsync) : IVisibleSeedReader
{
    private readonly TerrariaWorldCreationSeedReader seedReader = new();
    private static readonly TimeSpan SeedReadTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SeedReadRetryDelay = TimeSpan.FromMilliseconds(25);

    public string? ReadCurrentSeed()
    {
        TerrariaWorldCreationSeedSnapshot snapshot = seedReader.Read(memory, layout);
        return snapshot.Status == TerrariaWorldCreationSeedStatus.Seed &&
            !string.IsNullOrWhiteSpace(snapshot.SeedText)
            ? snapshot.SeedText
            : null;
    }

    public async Task<VisibleSeedReadResult> WaitForSeedAfterRandomizeAsync(
        string? previousSeedText,
        CancellationToken cancellationToken)
    {
        Stopwatch timeout = Stopwatch.StartNew();
        TerrariaWorldCreationSeedStatus lastStatus = TerrariaWorldCreationSeedStatus.Unknown;
        int readAttempts = 0;
        string lastSeedText = string.Empty;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            readAttempts++;
            TerrariaWorldCreationSeedSnapshot snapshot = seedReader.Read(memory, layout);
            lastStatus = snapshot.Status;
            if (snapshot.Status == TerrariaWorldCreationSeedStatus.Seed &&
                !string.IsNullOrWhiteSpace(snapshot.SeedText))
            {
                lastSeedText = snapshot.SeedText;
                if (previousSeedText is null ||
                    !string.Equals(snapshot.SeedText, previousSeedText, StringComparison.Ordinal))
                {
                    return VisibleSeedReadResult.FromSeed(snapshot.SeedText, readAttempts);
                }
            }

            TimeSpan remaining = SeedReadTimeout - timeout.Elapsed;
            if (remaining <= TimeSpan.Zero)
            {
                return VisibleSeedReadResult.Failed(lastStatus, readAttempts, lastSeedText);
            }

            TimeSpan delay = remaining < SeedReadRetryDelay ? remaining : SeedReadRetryDelay;
            await delayAsync(delay, cancellationToken);
        }
    }
}
