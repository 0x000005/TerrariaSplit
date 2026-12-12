namespace TerrariaSplit.UI.Settings;

internal sealed class SplitRouteDraft(List<SplitRouteEntry>? entries = null)
{
    public List<SplitRouteEntry> Entries { get; } = entries ?? [];

    public void LoadFrom(RouteSettings route)
    {
        Entries.Clear();
        Entries.AddRange(route.SplitRoute.Select(CloneEntry));
        if (Entries.Count == 0 && string.IsNullOrWhiteSpace(route.ActiveRouteName))
        {
            Entries.AddRange(SplitCatalog.CreateDefaultRoute().Select(CloneEntry));
        }
    }

    public List<SplitRouteEntry> CreateSnapshot()
    {
        return Entries.Select(CloneEntry).ToList();
    }

    public void EnsureEntryIds()
    {
        HashSet<string> seenIds = new(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < Entries.Count; i++)
        {
            SplitRouteEntry entry = Entries[i];
            string baseId = string.IsNullOrWhiteSpace(entry.Id)
                ? SplitSettingsRouteIdFactory.CreateSplitId(entry, i + 1)
                : entry.Id.Trim();
            entry.Id = SplitSettingsRouteIdFactory.CreateUniqueSplitId(baseId, seenIds, i + 1);
        }
    }

    public string CreateUniqueSplitId(string preferredId)
    {
        HashSet<string> seenIds = Entries
            .Select(entry => entry.Id.Trim())
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return SplitSettingsRouteIdFactory.CreateUniqueSplitId(preferredId, seenIds, Entries.Count + 1);
    }

    public void NormalizeAttachedRouteFlags()
    {
        bool hasFollowingEnabledAnchor = false;
        for (int i = Entries.Count - 1; i >= 0; i--)
        {
            SplitRouteEntry entry = Entries[i];
            if (!entry.Enabled)
            {
                continue;
            }

            if (entry.IsAttached && !hasFollowingEnabledAnchor)
            {
                entry.IsAttached = false;
            }

            if (!entry.IsAttached)
            {
                hasFollowingEnabledAnchor = true;
            }
        }
    }

    public bool CanEntryAttachToFollowingAnchor(int index, bool? enabled = null)
    {
        if (index < 0 || index >= Entries.Count || !(enabled ?? Entries[index].Enabled))
        {
            return false;
        }

        for (int i = index + 1; i < Entries.Count; i++)
        {
            if (Entries[i].Enabled)
            {
                return true;
            }
        }

        return false;
    }

    public SplitRouteEntry AddEntry(string displayName, SplitTargetDefinition? target = null)
    {
        var condition = SplitCondition.AtLeast(target is null ? [] : [CreateFactCondition(target)], 1);
        var entry = new SplitRouteEntry
        {
            Id = CreateUniqueSplitId(target is null ? string.Empty : SplitSettingsRouteIdFactory.CreateSplitId(target)),
            DisplayName = displayName,
            Condition = condition,
            IconTargetIds = SplitCatalog.InferTargetIds(condition).ToList()
        };
        Entries.Add(entry);
        NormalizeAttachedRouteFlags();
        return entry;
    }

    public static SplitCondition CreateFactCondition(SplitTargetDefinition target)
    {
        if (target.Kind == SplitTargetKind.Npc && SplitCatalog.TryParseNpcTargetId(target.Id, out int npcId))
            return SplitCatalog.CreateNpcPresentCondition(npcId);
        if (target.Kind == SplitTargetKind.Biome && SplitCatalog.TryParseBiomeTargetId(target.Id, out string? biomeId))
            return SplitCatalog.CreateBiomeActiveCondition(biomeId);
        if (target.Kind == SplitTargetKind.Item)
            return SplitCatalog.TryParseItemTargetId(target.Id, out int itemId)
                ? SplitCatalog.CreateItemEverOwnedCondition(itemId, 1)
                : SplitCondition.Fact(target.FactKey, SplitFactComparison.AtLeast, 1);
        return SplitCondition.Fact(target.FactKey);
    }

    public int MoveEntry(int sourceIndex, int insertionIndex)
    {
        int destination = Move(Entries, sourceIndex, insertionIndex);
        if (destination >= 0) NormalizeAttachedRouteFlags();
        return destination;
    }

    public static int Move<T>(List<T> items, int sourceIndex, int insertionIndex)
    {
        if (sourceIndex < 0 || sourceIndex >= items.Count ||
            insertionIndex == sourceIndex || insertionIndex == sourceIndex + 1) return -1;
        T item = items[sourceIndex];
        items.RemoveAt(sourceIndex);
        if (insertionIndex > sourceIndex) insertionIndex--;
        insertionIndex = Math.Clamp(insertionIndex, 0, items.Count);
        items.Insert(insertionIndex, item);
        return insertionIndex;
    }

    public bool TryValidate(Func<string, string> localize, out string message)
    {
        return SplitSettingsRouteValidator.TryValidate(Entries, localize, out message);
    }

    public static SplitRouteEntry CloneEntry(SplitRouteEntry entry)
    {
        return new SplitRouteEntry
        {
            Id = entry.Id,
            Enabled = entry.Enabled,
            IsAttached = entry.IsAttached,
            ExpandDetails = entry.ExpandDetails,
            DisplayName = entry.DisplayName,
            Condition = (entry.Condition ?? SplitCondition.All([])).Clone(),
            IconTargetIds = entry.IconTargetIds?.ToList() ?? new List<string>(),
            IconOverride = CloneIconOverride(entry.IconOverride),
            UseAdvancedConditionEditor = entry.UseAdvancedConditionEditor ||
                !SplitConditionEditorMode.CanUseBasicEditor(entry.Condition ?? SplitCondition.All([]))
        };
    }

    public static SplitIconOverride CloneIconOverride(SplitIconOverride? iconOverride)
    {
        return new SplitIconOverride
        {
            Source = SplitIconOverrideSource.Normalize(iconOverride?.Source),
            TargetId = iconOverride?.TargetId ?? string.Empty,
            FilePath = iconOverride?.FilePath ?? string.Empty,
            AllIconFilePaths = new Dictionary<string, string>(
                iconOverride?.AllIconFilePaths ?? new Dictionary<string, string>(),
                StringComparer.OrdinalIgnoreCase)
        };
    }
}
