namespace TerrariaSplit.Domain;

public sealed class SplitStatus
{
    private static readonly TimeSpan BiomeConfirmationDuration = TimeSpan.FromMilliseconds(20);

    public SplitStatus(SplitDefinition definition)
    {
        Definition = definition;
        conditions = definition.Condition.GetFactConditions()
            .Select(leaf => (leaf, definition.TimingKey(leaf))).ToArray();
    }

    public SplitDefinition Definition { get; }

    public TimeSpan? Time { get; private set; }

    public bool IsSkipped { get; private set; }

    public bool IsManuallyCompleted { get; private set; }

    public IReadOnlyList<string> CompletedFactKeys => completedFactKeys;

    public IReadOnlyDictionary<string, TimeSpan> FactCompletionTimes => factCompletionTimes;

    public bool IsCompleted => Time.HasValue;

    private readonly Dictionary<string, TimeSpan> factCompletionTimes = new(StringComparer.OrdinalIgnoreCase);
    private readonly (SplitCondition Leaf, string Key)[] conditions;
    private readonly Dictionary<string, TimeSpan> biomeCandidates = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> completedFactKeys = [];
    private readonly HashSet<string> completedFactKeySet = new(StringComparer.OrdinalIgnoreCase);
    private TimeSpan? biomeConditionBecameTrueAt;
    private string[]? pendingBiomeFactKeys;

    public void Reset()
    {
        Time = null;
        IsSkipped = false;
        IsManuallyCompleted = false;
        ClearCompletedFactKeys();
        factCompletionTimes.Clear();
        ResetBiomeConfirmation();
    }

    public void Skip()
    {
        Skip([]);
    }

    public void Skip(TerrariaGameFacts facts)
    {
        Skip(Definition.GetSatisfiedFactKeys(facts));
    }

    private void Skip(IReadOnlyList<string> completedFactKeys)
    {
        IsSkipped = true;
        IsManuallyCompleted = false;
        ReplaceCompletedFactKeys(completedFactKeys);
        factCompletionTimes.Clear();
        ResetBiomeConfirmation();
    }

    internal void ClampToElapsed(TimeSpan maximumTime)
    {
        foreach (var key in factCompletionTimes.Keys.ToArray())
            if (factCompletionTimes[key] > maximumTime) factCompletionTimes[key] = maximumTime;
        biomeCandidates.Clear();
        ResetBiomeConfirmation();
        if (Time > maximumTime) SetTime(maximumTime);
    }

    public void SetTime(TimeSpan? time)
    {
        if (time is null)
        {
            Reset();
            return;
        }

        // An edit must not turn a later observation into the cause of an earlier split.
        foreach (string key in factCompletionTimes.Keys.Where(key => factCompletionTimes[key] > time).ToArray())
            factCompletionTimes.Remove(key);
        ClearCompletedFactKeys();
        CompleteManually(time.Value);
    }

    public void CompleteManually(TimeSpan time)
    {
        Time = time < TimeSpan.Zero ? TimeSpan.Zero : time;
        IsSkipped = false;
        IsManuallyCompleted = true;
        MergeObservedFacts();
        ResetBiomeConfirmation();
    }

    public SplitStatusState CaptureState()
    {
        return new SplitStatusState(
            Time,
            IsSkipped,
            IsManuallyCompleted,
            CompletedFactKeys.ToArray(),
            new Dictionary<string, TimeSpan>(factCompletionTimes, StringComparer.OrdinalIgnoreCase));
    }

    public SplitStatus CreateRenderCopy()
    {
        var copy = new SplitStatus(Definition);
        copy.ApplyState(CaptureState());
        return copy;
    }

    public void ApplyState(SplitStatusState state)
    {
        Time = state.Time;
        IsSkipped = state.Time.HasValue ? false : state.IsSkipped;
        IsManuallyCompleted = state.Time.HasValue && state.IsManuallyCompleted;
        ReplaceCompletedFactKeys(state.CompletedFactKeys);
        factCompletionTimes.Clear();
        foreach ((string factKey, TimeSpan time) in state.FactCompletionTimes ?? new Dictionary<string, TimeSpan>())
        {
            if (!string.IsNullOrWhiteSpace(factKey))
            {
                factCompletionTimes[factKey] = time;
            }
        }

        ResetBiomeConfirmation();
    }

    public void AddSatisfiedFactKeys(TerrariaGameFacts facts, TimeSpan elapsed)
    {
        if (IsManuallyCompleted || (!IsCompleted && !(IsSkipped && CompletedFactKeys.Count > 0)))
        {
            return;
        }

        if (TrackSatisfiedFactTimes(facts, elapsed)) MergeObservedFacts();
    }

    public SplitRecord? TryComplete(TerrariaGameFacts facts, TimeSpan elapsed, int index)
    {
        if (IsSkipped || IsCompleted)
        {
            return null;
        }

        TrackSatisfiedFactTimes(facts, elapsed);
        if (!Definition.IsComplete(facts))
        {
            ResetBiomeConfirmation();
            return null;
        }

        IReadOnlyList<string> matchedFactKeys = Definition.GetMatchedFactKeys(facts);
        string[] matchedBiomeFactKeys = matchedFactKeys
            .Where(IsBiomeFactKey)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static key => key, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        TimeSpan completionTime = elapsed;
        if (matchedBiomeFactKeys.Length > 0)
        {
            if (!BiomeEvidenceMatches(matchedBiomeFactKeys) ||
                biomeConditionBecameTrueAt is not TimeSpan firstMatchedAt ||
                elapsed < firstMatchedAt)
            {
                biomeConditionBecameTrueAt = elapsed;
                pendingBiomeFactKeys = matchedBiomeFactKeys;
                return null;
            }

            if (elapsed - firstMatchedAt < BiomeConfirmationDuration)
            {
                return null;
            }

            completionTime = firstMatchedAt;
        }

        Time = completionTime;
        IsManuallyCompleted = false;
        MergeObservedFacts();
        MergeCompletedFactKeys(matchedFactKeys);
        ResetBiomeConfirmation();
        return new SplitRecord(index, Definition.Id, completionTime);
    }

    private bool BiomeEvidenceMatches(IReadOnlyList<string> matchedBiomeFactKeys)
    {
        return pendingBiomeFactKeys is not null &&
            pendingBiomeFactKeys.SequenceEqual(matchedBiomeFactKeys, StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsBiomeFactKey(string factKey)
    {
        return factKey.StartsWith("biome:", StringComparison.OrdinalIgnoreCase) &&
            factKey.EndsWith(":active", StringComparison.OrdinalIgnoreCase);
    }

    private void ResetBiomeConfirmation()
    {
        biomeConditionBecameTrueAt = null;
        pendingBiomeFactKeys = null;
    }

    private void MergeObservedFacts() => MergeCompletedFactKeys(conditions
        .Where(item => factCompletionTimes.ContainsKey(item.Key)).Select(item => item.Leaf.FactKey));

    private bool TrackSatisfiedFactTimes(TerrariaGameFacts facts, TimeSpan elapsed)
    {
        bool added = false;
        foreach (var (leaf, key) in conditions)
        {
            if (factCompletionTimes.ContainsKey(key)) continue;
            if (leaf.Evaluate(facts) != SplitConditionResult.True)
            {
                biomeCandidates.Remove(key);
                continue;
            }
            TimeSpan first = elapsed;
            if (IsBiomeFactKey(leaf.FactKey))
            {
                if (!biomeCandidates.TryGetValue(key, out first) || elapsed < first)
                {
                    biomeCandidates[key] = elapsed;
                    continue;
                }
                if (elapsed - first < BiomeConfirmationDuration) continue;
                biomeCandidates.Remove(key);
            }
            factCompletionTimes.Add(key, first);
            added = true;
        }
        return added;
    }

    private void MergeCompletedFactKeys(IEnumerable<string> factKeys)
    {
        foreach (string key in factKeys)
        {
            if (string.IsNullOrWhiteSpace(key) || !completedFactKeySet.Add(key))
            {
                continue;
            }

            completedFactKeys.Add(key);
        }
    }

    private void ReplaceCompletedFactKeys(IEnumerable<string>? factKeys)
    {
        if (factKeys is null)
        {
            ClearCompletedFactKeys();
            return;
        }

        var normalizedKeys = new List<string>();
        var normalizedKeySet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string key in factKeys)
        {
            if (!string.IsNullOrWhiteSpace(key) && normalizedKeySet.Add(key))
            {
                normalizedKeys.Add(key);
            }
        }

        completedFactKeys.Clear();
        completedFactKeys.AddRange(normalizedKeys);
        completedFactKeySet.Clear();
        completedFactKeySet.UnionWith(normalizedKeySet);
    }

    private void ClearCompletedFactKeys()
    {
        completedFactKeys.Clear();
        completedFactKeySet.Clear();
        biomeCandidates.Clear();
    }
}

public readonly record struct SplitStatusState(
    TimeSpan? Time,
    bool IsSkipped,
    bool IsManuallyCompleted,
    IReadOnlyList<string>? CompletedFactKeys,
    IReadOnlyDictionary<string, TimeSpan>? FactCompletionTimes = null);
