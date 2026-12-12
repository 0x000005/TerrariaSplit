using System.Globalization;

namespace TerrariaSplit.UI.Settings;

/// <summary>One editable filter row. An unchecked slider remembers its level without making it a requirement.</summary>
internal sealed class SeedFilterRow(string id, string label, bool selected,
    Action<AutoCreateWorldSettings, SeedFilterRow> write)
{
    public string Id { get; } = id;
    public string Label { get; } = label;
    public bool Selected { get; set; } = selected;
    public IReadOnlyList<string> Levels { get; private init; } = [];
    public int LevelIndex { get; set; }
    public IReadOnlyList<(int Bit, string Label)> Options { get; private init; } = [];
    public int Mask { get; private set; }
    private Func<AutoCreateWorldSettings, bool>? Requires { get; init; }

    public bool Available(AutoCreateWorldSettings settings) => settings.EnableSeedFiltering &&
        AutoCreateAdvancedFilterEligibility.IsEligible(settings) && (Requires?.Invoke(settings) ?? true);

    public void SetOption(int bit, bool enabled) => Mask = enabled ? Mask | bit : Mask & ~bit;
    public void ApplyTo(AutoCreateWorldSettings settings) => write(settings, this);

    public static IReadOnlyList<SeedFilterRow> Create(AutoCreateWorldSettings source)
    {
        var levels = source.FilterLevels;
        var rows = new List<SeedFilterRow>();
        rows.Add(new("Pyramid", "Pyramid", source.EnablePyramidFilter, (settings, row) =>
        {
            settings.EnablePyramidFilter = row.Selected;
            settings.PyramidFilterItemMask = row.Mask;
        })
        {
            Mask = source.PyramidFilterItemMask,
            Options = AutoCreatePyramidFilterItem.All.Select(item => (AutoCreatePyramidFilterItem.Mask(item), item)).ToArray()
        });
        AddLevel("PyramidDepth", "Pyramid depth", AutoCreatePyramidFilterDepth.All.Skip(1),
            source.PyramidMaximumDepth, levels.PyramidDepth, 0, AutoCreatePyramidFilterDepth.Label,
            (s, value) => s.PyramidMaximumDepth = value, (s, value) => s.PyramidDepth = value, s => s.EnablePyramidFilter);
        AddLevel("PyramidCoins", "Pyramid gold coin piles", AutoCreatePyramidCoinPileMinimum.All.Skip(1),
            source.PyramidFilterCoinPileMinimum, levels.PyramidCoins, 0, NumberLabel(AutoCreatePyramidCoinPileMinimum.All),
            (s, value) => s.PyramidFilterCoinPileMinimum = value, (s, value) => s.PyramidCoins = value, s => s.EnablePyramidFilter);
        AddLevel("JungleDepth", "Jungle main route", AutoCreateJungleRouteDepth.All,
            source.JungleRouteDepth, levels.JungleDepth, AutoCreateJungleRouteDepth.None, value => value,
            (s, value) => s.JungleRouteDepth = value, (s, value) => s.JungleDepth = value);
        AddLevel("HookGems", "Hellevator gems", AutoCreateHookGem.Ranks.Skip(1),
            AutoCreateHookGem.MinimumRank(source.HookGemMask), levels.HookGemRank, 0, AutoCreateHookGem.Label,
            (s, value) => s.HookGemMask = AutoCreateHookGem.AtOrAbove(value), (s, value) => s.HookGemRank = value);

        string[] distances = AutoCreateCrimsonDistance.All.Reverse().ToArray();
        rows.Add(new("Crimson", "Dungeon-side Crimson", source.RequireCrimsonBetweenDungeonAndSpawn, (s, row) =>
        {
            s.RequireCrimsonBetweenDungeonAndSpawn = row.Selected;
            s.CrimsonDistance = distances[row.LevelIndex];
        })
        {
            Levels = distances,
            LevelIndex = Math.Max(0, Array.IndexOf(distances, source.CrimsonDistance)),
            Requires = s => AutoCreateAdvancedFilterEligibility.IsCrimsonEligible(s.WorldEvil)
        });
        AddLevel("SpawnTrees", "Spawn trees", AutoCreateSpawnTree.Minimums.Skip(1),
            source.TreeScoreMinimum, levels.TreeScore, 0, AutoCreateSpawnTree.Label,
            (s, value) => s.TreeScoreMinimum = value, (s, value) => s.TreeScore = value);
        rows.Add(new("DungeonType", "Dungeon type", source.DungeonEntranceMask != 0,
            (s, row) => s.DungeonEntranceMask = row.Selected ? row.Mask : 0)
        {
            Mask = source.DungeonEntranceMask == 0 ? AutoCreateDungeonEntrance.AllMask : source.DungeonEntranceMask,
            Options = AutoCreateDungeonEntrance.Bits.Select(bit => (bit, AutoCreateDungeonEntrance.Label(bit))).ToArray()
        });

        AddLevel("LifeCrystals", "Life Crystal", AutoCreateResourceMinimum.LifeCrystals.Skip(1),
            source.ResourceFilterLifeCrystalMinimum, levels.LifeCrystals, 0, NumberLabel(AutoCreateResourceMinimum.LifeCrystals),
            (s, value) => s.ResourceFilterLifeCrystalMinimum = value, (s, value) => s.LifeCrystals = value);
        AddLevel("SpelunkerPotions", "Spelunker Potion", AutoCreateResourceMinimum.Potions.Skip(1),
            source.ResourceFilterSpelunkerPotionMinimum, levels.Spelunker, 0, NumberLabel(AutoCreateResourceMinimum.Potions),
            (s, value) => s.ResourceFilterSpelunkerPotionMinimum = value, (s, value) => s.Spelunker = value);
        AddLevel("FeatherfallPotions", "Featherfall Potion", AutoCreateResourceMinimum.Potions.Skip(1),
            source.ResourceFilterFeatherfallPotionMinimum, levels.Featherfall, 0, NumberLabel(AutoCreateResourceMinimum.Potions),
            (s, value) => s.ResourceFilterFeatherfallPotionMinimum = value, (s, value) => s.Featherfall = value);
        foreach (string item in AutoCreateResourceFilterItem.All)
        {
            int bit = AutoCreateResourceFilterItem.Mask(item);
            rows.Add(new("ResourceItem" + bit, item, (source.ResourceFilterItemMask & bit) != 0, (s, row) =>
                s.ResourceFilterItemMask = row.Selected ? s.ResourceFilterItemMask | bit : s.ResourceFilterItemMask & ~bit));
        }

        AddLevel("Starfury", "Starfury", AutoCreateItemDistance.Starfury.Skip(1).Reverse(),
            source.StarfuryMaximumDistance, levels.Starfury, 0, AutoCreateItemDistance.StarfuryLabel,
            (s, value) => s.StarfuryMaximumDistance = value, (s, value) => s.Starfury = value);
        AddLevel("FinchStaff", "Finch Staff", AutoCreateItemDistance.FinchStaff.Skip(1).Reverse(),
            source.FinchStaffMaximumDistance, levels.FinchStaff, 0, AutoCreateItemDistance.FinchStaffLabel,
            (s, value) => s.FinchStaffMaximumDistance = value, (s, value) => s.FinchStaff = value);
        return rows;

        void AddLevel<T>(string key, string title, IEnumerable<T> choices, T current, T remembered, T off,
            Func<T, string> display, Action<AutoCreateWorldSettings, T> set, Action<SeedFilterLevels, T> remember,
            Func<AutoCreateWorldSettings, bool>? requires = null) where T : notnull
        {
            var values = choices.ToArray();
            bool enabled = !EqualityComparer<T>.Default.Equals(current, off);
            rows.Add(new(key, title, enabled, (settings, row) =>
            {
                var level = values[row.LevelIndex];
                remember(settings.FilterLevels, level);
                set(settings, row.Selected ? level : off);
            })
            {
                Levels = values.Select(display).ToArray(),
                LevelIndex = Math.Max(0, Array.IndexOf(values, enabled ? current : remembered)),
                Requires = requires
            });
        }

        static Func<int, string> NumberLabel(int[] choices) =>
            value => value.ToString(CultureInfo.InvariantCulture) + (value == choices[^1] ? "+" : string.Empty);
    }
}
