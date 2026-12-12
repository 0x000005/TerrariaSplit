namespace TerrariaSplit.UI.Settings;

internal sealed class RouteConditionDraft
{
    private SplitCondition current = SplitCondition.AtLeast([], 1);
    private readonly List<SplitCondition> facts = [];

    public IReadOnlyList<SplitCondition> Facts => facts;
    public int RequiredCount { get; private set; } = 1;
    public bool AdvancedMode { get; private set; }
    public string AdvancedText { get; set; } = string.Empty;

    public void Load(SplitCondition condition, bool advanced, string language)
    {
        current = condition.Clone();
        facts.Clear();
        facts.AddRange(current.GetFactConditions());
        RequiredCount = facts.Count == 0 ? 1 : Math.Clamp(current.GetRequiredCount(), 1, facts.Count);
        AdvancedMode = advanced || !SplitConditionEditorMode.CanUseBasicEditor(current);
        AdvancedText = SplitConditionText.Format(current, language);
    }

    public bool TryGetCondition(string language, out SplitCondition condition, out string error)
    {
        if (AdvancedMode)
            return SplitConditionText.TryParse(AdvancedText, language, out condition, out error);

        condition = current.Clone();
        error = string.Empty;
        return true;
    }

    public bool TrySwitchMode(string language, out bool structureWouldBeLost, out string error)
    {
        structureWouldBeLost = false;
        if (!AdvancedMode)
        {
            AdvancedText = SplitConditionText.Format(current, language);
            AdvancedMode = true;
            error = string.Empty;
            return true;
        }

        // An empty editor is the same empty draft used by a new group.
        SplitCondition parsed;
        if (string.IsNullOrWhiteSpace(AdvancedText))
        {
            parsed = SplitCondition.AtLeast([], 1);
            error = string.Empty;
        }
        else if (!SplitConditionText.TryParse(AdvancedText, language, out parsed, out error))
        {
            return false;
        }

        if (!SplitConditionEditorMode.CanUseBasicEditor(parsed))
        {
            structureWouldBeLost = true;
            return false;
        }

        Load(parsed, false, language);
        return true;
    }

    public void Add(SplitCondition fact)
    {
        if (AdvancedMode) return;
        bool matchAll = RequiredCount >= facts.Count;
        facts.Add(fact.Clone());
        if (matchAll) RequiredCount = facts.Count;
        Rebuild();
    }

    public void Remove(int index)
    {
        if (AdvancedMode || index < 0 || index >= facts.Count) return;
        bool matchAll = RequiredCount >= facts.Count;
        facts.RemoveAt(index);
        RequiredCount = matchAll ? Math.Max(1, facts.Count) : Math.Max(1, RequiredCount - 1);
        Rebuild();
    }

    public void SetRequiredCount(int count)
    {
        if (AdvancedMode) return;
        RequiredCount = facts.Count == 0 ? 1 : Math.Clamp(count, 1, facts.Count);
        Rebuild();
    }

    public void SetQuantity(int index, int quantity)
    {
        if (AdvancedMode || index < 0 || index >= facts.Count || quantity < 1 ||
            !SplitCatalog.TryParseItemFactKey(facts[index].FactKey, out _)) return;
        facts[index].Comparison = SplitFactComparison.AtLeast;
        facts[index].Value = quantity;
        Rebuild();
    }

    public int Move(int sourceIndex, int insertionIndex)
    {
        if (AdvancedMode) return sourceIndex;
        int destination = SplitRouteDraft.Move(facts, sourceIndex, insertionIndex);
        if (destination < 0) return sourceIndex;
        Rebuild();
        return destination;
    }

    private void Rebuild() => current = SplitCondition.AtLeast(facts.Select(fact => fact.Clone()), RequiredCount);
}
