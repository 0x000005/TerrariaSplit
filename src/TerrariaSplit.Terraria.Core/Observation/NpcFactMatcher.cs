namespace TerrariaSplit.Terraria.Memory;

internal sealed class NpcFactMatcher
{
    private HashSet<int>? lastPresentNpcIds;
    private bool lastReadsAll;
    private bool lastComplete;
    private int[]? lastNpcIds;
    private TerrariaGameFacts? lastFacts;

    public TerrariaGameFacts Match(IReadOnlySet<int> presentNpcIds, TerrariaFactReadPlan readPlan, bool complete = true)
    {
        int[] selectedNpcIds = readPlan.SelectedNpcIds;
        if (lastPresentNpcIds is not null &&
            lastFacts is not null &&
            lastComplete == complete &&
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
            bool present = presentNpcIds.Contains(npcId);
            if (present || complete) builder.SetBoolean(SplitCatalog.CreateNpcPresentFactKey(npcId), present);
        }

        TerrariaGameFacts facts = builder.Build();
        lastPresentNpcIds = new HashSet<int>(presentNpcIds);
        lastReadsAll = readPlan.ReadsAll;
        lastComplete = complete;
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
