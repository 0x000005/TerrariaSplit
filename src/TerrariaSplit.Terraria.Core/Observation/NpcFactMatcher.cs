namespace TerrariaSplit.Terraria.Memory;

internal sealed class NpcFactMatcher
{
    private HashSet<int>? lastPresentNpcIds;
    private bool lastReadsAll;
    private int[]? lastNpcIds;
    private TerrariaGameFacts? lastFacts;

    public TerrariaGameFacts Match(IReadOnlySet<int> presentNpcIds, TerrariaFactReadPlan readPlan)
    {
        int[] selectedNpcIds = readPlan.SelectedNpcIds;
        if (lastPresentNpcIds is not null &&
            lastFacts is not null &&
            SelectionEquals(readPlan, selectedNpcIds) &&
            lastPresentNpcIds.SetEquals(presentNpcIds))
        {
            return lastFacts;
        }

        TerrariaGameFacts.Builder builder = TerrariaGameFacts.CreateBuilder();
        IEnumerable<int> npcIds = readPlan.ReadsAll
            ? TerrariaNpcCatalog.Items.Select(npc => npc.Id)
            : selectedNpcIds;
        foreach (int npcId in npcIds)
        {
            builder.SetBoolean(SplitCatalog.CreateNpcPresentFactKey(npcId), presentNpcIds.Contains(npcId));
        }

        TerrariaGameFacts facts = builder.Build();
        lastPresentNpcIds = new HashSet<int>(presentNpcIds);
        lastReadsAll = readPlan.ReadsAll;
        lastNpcIds = selectedNpcIds;
        lastFacts = facts;
        return facts;
    }

    private bool SelectionEquals(TerrariaFactReadPlan readPlan, IReadOnlyList<int> selectedNpcIds)
    {
        if (lastReadsAll != readPlan.ReadsAll)
        {
            return false;
        }

        return readPlan.ReadsAll ||
            (lastNpcIds is not null && lastNpcIds.SequenceEqual(selectedNpcIds));
    }
}
