namespace TerrariaSplit.Terraria.Memory;

internal sealed class BiomeFactMatcher
{
    private Dictionary<string, byte?>? lastZoneValues;
    private bool lastReadsAll;
    private string[]? lastBiomeIds;
    private TerrariaGameFacts? lastFacts;

    public TerrariaGameFacts Match(IReadOnlyDictionary<string, byte?> zoneValues, TerrariaFactReadPlan readPlan)
    {
        string[] selectedBiomeIds = readPlan.SelectedBiomeIds;
        if (lastZoneValues is not null &&
            lastFacts is not null &&
            SelectionEquals(readPlan, selectedBiomeIds) &&
            ZoneValuesEqual(lastZoneValues, zoneValues))
        {
            return lastFacts;
        }

        TerrariaGameFacts.Builder builder = TerrariaGameFacts.CreateBuilder();
        foreach (TerrariaBiomeDefinition biome in readPlan.Biomes)
        {
            bool? value = TryEvaluateBiomeRule(zoneValues, biome.Rule);
            builder.SetBoolean(SplitCatalog.CreateBiomeActiveFactKey(biome.Id), value);
        }

        TerrariaGameFacts facts = builder.Build();
        lastZoneValues = new Dictionary<string, byte?>(zoneValues, StringComparer.OrdinalIgnoreCase);
        lastReadsAll = readPlan.ReadsAll;
        lastBiomeIds = selectedBiomeIds;
        lastFacts = facts;
        return facts;
    }

    private static bool? TryEvaluateBiomeRule(
        IReadOnlyDictionary<string, byte?> zoneValues,
        TerrariaBiomeRule rule)
    {
        bool hasUnknown = false;
        foreach (TerrariaBiomeZoneBit required in rule.Required)
        {
            bool? value = TryReadZoneBit(zoneValues, required);
            if (value == false)
            {
                return false;
            }

            hasUnknown |= value is null;
        }

        foreach (TerrariaBiomeZoneBit excluded in rule.Excluded)
        {
            bool? value = TryReadZoneBit(zoneValues, excluded);
            if (value == true)
            {
                return false;
            }

            hasUnknown |= value is null;
        }

        if (rule.AnyOf.Count > 0)
        {
            bool anyMatched = false;
            bool anyUnknown = false;
            foreach (TerrariaBiomeZoneBit anyOf in rule.AnyOf)
            {
                bool? value = TryReadZoneBit(zoneValues, anyOf);
                anyMatched |= value == true;
                anyUnknown |= value is null;
            }

            if (!anyMatched)
            {
                return anyUnknown ? null : false;
            }
        }

        return hasUnknown ? null : true;
    }

    private static bool? TryReadZoneBit(
        IReadOnlyDictionary<string, byte?> zoneValues,
        TerrariaBiomeZoneBit zoneBit)
    {
        if (!zoneValues.TryGetValue(zoneBit.ZoneFieldName, out byte? zoneValue) ||
            !zoneValue.HasValue ||
            zoneBit.BitIndex is < 0 or > 7)
        {
            return null;
        }

        return (zoneValue.Value & (1 << zoneBit.BitIndex)) != 0;
    }

    private static bool ZoneValuesEqual(
        IReadOnlyDictionary<string, byte?> left,
        IReadOnlyDictionary<string, byte?> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        foreach ((string key, byte? value) in left)
        {
            if (!right.TryGetValue(key, out byte? otherValue) || otherValue != value)
            {
                return false;
            }
        }

        return true;
    }

    private bool SelectionEquals(TerrariaFactReadPlan readPlan, IReadOnlyList<string> selectedBiomeIds)
    {
        if (lastReadsAll != readPlan.ReadsAll)
        {
            return false;
        }

        return readPlan.ReadsAll ||
            (lastBiomeIds is not null && lastBiomeIds.SequenceEqual(selectedBiomeIds, StringComparer.OrdinalIgnoreCase));
    }
}
