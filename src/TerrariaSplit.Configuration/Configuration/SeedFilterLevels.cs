namespace TerrariaSplit.Configuration;

// These are UI preferences, not active filter requirements. The latter keep
// their existing zero/None semantics for world generation and room settings.
public sealed record SeedFilterLevels
{
    public int PyramidDepth { get; set; } = 30;
    public int PyramidCoins { get; set; } = 1;
    public string JungleDepth { get; set; } = AutoCreateJungleRouteDepth.Medium;
    public int HookGemRank { get; set; } = 1;
    public int TreeScore { get; set; } = 100;
    public int LifeCrystals { get; set; } = 1;
    public int Spelunker { get; set; } = 1;
    public int Featherfall { get; set; } = 1;
    public int Starfury { get; set; } = 300;
    public int FinchStaff { get; set; } = 800;

    internal void Normalize()
    {
        static int Level(int value, int[] choices) => value > 0 && choices.Contains(value) ? value : choices[1];
        PyramidDepth = Level(AutoCreatePyramidFilterDepth.Normalize(PyramidDepth), AutoCreatePyramidFilterDepth.All);
        PyramidCoins = Level(PyramidCoins, AutoCreatePyramidCoinPileMinimum.All);
        JungleDepth = AutoCreateJungleRouteDepth.Normalize(JungleDepth);
        if (JungleDepth == AutoCreateJungleRouteDepth.None) JungleDepth = AutoCreateJungleRouteDepth.Medium;
        HookGemRank = Level(HookGemRank, AutoCreateHookGem.Ranks);
        TreeScore = Level(TreeScore, AutoCreateSpawnTree.Minimums);
        LifeCrystals = Level(LifeCrystals, AutoCreateResourceMinimum.LifeCrystals);
        Spelunker = Level(Spelunker, AutoCreateResourceMinimum.Potions);
        Featherfall = Level(Featherfall, AutoCreateResourceMinimum.Potions);
        if (AutoCreateItemDistance.NormalizeStarfury(Starfury) == 0) Starfury = AutoCreateItemDistance.Starfury[^1];
        if (AutoCreateItemDistance.NormalizeFinchStaff(FinchStaff) == 0) FinchStaff = AutoCreateItemDistance.FinchStaff[^1];
    }
}
