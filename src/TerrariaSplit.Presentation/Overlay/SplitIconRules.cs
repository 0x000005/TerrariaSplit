namespace TerrariaSplit.UI.Rendering;

internal readonly record struct SplitIconContext(AppSettings Settings, SplitTimerPhase TimerPhase, TerrariaGameFacts Facts);

internal static class SplitIconRules
{
    public static IReadOnlyList<int> GetIconDrawOrder(
        SplitIconContext context,
        SplitStatusSnapshot status,
        SplitDefinition definition)
    {
        int count = definition.IconFileNames.Count;
        if (count == 0)
        {
            return [];
        }

        if (definition.IconLightingConditions.Count > 0)
        {
            return Enumerable.Range(0, count).ToArray();
        }

        var satisfied = new List<(int Index, TimeSpan? CompletionTime, int CompletionOrder)>();
        var pending = new List<int>();
        for (int index = 0; index < count; index++)
        {
            if (IsIconSatisfied(context, status, definition, index, out TimeSpan? completionTime))
            {
                satisfied.Add((index, completionTime, GetIconCompletionOrder(status, definition, index)));
            }
            else
            {
                pending.Add(index);
            }
        }

        int[] satisfiedOrder = satisfied
            .OrderBy(item => GetIconCompletionSortTime(item.CompletionTime, item.CompletionOrder))
            .ThenBy(item => item.CompletionOrder)
            .ThenBy(item => item.Index)
            .Select(item => item.Index)
            .ToArray();
        if (!ShouldHidePendingIcons(context, status, definition))
        {
            return satisfiedOrder.Concat(pending).ToArray();
        }

        return satisfiedOrder.Length > 0
            ? satisfiedOrder
            : Enumerable.Range(0, count).ToArray();
    }

    private static bool ShouldHidePendingIcons(
        SplitIconContext context,
        SplitStatusSnapshot status,
        SplitDefinition definition)
    {
        if (status.IsCompleted)
        {
            return true;
        }

        if (status.IsSkipped)
        {
            return status.CompletedFactKeys.Count > 0 ||
                status.FactCompletionTimes?.Count is > 0;
        }

        if (context.TimerPhase == SplitTimerPhase.NotStarted)
        {
            return false;
        }

        return EvaluateConditionWithItemFactFallback(definition.Condition, context.Facts) ==
            SplitConditionResult.True;
    }

    private static TimeSpan GetIconCompletionSortTime(TimeSpan? completionTime, int completionOrder)
    {
        if (completionTime is TimeSpan time)
        {
            return time;
        }

        return completionOrder < int.MaxValue
            ? TimeSpan.Zero
            : TimeSpan.MaxValue;
    }

    public static bool IsIconLit(
        SplitIconContext context,
        SplitStatusSnapshot status,
        SplitDefinition displayDefinition,
        int iconIndex)
    {
        if (!context.Settings.Overlay.EnableDefeatedBossIconLighting)
        {
            return true;
        }

        if (displayDefinition.IconLightingConditions.Count > 0)
        {
            if (status.IsCompleted)
            {
                return true;
            }

            if (status.IsSkipped)
            {
                return status.CompletedFactKeys.Count > 0;
            }

            if (context.TimerPhase == SplitTimerPhase.NotStarted)
            {
                return false;
            }

            return displayDefinition.IconLightingConditions
                .Any(condition => IsIconLightingConditionSatisfied(context, condition));
        }

        if (status.IsCompleted &&
            status.CompletedFactKeys.Count == 0 &&
            status.FactCompletionTimes?.Count is not > 0)
        {
            return true;
        }

        return IsIconSatisfied(context, status, displayDefinition, iconIndex, out _);
    }

    private static bool IsIconLightingConditionSatisfied(
        SplitIconContext context,
        SplitCondition condition)
    {
        return EvaluateConditionWithItemFactFallback(condition, context.Facts) == SplitConditionResult.True;
    }

    private static SplitConditionResult EvaluateConditionWithItemFactFallback(
        SplitCondition condition,
        TerrariaGameFacts facts)
    {
        SplitConditionResult result = condition.Evaluate(facts);
        if (result == SplitConditionResult.True)
        {
            return result;
        }

        SplitCondition fallback = condition.Clone();
        return RewriteEverOwnedItemFactsToCurrentOwned(fallback)
            ? fallback.Evaluate(facts)
            : result;
    }

    private static bool RewriteEverOwnedItemFactsToCurrentOwned(SplitCondition condition)
    {
        bool changed = false;
        if (SplitCatalog.TryParseItemEverOwnedFactKey(condition.FactKey, out int itemId))
        {
            condition.FactKey = SplitCatalog.CreateItemFactKey(itemId);
            changed = true;
        }

        foreach (SplitCondition child in condition.Children)
        {
            changed |= RewriteEverOwnedItemFactsToCurrentOwned(child);
        }

        return changed;
    }

    private static bool IsIconSatisfied(
        SplitIconContext context,
        SplitStatusSnapshot status,
        SplitDefinition displayDefinition,
        int iconIndex,
        out TimeSpan? completionTime)
    {
        completionTime = null;
        if (TryGetIconCompletionTime(status, displayDefinition, iconIndex, out TimeSpan time))
        {
            completionTime = time;
            return true;
        }

        if (!TryGetIconFactKeys(displayDefinition, iconIndex, out string[] factKeys))
        {
            return false;
        }

        if (status.CompletedFactKeys.Any(completedFactKey =>
            factKeys.Contains(completedFactKey, StringComparer.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (status.IsSkipped || context.TimerPhase == SplitTimerPhase.NotStarted)
        {
            return false;
        }

        return factKeys.Any(factKey => IsFactSatisfied(
            context.Facts,
            factKey,
            displayDefinition.IconKeys[iconIndex],
            displayDefinition.Condition));
    }

    private static bool TryGetIconFactKeys(
        SplitDefinition displayDefinition,
        int iconIndex,
        out string[] factKeys)
    {
        factKeys = [];
        if (iconIndex < 0 || iconIndex >= displayDefinition.IconKeys.Count)
        {
            return false;
        }

        string targetId = displayDefinition.IconKeys[iconIndex];
        string factKey;
        if (SplitCatalog.TryParseItemTargetId(targetId, out int itemId))
        {
            factKey = SplitCatalog.CreateItemFactKey(itemId);
        }
        else if (SplitCatalog.TryGetTarget(targetId, out SplitTargetDefinition target))
        {
            factKey = target.FactKey;
        }
        else
        {
            return false;
        }

        factKeys = GetEquivalentItemFactKeys(factKey)
            .Where(key => !string.IsNullOrWhiteSpace(key))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return factKeys.Length > 0;
    }

    private static IEnumerable<string> GetEquivalentItemFactKeys(string factKey)
    {
        if (!string.IsNullOrWhiteSpace(factKey))
        {
            yield return factKey;
        }

        if (SplitCatalog.TryParseItemFactKey(factKey, out int itemId))
        {
            yield return SplitCatalog.CreateItemFactKey(itemId);
            yield return SplitCatalog.CreateItemEverOwnedFactKey(itemId);
        }
    }

    private static int GetIconCompletionOrder(
        SplitStatusSnapshot status,
        SplitDefinition displayDefinition,
        int iconIndex)
    {
        if (!TryGetIconFactKeys(displayDefinition, iconIndex, out string[] factKeys))
        {
            return int.MaxValue;
        }

        int order = int.MaxValue;
        foreach (string factKey in factKeys)
        {
            for (int i = 0; i < status.CompletedFactKeys.Count; i++)
            {
                if (string.Equals(status.CompletedFactKeys[i], factKey, StringComparison.OrdinalIgnoreCase))
                {
                    order = Math.Min(order, i);
                    break;
                }
            }
        }

        return order;
    }

    private static bool IsFactSatisfied(
        TerrariaGameFacts facts,
        string factKey,
        string targetId,
        SplitCondition splitCondition)
    {
        if (SplitCatalog.TryParseItemTargetId(targetId, out int itemId))
        {
            return IsItemFactSatisfied(facts, factKey, itemId, splitCondition);
        }

        if (!SplitCatalog.TryGetTarget(targetId, out SplitTargetDefinition target))
        {
            return false;
        }

        FactValue value = facts.Get(factKey);
        return target.Kind switch
        {
            SplitTargetKind.Boss => value.AsBoolean() == true,
            SplitTargetKind.Npc => value.AsBoolean() == true,
            _ => false
        };
    }

    private static bool IsItemFactSatisfied(
        TerrariaGameFacts facts,
        string factKey,
        int itemId,
        SplitCondition splitCondition)
    {
        int requiredQuantity = GetMinimumRequiredItemQuantity(splitCondition, itemId);
        return facts.Get(factKey).AsInteger() is int currentQuantity &&
            currentQuantity >= requiredQuantity;
    }

    private static int GetMinimumRequiredItemQuantity(SplitCondition splitCondition, int itemId)
    {
        int? minimumQuantity = null;
        foreach (SplitCondition factCondition in splitCondition.GetFactConditions())
        {
            if (!SplitCatalog.TryParseItemFactKey(factCondition.FactKey, out int conditionItemId) ||
                conditionItemId != itemId ||
                !TryGetPositiveItemQuantityRequirement(factCondition, out int requiredQuantity))
            {
                continue;
            }

            minimumQuantity = minimumQuantity.HasValue
                ? Math.Min(minimumQuantity.Value, requiredQuantity)
                : requiredQuantity;
        }

        return minimumQuantity ?? 1;
    }

    private static bool TryGetPositiveItemQuantityRequirement(SplitCondition condition, out int requiredQuantity)
    {
        requiredQuantity = Math.Max(1, condition.Value);
        return SplitFactComparison.Normalize(condition.Comparison) switch
        {
            SplitFactComparison.AtLeast => true,
            SplitFactComparison.Equal => true,
            SplitFactComparison.IsTrue => true,
            _ => false
        };
    }

    private static bool TryGetIconCompletionTime(
        SplitStatusSnapshot status,
        SplitDefinition displayDefinition,
        int iconIndex,
        out TimeSpan time)
    {
        time = TimeSpan.Zero;
        if (!TryGetIconFactKeys(displayDefinition, iconIndex, out string[] factKeys))
        {
            return false;
        }

        bool found = false;
        foreach (string factKey in factKeys)
        {
            if (status.TryGetFactCompletionTime(factKey, out TimeSpan candidate) &&
                (!found || candidate < time))
            {
                time = candidate;
                found = true;
            }
        }

        return found;
    }
}
