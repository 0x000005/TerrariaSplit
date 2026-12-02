namespace TerrariaSplit.Configuration;

public static class SplitCompletionAnimationHorizontalPositions
{
    public const string MainTimer = "MainTimer";
    public const string SplitTimer = "SplitTimer";

    public static string Normalize(string? position) =>
        string.Equals(position, SplitTimer, StringComparison.OrdinalIgnoreCase) ? SplitTimer : MainTimer;
}
