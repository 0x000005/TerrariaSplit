namespace TerrariaSplit.UI.Settings;

internal sealed class SplitRouteListController
{
    public bool Dirty { get; private set; }

    public bool Refreshing { get; set; }

    public int LoadedEntryIndex { get; set; } = -1;

    public void MarkDirty()
    {
        Dirty = true;
    }

    public void ClearDirty()
    {
        Dirty = false;
    }

    public void ClearLoadedEntry()
    {
        LoadedEntryIndex = -1;
    }
}
