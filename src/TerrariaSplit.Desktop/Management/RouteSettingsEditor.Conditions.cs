using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using TerrariaSplit.Configuration;
using TerrariaSplit.Models;
using TerrariaSplit.UI.Settings;

namespace TerrariaSplit.Desktop.Management;

internal sealed partial class RouteSettingsEditor
{
    private readonly RouteConditionDraft conditionDraft = new();
    private readonly ListBox conditionList = new() { Name = "ConditionList" };
    private readonly ManagementComboBox conditionMatch = new() { Name = "ConditionMatchMode", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox itemQuantity = new() { Name = "ItemQuantity", HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly TextBox condition = new()
    {
        Name = "SplitCondition", AcceptsReturn = true, MinHeight = 180,
        FontFamily = new Avalonia.Media.FontFamily("monospace"), TextWrapping = Avalonia.Media.TextWrapping.Wrap
    };
    private readonly StackPanel basicCondition = new() { Name = "BasicConditionEditor", Spacing = 8 };
    private Button conditionMode = null!;
    private Button addCondition = null!;
    private Button removeCondition = null!;
    private bool updatingCondition;
    private int loadedConditionIndex = -1;

    private Control BuildConditionEditor()
    {
        conditionMode = ManagementUi.Button(T("Switch to advanced"), ToggleConditionMode);
        conditionMode.Name = "ConditionMode";
        conditionMatch.SelectionChanged += (_, _) =>
        {
            if (updating || updatingCondition || conditionMatch.SelectedItem is not MatchChoice choice) return;
            if (!TryCommitQuantity())
            {
                RefreshMatchChoices();
                return;
            }
            conditionDraft.SetRequiredCount(choice.Count);
            RefreshConditionIcons();
        };
        itemQuantity.TextChanged += (_, _) =>
        {
            if (updating || updatingCondition || !itemQuantity.IsEnabled || !TryReadQuantity(out int quantity)) return;
            if (conditionDraft.Facts.ElementAtOrDefault(loadedConditionIndex)?.Value == quantity) return;
            conditionDraft.SetQuantity(loadedConditionIndex, quantity);
            RefreshConditionItems(loadedConditionIndex, reloadQuantity: false);
            RefreshConditionIcons();
        };
        conditionList.SelectionChanged += (_, _) =>
        {
            if (updatingCondition) return;
            if (!TryCommitQuantity())
            {
                updatingCondition = true;
                conditionList.SelectedIndex = loadedConditionIndex;
                updatingCondition = false;
                return;
            }
            LoadQuantity();
        };
        conditionList.KeyDown += (_, args) =>
        {
            if (args.Key != Key.Delete) return;
            RemoveCondition();
            args.Handled = true;
        };
        condition.TextChanged += (_, _) =>
        {
            if (updatingCondition || updating) return;
            conditionDraft.AdvancedText = condition.Text ?? string.Empty;
            RefreshConditionIcons();
        };
        basicCondition.Spacing = 0;
        condition.Height = conditionList.Height = ListHeight;
        condition.AcceptsTab = true;
        basicCondition.Children.Add(RouteConditionListReorder.Wrap(conditionList, MoveConditionTo));
        removeCondition = NamedButton("RemoveCondition", T("Remove selected condition"), RemoveCondition);
        return Column("Condition", Property("Match", conditionMatch), Property("Quantity", itemQuantity),
            Property("Icon", iconSource), basicCondition, condition, ActionGrid(removeCondition, conditionMode));
    }

    private static Button NamedButton(string controlName, string text, Action action)
    {
        Button button = ManagementUi.Button(text, action);
        button.Name = controlName;
        return button;
    }

    private void LoadCondition(SplitRouteEntry? entry)
    {
        conditionDraft.Load(entry?.Condition ?? SplitCondition.AtLeast([], 1), entry?.UseAdvancedConditionEditor == true, draft.General.Language);
        loadedConditionIndex = -1;
        RefreshBasicConditions(0);
        RefreshConditionMode();
    }

    private void ToggleConditionMode()
    {
        if (selectedEntry is null || !TryCommitQuantity()) return;
        conditionDraft.AdvancedText = condition.Text ?? string.Empty;
        if (!conditionDraft.TrySwitchMode(draft.General.Language, out bool structureWouldBeLost, out string parseError))
        {
            error(structureWouldBeLost
                ? T("Advanced condition cannot be converted to basic editor without losing structure.")
                : parseError);
            return;
        }
        RefreshBasicConditions(0);
        RefreshConditionMode();
        RefreshConditionIcons();
    }

    private void RefreshConditionMode()
    {
        bool advanced = conditionDraft.AdvancedMode;
        updatingCondition = true;
        condition.Text = conditionDraft.AdvancedText;
        condition.IsVisible = advanced;
        conditionMatch.IsEnabled = !advanced;
        if (advanced) itemQuantity.IsEnabled = false;
        basicCondition.IsVisible = !advanced;
        removeCondition.IsEnabled = !advanced;
        conditionMode.Content = T(advanced ? "Switch to basic" : "Switch to advanced");
        addCondition.Content = T(advanced ? "Copy ID" : "Add to selected group");
        updatingCondition = false;
    }

    private bool TryGetEditedCondition(out SplitCondition parsed)
    {
        parsed = SplitCondition.AtLeast([], 1);
        if (!TryCommitQuantity()) return false;
        conditionDraft.AdvancedText = condition.Text ?? string.Empty;
        if (conditionDraft.TryGetCondition(draft.General.Language, out parsed, out string parseError)) return true;
        error(parseError);
        return false;
    }

    private void RefreshBasicConditions(int selected)
    {
        RefreshConditionItems(selected, reloadQuantity: true);
        RefreshMatchChoices();
    }

    private void RefreshConditionItems(int selected, bool reloadQuantity)
    {
        updatingCondition = true;
        conditionList.ItemsSource = conditionDraft.Facts.Select(fact => new ConditionChoice(fact,
            SplitTargetDisplayNames.FormatFact(fact, draft.General.Language))).ToArray();
        conditionList.SelectedIndex = conditionDraft.Facts.Count == 0 ? -1 : Math.Clamp(selected, 0, conditionDraft.Facts.Count - 1);
        updatingCondition = false;
        if (reloadQuantity) LoadQuantity();
    }

    private void RefreshMatchChoices()
    {
        updatingCondition = true;
        int count = conditionDraft.Facts.Count;
        var choices = new List<MatchChoice> { new(Math.Max(1, count), T("All conditions")) };
        for (int required = 1; required < count; required++)
            choices.Add(new MatchChoice(required, string.Format(T("At least {0} conditions"), required)));
        conditionMatch.ItemsSource = choices;
        conditionMatch.SelectedItem = choices.FirstOrDefault(choice => choice.Count == conditionDraft.RequiredCount) ?? choices[0];
        updatingCondition = false;
    }

    private void LoadQuantity()
    {
        loadedConditionIndex = conditionList.SelectedIndex;
        SplitCondition? fact = conditionDraft.Facts.ElementAtOrDefault(loadedConditionIndex);
        updatingCondition = true;
        itemQuantity.IsEnabled = !conditionDraft.AdvancedMode && fact is not null && SplitCatalog.TryParseItemFactKey(fact.FactKey, out _);
        itemQuantity.Text = itemQuantity.IsEnabled ? Math.Max(1, fact!.Value).ToString(CultureInfo.InvariantCulture) : string.Empty;
        updatingCondition = false;
    }

    private bool TryReadQuantity(out int quantity) => int.TryParse(itemQuantity.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out quantity) && quantity >= 1;

    private bool TryCommitQuantity()
    {
        if (conditionDraft.AdvancedMode || !itemQuantity.IsEnabled || loadedConditionIndex < 0) return true;
        if (TryReadQuantity(out int quantity))
        {
            if (conditionDraft.Facts.ElementAtOrDefault(loadedConditionIndex)?.Value != quantity)
                conditionDraft.SetQuantity(loadedConditionIndex, quantity);
            return true;
        }
        error(T("Item quantity must be at least 1."));
        return false;
    }

    private void RemoveCondition()
    {
        int selected = conditionList.SelectedIndex;
        if (conditionDraft.AdvancedMode || selected < 0 || !TryCommitQuantity()) return;
        conditionDraft.Remove(selected);
        RefreshBasicConditions(selected);
        RefreshConditionIcons();
    }

    internal void MoveConditionTo(int source, int insertion)
    {
        if (conditionDraft.AdvancedMode || !TryCommitQuantity()) return;
        int selected = conditionDraft.Move(source, insertion);
        RefreshBasicConditions(selected);
        RefreshConditionIcons();
    }

    private sealed record MatchChoice(int Count, string Name)
    {
        public override string ToString() => Name;
    }

    private sealed record ConditionChoice(SplitCondition Condition, string Name)
    {
        public override string ToString() => Name;
    }
}
