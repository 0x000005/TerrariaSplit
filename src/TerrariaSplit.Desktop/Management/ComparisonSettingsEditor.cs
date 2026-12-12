using Avalonia.Controls;
using TerrariaSplit.UI.Settings;

namespace TerrariaSplit.Desktop.Management;

internal sealed class ComparisonSettingsEditor : ScrollViewer
{
    protected override Type StyleKeyOverride => typeof(ScrollViewer);
    private readonly TimeSetSection reference;
    private readonly TimeSetSection personal;
    private readonly TimeSetSection segment;
    private readonly CheckBox automatic;
    private readonly CheckBox confirm;
    private readonly AppSettings draft;

    public ComparisonSettingsEditor(AppSettings draft, Action<string> error)
    {
        this.draft = draft;
        string T(string key) => Localizer.Get(key, draft);
        personal = new(draft, error, TimeSetKind.Personal);
        segment = new(draft, error, TimeSetKind.Segment);
        reference = new(draft, error, TimeSetKind.Reference, personal);
        personal.TimesChanged += reference.RefreshPersonalReference;
        confirm = ManagementUi.Toggle(draft.Comparison.AskBeforeUpdatingPersonalBestData,
            value => draft.Comparison.AskBeforeUpdatingPersonalBestData = value);
        automatic = ManagementUi.Toggle(draft.Comparison.AutoUpdatePersonalBestData, value =>
        {
            draft.Comparison.AutoUpdatePersonalBestData = value;
            confirm.IsEnabled = value;
        });
        confirm.IsEnabled = draft.Comparison.AutoUpdatePersonalBestData;
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        Content = ManagementUi.Stack(reference,
            ManagementUi.Card(ManagementUi.Stack(
                ManagementUi.Heading(T("Auto update personal data")),
                ManagementUi.Row(T("Enabled"), automatic),
                ManagementUi.Row(T("Ask before updating personal data"), confirm))),
            personal, segment);
    }

    public bool Commit() => reference.Commit() && personal.Commit() && segment.Commit();

    public void StoreDraft()
    {
        reference.StoreDraft();
        personal.StoreDraft();
        segment.StoreDraft();
    }

    public void Reload()
    {
        automatic.IsChecked = draft.Comparison.AutoUpdatePersonalBestData;
        confirm.IsChecked = draft.Comparison.AskBeforeUpdatingPersonalBestData;
        personal.Reload();
        segment.Reload();
        reference.Reload();
    }
}

internal enum TimeSetKind { Reference, Personal, Segment }

internal sealed class TimeSetSection : Border
{
    protected override Type StyleKeyOverride => typeof(Border);
    private readonly AppSettings draft;
    private readonly Action<string> error;
    private readonly ManagementComboBox sets = new() { Width = 180 };
    private readonly TextBox newSetName = new() { Width = 164 };
    private readonly StackPanel table = new() { Spacing = 1 };
    private readonly CheckBox usePersonalBestReference;
    private readonly Button addSet;
    private readonly TimeSetSection? personal;
    private readonly List<(string Key, string Name, TextBox Box)> timeBoxes = [];
    private ReferenceSplitSet? selectedSet;
    private readonly TimeSetKind selectedKind;
    private readonly string prefix;
    public event Action? TimesChanged;
    private bool updating;

    public TimeSetSection(AppSettings draft, Action<string> error, TimeSetKind kind, TimeSetSection? personal = null)
    {
        Classes.Add("card");
        selectedKind = kind;
        prefix = kind switch { TimeSetKind.Personal => "PersonalBest", TimeSetKind.Segment => "SegmentBest", _ => "Comparison" };
        sets.Name = prefix + "Sets";
        newSetName.Name = "New" + prefix + "SetName";
        this.draft = draft;
        this.error = error;
        usePersonalBestReference = ManagementUi.Toggle(draft.Comparison.UsePersonalBestAsReferenceTime, SetReferenceMode);
        usePersonalBestReference.Name = "UsePersonalBestReference";
        addSet = ManagementUi.Button(T("Add"), AddSet);
        addSet.MinWidth = 68;
        this.personal = personal;
        sets.SelectionChanged += (_, _) => ChangeSet();
        newSetName.Watermark = T("new group name");
        var title = kind switch
        {
            TimeSetKind.Personal => "Personal Cumulative Best",
            TimeSetKind.Segment => "Personal segment best",
            _ => "Reference Data"
        };
        var body = new StackPanel();
        body.Children.Add(ManagementUi.Heading(T(title)));
        if (kind == TimeSetKind.Reference)
        {
            body.Children.Add(ManagementUi.Row(T("Use PB as reference time"), usePersonalBestReference));
            body.Children.Add(ManagementUi.Row(T("Active group"), ManagementUi.Actions(sets, newSetName, addSet), "*,Auto"));
        }
        else
        {
            ToolTip.SetTip(sets, T("Changing the PB file during a run applies to the next run."));
            body.Children.Add(ManagementUi.Row(T("Active file"), sets, "*,Auto"));
        }
        body.Children.Add(table);
        Child = body;
        Reload();
    }

    private string T(string key) => Localizer.Get(key, draft);

    public void StoreDraft()
    {
        if (selectedSet is null || IsReadOnlyReference) return;
        foreach (var row in timeBoxes)
        {
            string value = ComparisonTimeEditor.NormalizeText(row.Box.Text);
            if (value.Length == 0) selectedSet.Splits.Remove(row.Key);
            else selectedSet.Splits[row.Key] = value;
        }
        if (selectedKind == TimeSetKind.Personal) PersonalBestSetService.SyncPersonalBestTimesFromActiveSet(draft);
        if (selectedKind == TimeSetKind.Segment) PersonalBestSetService.SyncPersonalBestSegmentsFromActiveSet(draft);
    }

    public bool Commit()
    {
        if (selectedSet is null || IsReadOnlyReference) return true;
        var rows = timeBoxes.Select(row => (row.Key, row.Name, row.Box.Text));
        if (!ComparisonTimeEditor.TryRead(draft, selectedSet.Splits, rows, selectedKind == TimeSetKind.Segment, out var values, out string message))
        {
            error(message);
            return false;
        }
        selectedSet.Splits = values;
        if (selectedKind == TimeSetKind.Personal) PersonalBestSetService.SyncPersonalBestTimesFromActiveSet(draft);
        if (selectedKind == TimeSetKind.Segment) PersonalBestSetService.SyncPersonalBestSegmentsFromActiveSet(draft);
        return true;
    }

    public void Reload()
    {
        selectedSet = null;
        updating = true;
        usePersonalBestReference.IsChecked = draft.Comparison.UsePersonalBestAsReferenceTime;
        updating = false;
        PopulateSets();
    }

    private bool IsReadOnlyReference => selectedKind == TimeSetKind.Reference && draft.Comparison.UsePersonalBestAsReferenceTime;

    private void SetReferenceMode(bool enabled)
    {
        if (updating) return;
        StoreDraft();
        draft.Comparison.UsePersonalBestAsReferenceTime = enabled;
        LoadSet(selectedSet);
    }

    private List<ReferenceSplitSet> CurrentSets => selectedKind switch
    {
        TimeSetKind.Personal => draft.Comparison.PersonalBestTimeSets,
        TimeSetKind.Segment => draft.Comparison.PersonalBestSegmentSets,
        _ => draft.Comparison.ReferenceSplitSets
    };

    private string ActiveName
    {
        get => selectedKind switch
        {
            TimeSetKind.Personal => draft.Comparison.ActivePersonalBestTimeSet,
            TimeSetKind.Segment => draft.Comparison.ActivePersonalBestSegmentSet,
            _ => draft.Comparison.ActiveReferenceSplitSet
        };
        set
        {
            switch (selectedKind)
            {
                case TimeSetKind.Personal: draft.Comparison.ActivePersonalBestTimeSet = value; PersonalBestSetService.SyncPersonalBestTimesFromActiveSet(draft); break;
                case TimeSetKind.Segment: draft.Comparison.ActivePersonalBestSegmentSet = value; PersonalBestSetService.SyncPersonalBestSegmentsFromActiveSet(draft); break;
                default: draft.Comparison.ActiveReferenceSplitSet = value; break;
            }
        }
    }

    public void RefreshPersonalReference()
    {
        if (!IsReadOnlyReference || personal is null) return;
        foreach (var row in timeBoxes)
            row.Box.Text = personal.timeBoxes.FirstOrDefault(item => item.Key == row.Key).Box?.Text ?? string.Empty;
    }

    private void PopulateSets()
    {
        // The existing services create the standard empty PB sets as needed.
        _ = PersonalBestSetService.GetActivePersonalBestTimeSet(draft);
        _ = PersonalBestSetService.GetActivePersonalBestSegmentSet(draft);
        updating = true;
        sets.ItemsSource = CurrentSets.Select(set => set.Name).ToArray();
        sets.SelectedItem = ActiveName;
        if (sets.SelectedIndex < 0 && CurrentSets.Count > 0) sets.SelectedIndex = 0;
        updating = false;
        LoadSet(sets.SelectedItem is string name ? CurrentSets.FirstOrDefault(set => set.Name == name) : null);
    }

    private void ChangeSet()
    {
        if (updating || sets.SelectedItem is not string name || name == selectedSet?.Name) return;
        StoreDraft();
        LoadSet(CurrentSets.FirstOrDefault(set => set.Name == name));
    }

    private void LoadSet(ReferenceSplitSet? set)
    {
        selectedSet = set;
        if (set is not null) ActiveName = set.Name;
        bool readOnly = IsReadOnlyReference;
        sets.IsEnabled = !readOnly;
        newSetName.IsEnabled = !readOnly;
        addSet.IsEnabled = !readOnly;
        timeBoxes.Clear();
        table.Children.Clear();
        if (set is null) return;
        foreach ((string key, string name) in ComparisonTimeEditor.Rows(draft, selectedKind == TimeSetKind.Segment))
        {
            IReadOnlyDictionary<string, string> values = readOnly ? draft.Comparison.PersonalBestTimes : set.Splits;
            var box = new TextBox
            {
                Name = prefix + "Time" + timeBoxes.Count,
                Tag = key,
                Text = values.GetValueOrDefault(key, string.Empty),
                Watermark = T("m:ss or h:mm:ss"),
                IsReadOnly = readOnly,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                TextAlignment = Avalonia.Media.TextAlignment.Center,
                IsTabStop = !readOnly,
                FontFamily = new Avalonia.Media.FontFamily("monospace")
            };
            if (selectedKind == TimeSetKind.Personal) box.TextChanged += (_, _) => TimesChanged?.Invoke();
            timeBoxes.Add((key, name, box));
            var line = ManagementUi.Row(name, box, "*,140");
            if (table.Children.Count > 0)
                table.Children.Add(new Border { Height = 1, Background = ManagementUi.Divider });
            table.Children.Add(line);
        }
        RefreshPersonalReference();
        TimesChanged?.Invoke();
    }

    private void AddSet()
    {
        if (IsReadOnlyReference) return;
        StoreDraft();
        if (!ComparisonTimeEditor.TryAddReferenceSet(draft, newSetName.Text, out string name, out string message))
        {
            error(message);
            newSetName.Focus();
            newSetName.SelectAll();
            return;
        }
        ActiveName = name;
        newSetName.Text = string.Empty;
        PopulateSets();
    }
}
