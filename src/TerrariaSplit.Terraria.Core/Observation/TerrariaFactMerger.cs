namespace TerrariaSplit.Terraria.Memory;

internal sealed class TerrariaFactMerger
{
    private TerrariaGameFacts? lastBossFacts;
    private TerrariaGameFacts? lastItemFacts;
    private TerrariaGameFacts? lastNpcFacts;
    private TerrariaGameFacts? lastBiomeFacts;
    private TerrariaGameFacts? lastFacts;

    public TerrariaGameFacts Merge(
        TerrariaGameFacts boss,
        TerrariaGameFacts item,
        TerrariaGameFacts npc,
        TerrariaGameFacts biome)
    {
        if (lastFacts is not null &&
            ReferenceEquals(boss, lastBossFacts) &&
            ReferenceEquals(item, lastItemFacts) &&
            ReferenceEquals(npc, lastNpcFacts) &&
            ReferenceEquals(biome, lastBiomeFacts))
        {
            return lastFacts;
        }

        TerrariaGameFacts.Builder builder = TerrariaGameFacts.CreateBuilder();
        builder.Merge(boss);
        builder.Merge(item);
        builder.Merge(npc);
        builder.Merge(biome);
        TerrariaGameFacts facts = builder.Build();

        lastBossFacts = boss;
        lastItemFacts = item;
        lastNpcFacts = npc;
        lastBiomeFacts = biome;
        lastFacts = facts;
        return facts;
    }
}
