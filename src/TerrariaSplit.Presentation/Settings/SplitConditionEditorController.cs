namespace TerrariaSplit.UI.Settings;

internal sealed class SplitConditionEditorController
{
    public SplitCondition CurrentCondition { get; set; } = SplitCondition.AtLeast([], 1);

    public bool PreserveCurrentCondition { get; set; }

    public bool AdvancedMode { get; set; }

    public string AdvancedError { get; set; } = string.Empty;

    public bool UpdatingSettings { get; set; }
}
