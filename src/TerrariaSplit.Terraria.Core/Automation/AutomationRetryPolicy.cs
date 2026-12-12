namespace TerrariaSplit.Terraria.Automation;

internal static class AutomationRetryPolicy
{
    public const int MaxAttempts = 3;
    public static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(50);
    public static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(10);
    public static readonly TimeSpan StepTimeout = TimeSpan.FromMilliseconds(1000);
    public static readonly TimeSpan ListTimeout = TimeSpan.FromMilliseconds(2000);
    public static readonly TimeSpan GenerationTimeout = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan GenerationPollInterval = TimeSpan.FromMilliseconds(100);
}
