namespace TerrariaSplit.Terraria.Memory;

/// <summary>Publish decreases immediately, but confirm a rise twice within the same selection.</summary>
internal sealed class ItemFactStabilizer
{
    private Dictionary<int, int>? lastCounts;
    private Dictionary<int, int>? lastRawCounts;
    private bool lastReadsAll;
    private int[]? lastItemIds;
    private TerrariaGameFacts? lastFacts;

    public TerrariaGameFacts Publish(IReadOnlyDictionary<int, int> counts, TerrariaFactReadPlan readPlan)
    {
        int[] selectedItemIds = readPlan.SelectedItemIds;
        bool sameSelection = SelectionEquals(readPlan, selectedItemIds);
        Dictionary<int, int> publishedCounts = StabilizeCounts(counts, sameSelection);
        if (lastCounts is not null &&
            lastFacts is not null &&
            sameSelection &&
            CountsEqual(lastCounts, publishedCounts))
        {
            lastRawCounts = new Dictionary<int, int>(counts);
            return lastFacts;
        }

        TerrariaGameFacts.Builder builder = TerrariaGameFacts.CreateBuilder();
        IEnumerable<int> itemIds = readPlan.ReadsAll
            ? Enumerable.Range(1, SplitCatalog.MaxItemId).Where(SplitFactKeys.IsSupportedItemId)
            : selectedItemIds;
        foreach (int itemId in itemIds)
        {
            publishedCounts.TryGetValue(itemId, out int count);
            builder.SetInteger(SplitCatalog.CreateItemFactKey(itemId), count);
            if (!readPlan.ReadsAll)
            {
                builder.SetInteger(SplitCatalog.CreateItemEverOwnedFactKey(itemId), count);
            }
        }

        TerrariaGameFacts facts = builder.Build();
        lastCounts = publishedCounts;
        lastRawCounts = new Dictionary<int, int>(counts);
        lastReadsAll = readPlan.ReadsAll;
        lastItemIds = selectedItemIds;
        lastFacts = facts;
        return facts;
    }

    private Dictionary<int, int> StabilizeCounts(IReadOnlyDictionary<int, int> rawCounts, bool sameSelection)
    {
        if (!sameSelection || lastCounts is null || lastRawCounts is null)
        {
            return new Dictionary<int, int>(rawCounts);
        }

        Dictionary<int, int> publishedCounts = new();
        HashSet<int> itemIds = new(rawCounts.Keys);
        itemIds.UnionWith(lastCounts.Keys);

        foreach (int itemId in itemIds)
        {
            rawCounts.TryGetValue(itemId, out int rawCount);
            lastCounts.TryGetValue(itemId, out int lastPublishedCount);
            lastRawCounts.TryGetValue(itemId, out int lastRawCount);

            int publishedCount = rawCount;
            if (rawCount > lastPublishedCount && rawCount != lastRawCount)
            {
                publishedCount = lastPublishedCount;
            }

            if (publishedCount > 0)
            {
                publishedCounts[itemId] = publishedCount;
            }
        }

        return publishedCounts;
    }

    private bool SelectionEquals(TerrariaFactReadPlan readPlan, IReadOnlyList<int> selectedItemIds)
    {
        if (lastReadsAll != readPlan.ReadsAll)
        {
            return false;
        }

        return readPlan.ReadsAll ||
            (lastItemIds is not null && lastItemIds.SequenceEqual(selectedItemIds));
    }

    private static bool CountsEqual(
        IReadOnlyDictionary<int, int> left,
        IReadOnlyDictionary<int, int> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        foreach ((int itemId, int count) in left)
        {
            if (!right.TryGetValue(itemId, out int otherCount) || otherCount != count)
            {
                return false;
            }
        }

        return true;
    }
}
