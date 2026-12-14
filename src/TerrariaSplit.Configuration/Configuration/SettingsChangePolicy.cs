namespace TerrariaSplit.Configuration;

public static class SettingsChangePolicy
{
    public static bool RequiresRunReset(AppSettings previous, AppSettings next) =>
        !string.Equals(previous.Route.ActiveRouteId, next.Route.ActiveRouteId, StringComparison.OrdinalIgnoreCase) ||
        (string.IsNullOrEmpty(previous.Route.ActiveRouteId) &&
         !string.Equals(previous.Route.ActiveRouteName, next.Route.ActiveRouteName, StringComparison.OrdinalIgnoreCase)) ||
        !SameTiming(previous.Route.SplitRoute, next.Route.SplitRoute);

    public static bool SameTiming(IEnumerable<SplitRouteEntry> previous, IEnumerable<SplitRouteEntry> next)
    {
        SplitRouteEntry[] left = previous.Where(entry => entry.Enabled).ToArray();
        SplitRouteEntry[] right = next.Where(entry => entry.Enabled).ToArray();
        return left.Length == right.Length && left.Zip(right).All(pair =>
            pair.First.Id == pair.Second.Id && pair.First.IsAttached == pair.Second.IsAttached &&
            SameCondition(pair.First.Condition, pair.Second.Condition));
    }

    public static bool SameCondition(SplitCondition left, SplitCondition right, bool ignoreOrder = false)
    {
        if (left.Kind != right.Kind || left.FactKey != right.FactKey || left.Comparison != right.Comparison ||
            left.Value != right.Value || left.Children.Count != right.Children.Count) return false;
        if (left.Children.Count == 0) return true;
        if (!ignoreOrder) return left.Children.Zip(right.Children).All(pair => SameCondition(pair.First, pair.Second));

        // Child order is visual for all/any/at-least. Match duplicates one at a time.
        var remaining = right.Children.ToList();
        foreach (var child in left.Children)
        {
            int index = remaining.FindIndex(other => SameCondition(child, other, ignoreOrder: true));
            if (index < 0) return false;
            remaining.RemoveAt(index);
        }
        return true;
    }
}
