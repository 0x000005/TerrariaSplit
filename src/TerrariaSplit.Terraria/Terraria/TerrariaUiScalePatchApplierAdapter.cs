namespace TerrariaSplit.Terraria;

public sealed class TerrariaUiScalePatchApplierAdapter : ITerrariaUiScalePatchApplier
{
    private readonly TerrariaUiScalePatch patch = new();

    public TerrariaUiScalePatchResult TryApply(CancellationToken cancellationToken)
    {
        return patch.TryApply(cancellationToken);
    }
}
