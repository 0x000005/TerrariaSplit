using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.VisualTree;
using TerrariaSplit.Configuration;
using TerrariaSplit.Models;
using TerrariaSplit.UI.Settings;

namespace TerrariaSplit.Desktop.Management;

internal sealed partial class RouteSettingsEditor : DockPanel
{
    private readonly AppSettings draft;
    private readonly Action<string> error;
    private SplitRouteDraft RouteDraft => new(draft.Route.SplitRoute);
    private readonly Action routeChanged;
    private readonly Func<string, Action<string>, string[], Control> fileInput;
    private readonly ManagementComboBox routes = new() { Name = "Routes", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox newRouteName = new() { Name = "NewRouteName", MinWidth = 150 };
    private const int ListHeight = 350;
    private readonly ListBox entries = new() { Name = "RouteEntries", Height = ListHeight };
    private readonly TextBox name = new() { Name = "SplitName" };
    private readonly CheckBox enabled = new() { Classes = { "switch" }, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly CheckBox attached = new() { Classes = { "switch" }, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly ManagementComboBox iconSource = new() { Name = "IconSource", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel iconFiles = new() { Spacing = 8 };
    private readonly ManagementComboBox targetKind = new() { Name = "TargetKind", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ListBox targets = new() { Name = "RouteCandidates", Height = ListHeight };
    private readonly TextBox targetSearch = new();
    private readonly Control editor;
    private SplitRouteEntry? selectedEntry;
    private bool updating;
    private SplitIconOverride editedIcon = new();

    public RouteSettingsEditor(AppSettings draft, Action<string> error, Action routeChanged,
        Func<string, Action<string>, string[], Control> fileInput)
    {
        this.draft = draft;
        this.error = error;
        this.routeChanged = routeChanged;
        this.fileInput = fileInput;
        iconSource.SelectionChanged += (_, _) => RefreshIconAvailability();
        ConfigureCustomIconSelection();
        LastChildFill = true;

        newRouteName.Watermark = T("New route name");
        var routeBar = new Grid { ColumnDefinitions = new ColumnDefinitions("180,164,68"), ColumnSpacing = 8 };
        routeBar.Children.Add(routes);
        Grid.SetColumn(newRouteName, 1);
        routeBar.Children.Add(newRouteName);
        Button addRoute = ManagementUi.Button(T("Add"), AddRoute);
        addRoute.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetColumn(addRoute, 2);
        routeBar.Children.Add(addRoute);
        var top = ManagementUi.Row(T("Active route"), routeBar, "*,Auto");

        targetSearch.Watermark = T("Name / Id");
        targets.DoubleTapped += (_, args) =>
        {
            if (args.Source is Visual visual && visual.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { IsSelected: true })
                AddTargetToCondition();
        };
        name.Watermark = T("Display name");
        targetKind.ItemsSource = new[] { T("Boss"), T("Item"), T("NPC"), T("Biome") };
        targetKind.SelectedIndex = 0;
        targetKind.SelectionChanged += (_, _) => FilterTargets();
        targetSearch.TextChanged += (_, _) => FilterTargets();
        enabled.IsCheckedChanged += (_, _) => UpdateAttachedAvailability();
        FilterTargets();
        addCondition = NamedButton("AddCondition", T("Add to selected group"), AddTargetToCondition);
        var candidates = Column("Candidates",
            Property("Type", targetKind), Property("Search", targetSearch), new Border { Height = ManagementDesign.SettingRowHeight },
            targets, ActionGrid(addCondition, NamedButton("AddSplit", T("Add to new group"), AddEntry)));
        var groups = Column("Group", Property("Name", name), Property("Enabled", enabled),
            Property("Attached", attached), RouteConditionListReorder.Wrap(entries, MoveEntryTo),
            ActionGrid(NamedButton("NewSplit", T("Create new group"), AddBlankEntry),
                NamedButton("RemoveSplit", T("Remove selected group"), RemoveEntry)));
        editor = BuildConditionEditor();
        var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*"), ColumnSpacing = 12 };
        columns.Children.Add(candidates);
        Grid.SetColumn(groups, 1);
        columns.Children.Add(groups);
        Grid.SetColumn(editor, 2);
        columns.Children.Add(editor);
        var main = ManagementUi.Stack(ManagementUi.Heading(T("Route")), top, columns);
        iconFiles.Spacing = 0;
        Children.Add(ManagementUi.Scroll(ManagementUi.Stack(ManagementUi.Card(main), ManagementUi.Card(iconFiles))));
        routes.SelectionChanged += (_, _) => SelectRoute();
        entries.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<EntryChoice>(
            (choice, _) => choice is null ? null : new EntryRow(choice.Entry, T("Attached group")), supportsRecycling: false);
        entries.SelectionChanged += (_, _) => SelectEntry();
        RefreshRoutes();
        RefreshEntries(draft.Route.SplitRoute.FirstOrDefault());
    }

    private string T(string key) => Localizer.Get(key, draft);

    private Grid Property(string key, Control value) => ManagementUi.Row(T(key), value, "76,*");

    private static Control ActionGrid(params Button[] buttons)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions(string.Join(",", buttons.Select(_ => "*"))),
            ColumnSpacing = 5, Margin = new Thickness(0, 6, 0, 0)
        };
        foreach (var button in buttons)
        {
            button.FontSize = ManagementDesign.FontSizeSub;
            button.Content = new Viewbox
            {
                StretchDirection = Avalonia.Media.StretchDirection.DownOnly,
                Child = ManagementUi.Text(button.Content?.ToString() ?? string.Empty, ManagementDesign.FontSizeSub)
            };
            button.Padding = new Thickness(2);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            Grid.SetColumn(button, grid.Children.Count);
            grid.Children.Add(button);
        }
        return grid;
    }

    private StackPanel Column(string title, params Control[] children)
    {
        var panel = new StackPanel();
        var header = ManagementUi.Heading(T(title));
        header.Height = ManagementDesign.TableHeaderHeight;
        panel.Children.Add(header);
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }

    public bool CommitRoute()
    {
        if (!Commit()) return false;
        if (RouteDraft.TryValidate(T, out string message)) return true;
        error(message);
        return false;
    }

    public bool Commit()
    {
        if (selectedEntry is null) return true;
        if (!TryGetEditedCondition(out SplitCondition parsed)) return false;
        var choice = iconSource.SelectedItem as IconChoice;
        editedIcon.Source = choice?.Source ?? SplitIconOverrideSource.All;
        editedIcon.TargetId = choice?.TargetId ?? string.Empty;
        SplitRouteEntry candidate = new()
        {
            Id = selectedEntry.Id,
            DisplayName = name.Text?.Trim() ?? string.Empty,
            Condition = parsed,
            IconOverride = editedIcon
        };
        if (!SplitSettingsRouteValidator.TryValidate([candidate], T, out string message))
        {
            error(message);
            return false;
        }
        selectedEntry.DisplayName = candidate.DisplayName;
        selectedEntry.Enabled = enabled.IsChecked == true;
        selectedEntry.IsAttached = attached.IsEnabled && attached.IsChecked == true;
        selectedEntry.Condition = parsed;
        selectedEntry.UseAdvancedConditionEditor = conditionDraft.AdvancedMode;
        selectedEntry.IconOverride = SplitRouteDraft.CloneIconOverride(editedIcon);
        selectedEntry.IconTargetIds = SplitCatalog.InferTargetIds(parsed).ToList();
        NormalizeAttachedFlags();
        return true;
    }

    private void SelectRoute()
    {
        if (updating || routes.SelectedItem is not string routeName || routeName == draft.Route.ActiveRouteName) return;
        if (!CommitRoute())
        {
            updating = true;
            routes.SelectedItem = draft.Route.ActiveRouteName;
            updating = false;
            return;
        }
        RouteComparisonService.Capture(draft);
        if (!RoutePresetService.Select(draft.Route, routeName)) return;
        RouteComparisonService.Select(draft);
        selectedEntry = null;
        RefreshEntries(draft.Route.SplitRoute.FirstOrDefault());
        routeChanged();
    }

    private void AddRoute()
    {
        if (!CommitRoute()) return;
        string routeName = newRouteName.Text?.Trim() ?? string.Empty;
        if (!RoutePresetService.IsValidName(routeName) || draft.Route.Presets.Any(route => route.Name.Equals(routeName, StringComparison.OrdinalIgnoreCase)))
        {
            error(T("Enter a valid, unique route name."));
            return;
        }
        RouteComparisonService.Capture(draft);
        if (!RoutePresetService.Add(draft.Route, routeName)) return;
        RouteComparisonService.Select(draft);
        selectedEntry = null;
        newRouteName.Text = string.Empty;
        RefreshRoutes();
        RefreshEntries(null);
        routeChanged();
    }

    private void SelectEntry()
    {
        if (updating) return;
        SplitRouteEntry? next = (entries.SelectedItem as EntryChoice)?.Entry;
        if (ReferenceEquals(next, selectedEntry)) return;
        if (!Commit())
        {
            // Restore only the selection. Reloading the model here discards invalid text
            // and other edits that the user still needs to correct.
            updating = true;
            entries.SelectedItem = entries.ItemsSource?.Cast<EntryChoice>().FirstOrDefault(choice => ReferenceEquals(choice.Entry, selectedEntry));
            updating = false;
            return;
        }
        LoadEntry(next);
    }

    private void LoadEntry(SplitRouteEntry? entry)
    {
        bool wasUpdating = updating;
        updating = true;
        selectedEntry = entry;
        editor.IsEnabled = entry is not null;
        name.IsEnabled = enabled.IsEnabled = entry is not null;
        addCondition.IsEnabled = entry is not null;
        name.Text = entry?.DisplayName ?? string.Empty;
        enabled.IsChecked = entry?.Enabled == true;
        attached.IsChecked = entry?.IsAttached == true;
        LoadCondition(entry);
        editedIcon = SplitRouteDraft.CloneIconOverride(entry?.IconOverride);
        iconSource.SelectedItem = null;
        RefreshConditionIcons();
        RefreshIconAvailability();
        UpdateAttachedAvailability();
        updating = wasUpdating;
    }

    private void RefreshIconAvailability()
    {
        if (iconFiles.Parent is Control card)
            card.IsVisible = selectedEntry is not null && iconSource.SelectedIndex == 0 && iconFiles.Children.Count > 1;
    }

    private void UpdateAttachedAvailability()
    {
        int index = selectedEntry is null ? -1 : draft.Route.SplitRoute.IndexOf(selectedEntry);
        bool canAttach = RouteDraft.CanEntryAttachToFollowingAnchor(index, enabled.IsChecked == true);
        attached.IsEnabled = canAttach;
        if (!canAttach) attached.IsChecked = false;
    }

    private void NormalizeAttachedFlags()
    {
        RouteDraft.NormalizeAttachedRouteFlags();
        foreach (EntryRow row in entries.GetVisualDescendants().OfType<EntryRow>()) row.Refresh();
        UpdateAttachedAvailability();
    }

    private void RefreshRoutes()
    {
        updating = true;
        routes.ItemsSource = draft.Route.Presets.Select(route => route.Name).ToArray();
        routes.SelectedItem = draft.Route.ActiveRouteName;
        updating = false;
    }

    public void Reload()
    {
        string? selectedId = selectedEntry?.Id;
        RefreshRoutes();
        RefreshEntries(draft.Route.SplitRoute.FirstOrDefault(entry => entry.Id == selectedId));
    }

    private void RefreshEntries(SplitRouteEntry? selected)
    {
        updating = true;
        EntryChoice[] choices = draft.Route.SplitRoute.Select(entry => new EntryChoice(entry)).ToArray();
        entries.ItemsSource = choices;
        entries.SelectedItem = choices.FirstOrDefault(choice => ReferenceEquals(choice.Entry, selected));
        updating = false;
        LoadEntry(selected);
    }

    private void FilterTargets()
    {
        string query = targetSearch.Text?.Trim() ?? string.Empty;
        string selectedKind = targetKind.SelectedIndex switch
        {
            1 => SplitTargetKind.Item,
            2 => SplitTargetKind.Npc,
            3 => SplitTargetKind.Biome,
            _ => SplitTargetKind.Boss
        };
        const int maxResults = 500;
        var results = SplitTargetSearch.QueryTargets(query, selectedKind).Take(maxResults + 1).ToArray();
        targets.ItemsSource = results.Length > maxResults ? new[] { T("Too many results") } : results.Select(CreateTargetChoice).ToArray();
        targets.SelectedIndex = -1;
    }

    private TargetChoice CreateTargetChoice(SplitTargetDefinition target) =>
        new(target, SplitTargetDisplayNames.GetTargetName(target, draft.General.Language),
            SplitTargetListController.FormatTargetListItem(target, draft.General.Language));

    private async Task CopyTargetAsync()
    {
        if (targets.SelectedItem is not TargetChoice target || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        try { await clipboard.SetTextAsync(SplitTargetTokenFormatter.Format(target.Target)); }
        catch (Exception exception) { error(exception.Message); }
    }

    private void AddEntry()
    {
        if (!Commit() || targets.SelectedItem is not TargetChoice target) return;
        RefreshEntries(RouteDraft.AddEntry(target.Name, target.Target));
    }

    private void AddBlankEntry()
    {
        if (!Commit()) return;
        RefreshEntries(RouteDraft.AddEntry(string.Format(T("Custom {0}"), draft.Route.SplitRoute.Count + 1)));
    }

    private void AddTargetToCondition()
    {
        if (selectedEntry is null || targets.SelectedItem is not TargetChoice target) return;
        if (conditionDraft.AdvancedMode)
        {
            _ = CopyTargetAsync();
            return;
        }
        if (!TryCommitQuantity()) return;
        conditionDraft.Add(SplitRouteDraft.CreateFactCondition(target.Target));
        RefreshBasicConditions(conditionDraft.Facts.Count - 1);
        RefreshConditionIcons();
    }

    internal void MoveEntryTo(int sourceIndex, int insertionIndex)
    {
        if (!Commit()) return;
        int destination = RouteDraft.MoveEntry(sourceIndex, insertionIndex);
        if (destination >= 0) RefreshEntries(draft.Route.SplitRoute[destination]);
    }

    private void RemoveEntry()
    {
        if (selectedEntry is null) return;
        int index = draft.Route.SplitRoute.IndexOf(selectedEntry);
        draft.Route.SplitRoute.Remove(selectedEntry);
        selectedEntry = null;
        NormalizeAttachedFlags();
        RefreshEntries(draft.Route.SplitRoute.ElementAtOrDefault(Math.Min(index, draft.Route.SplitRoute.Count - 1)));
    }

    private sealed record EntryChoice(SplitRouteEntry Entry);

    private sealed class EntryRow : Grid
    {
        public SplitRouteEntry Entry { get; }
        private readonly TextBlock label;
        private readonly Border badge;

        public EntryRow(SplitRouteEntry entry, string attachedLabel)
        {
            Entry = entry;
            ColumnDefinitions = new ColumnDefinitions("*,Auto");
            label = new TextBlock { TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            badge = new Border
            {
                Background = ManagementTheme.Brush("SurfaceRaised"), CornerRadius = new CornerRadius(3),
                Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(5, 1),
                Child = ManagementUi.Text(attachedLabel, 10.5, ManagementUi.Muted)
            };
            SetColumn(badge, 1);
            Children.Add(label);
            Children.Add(badge);
            Refresh();
        }

        public void Refresh()
        {
            label.Text = Entry.DisplayName;
            label.Foreground = Entry.Enabled ? ManagementTheme.Brush("TextPrimary") : ManagementUi.Muted;
            badge.IsVisible = Entry.IsAttached;
        }
    }

    private sealed record TargetChoice(SplitTargetDefinition Target, string Name, string Display)
    {
        public override string ToString() => Display;
    }
}
