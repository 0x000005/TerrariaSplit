namespace TerrariaSplit.Models;

public sealed record SplitStatusSnapshot(
    SplitDefinition Definition,
    TimeSpan? Time,
    bool IsSkipped,
    IReadOnlyList<string> CompletedFactKeys,
    IReadOnlyDictionary<string, TimeSpan>? FactCompletionTimes = null,
    bool IsManuallyCompleted = false)
{
    public bool IsCompleted => Time.HasValue;

    public bool TryGetConditionTime(SplitCondition leaf, out TimeSpan time)
    {
        string key = Definition.TimingKey(leaf);
        if (TryGetFactCompletionTime(key, out time)) return true;
        if (Time is not TimeSpan total || key != leaf.FactKey ||
            !CompletedFactKeys.Contains(key, StringComparer.OrdinalIgnoreCase)) return false;
        time = total;
        return true;
    }

    public bool TryGetEarliestFactTime(string factKey, out TimeSpan time)
    {
        if (TryGetFactCompletionTime(factKey, out time)) return true;
        if (FactCompletionTimes is not { Count: > 0 }) return false;
        bool found = false;
        foreach (var (key, value) in FactCompletionTimes)
        {
            if (key.Length <= factKey.Length || key[factKey.Length] != '\u001f' ||
                !key.StartsWith(factKey, StringComparison.OrdinalIgnoreCase)) continue;
            if (!found || value < time) time = value;
            found = true;
        }
        return found;
    }

    public bool TryGetFactCompletionTime(string factKey, out TimeSpan time)
    {
        time = TimeSpan.Zero;
        return !string.IsNullOrWhiteSpace(factKey) &&
            FactCompletionTimes is not null &&
            FactCompletionTimes.TryGetValue(factKey, out time);
    }

    public static SplitStatusSnapshot FromStatus(SplitStatus status)
    {
        return new SplitStatusSnapshot(
            status.Definition,
            status.Time,
            status.IsSkipped,
            status.CompletedFactKeys.ToArray(),
            new Dictionary<string, TimeSpan>(status.FactCompletionTimes, StringComparer.OrdinalIgnoreCase),
            status.IsManuallyCompleted);
    }

    public static SplitStatusSnapshot FromDefinition(SplitDefinition definition)
    {
        return new SplitStatusSnapshot(definition, null, IsSkipped: false, CompletedFactKeys: []);
    }
}
