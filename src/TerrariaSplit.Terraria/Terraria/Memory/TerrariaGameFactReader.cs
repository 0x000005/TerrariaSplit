namespace TerrariaSplit.Terraria.Memory;

internal sealed class TerrariaGameFactReader
{
    private readonly BossFactProvider bossFacts = new();
    private readonly ItemFactProvider itemFacts = new();
    private readonly NpcFactProvider npcFacts = new();
    private readonly BiomeFactProvider biomeFacts = new();
    private readonly TerrariaFactMerger merger = new();

    public TerrariaGameFacts Read(IProcessMemoryReader memory, TerrariaMemoryContext context)
    {
        return Read(memory, context, TerrariaFactReadPlan.ReadAll);
    }

    public TerrariaGameFacts Read(
        IProcessMemoryReader memory,
        TerrariaMemoryContext context,
        TerrariaFactReadPlan readPlan)
    {
        return merger.Merge(
            bossFacts.Read(memory, context, readPlan),
            itemFacts.Read(memory, context, readPlan),
            npcFacts.Read(memory, context, readPlan),
            biomeFacts.Read(memory, context, readPlan));
    }
}
