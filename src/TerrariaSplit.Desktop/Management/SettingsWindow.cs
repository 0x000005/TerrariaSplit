using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TerrariaSplit.Client;
using TerrariaSplit.Configuration;
using TerrariaSplit.Infrastructure;
using TerrariaSplit.Localization;
using TerrariaSplit.Terraria.Automation;
using TerrariaSplit.UI.Settings;

namespace TerrariaSplit.Desktop.Management;

public sealed partial class SettingsWindow : Window
{
    private readonly AppSettings draft;
    private readonly Func<AppSettings, OperationResult> applySettings;
    private readonly Func<AppSettings, Task>? authorizeHotkeys;
    private readonly Action? requestShutdown;
    private readonly Func<bool, string> prepareSaveFolder;
    private readonly ManagementShell shell = new();
    private ListBox navigation => shell.Menu;
    private readonly RouteSettingsEditor routeEditor;
    private readonly ComparisonSettingsEditor dataEditor;
    private readonly Button apply;
    private readonly Button save;
    private readonly Button cancel;
    private readonly Dictionary<SettingsPageId, Func<Control>> pages;
    private readonly Dictionary<SettingsPageId, Control> pageCache = [];
    private SettingsPageId currentPage;
    private string selectedLanguage;
    private (string Key, string Name, string Group, bool Attached)[] routeRows;

    public SettingsWindow(AppSettings settings, Func<AppSettings, OperationResult> applySettings,
        Func<AppSettings, Task>? authorizeHotkeys = null, Action? requestShutdown = null,
        Func<bool, string>? prepareSaveFolder = null)
    {
        draft = AppSettingsCloner.Clone(settings);
        SettingsNormalizer.Normalize(draft);
        selectedLanguage = draft.General.Language;
        routeRows = GetRouteRows();
        this.applySettings = applySettings;
        this.authorizeHotkeys = authorizeHotkeys;
        this.requestShutdown = requestShutdown;
        this.prepareSaveFolder = prepareSaveFolder ?? (backup => Linux.GameSaveSession.PrepareFolder(null, backup));
        Classes.Add("management");
        Width = ManagementDesign.SettingsWidth;
        Height = ManagementDesign.SettingsHeight;
        MinWidth = 1020;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        dataEditor = new ComparisonSettingsEditor(draft, SetError);
        routeEditor = new RouteSettingsEditor(draft, SetError, OnRouteChanged, PathInput);
        pages = new()
        {
            [SettingsPageId.General] = BuildGeneralPage,
            [SettingsPageId.Splits] = () => routeEditor,
            [SettingsPageId.Data] = () => dataEditor,
            [SettingsPageId.Ui] = BuildDisplayPage,
            [SettingsPageId.Effects] = BuildEffectsPage,
            [SettingsPageId.Automation] = BuildAutomationPage,
            [SettingsPageId.Sounds] = BuildSoundsPage,
            [SettingsPageId.Colors] = BuildColorsPage,
            [SettingsPageId.Advanced] = BuildAdvancedPage,
            [SettingsPageId.About] = BuildAboutPage,
        };
        navigation.Name = "SettingsNavigation";
        navigation.Classes.Add("settings-nav");
        navigation.SelectionChanged += (_, _) => SelectPage();

        apply = ManagementUi.Button(string.Empty, () => Apply(close: false));
        apply.Name = "ApplySettings";
        save = ManagementUi.Button(string.Empty, () => Apply(close: true));
        save.Name = "SaveSettings";
        save.IsDefault = true;
        cancel = ManagementUi.Button(string.Empty, Close);
        cancel.Name = "CancelSettings";
        cancel.IsCancel = true;
        shell.SetFooter(cancel, apply, save);
        Content = shell;
        RefreshLanguage();
    }

    private (string, string, string, bool)[] GetRouteRows() => SplitConditionDataRows.Build(draft)
        .Select(row => (row.Key, row.DisplayName, row.SplitDisplayName, row.IsAttached)).ToArray();

    private void OnRouteChanged()
    {
        RouteComparisonService.Capture(draft);
        routeRows = GetRouteRows();
        dataEditor.Reload();
        pageCache.Remove(SettingsPageId.Effects);
        pageCache.Remove(SettingsPageId.Sounds);
    }

    private void SelectPage()
    {
        if (navigation.SelectedItem is not PageChoice next) return;
        if (next.Id != currentPage)
        {
            if (currentPage == SettingsPageId.Data) dataEditor.StoreDraft();
            if (currentPage == SettingsPageId.Splits)
            {
                // Keep unfinished text in the cached editor. Only completed edits affect dependent pages.
                if (routeEditor.Commit() && !routeRows.SequenceEqual(GetRouteRows())) OnRouteChanged();
            }
            currentPage = next.Id;
        }
        if (!pageCache.TryGetValue(currentPage, out Control? page))
            pageCache[currentPage] = page = pages[currentPage]();
        shell.CurrentPage = page;
    }

    private void RefreshLanguage()
    {
        Title = T("TerrariaSplit Settings");
        apply.Content = T("Apply");
        save.Content = T("OK");
        cancel.Content = T("Cancel");
        PageChoice[] choices = pages.Keys.Select(id => new PageChoice(id, T(id switch
        {
            SettingsPageId.Splits => "Route",
            SettingsPageId.Ui => "UI",
            _ => id.ToString()
        }))).ToArray();
        navigation.ItemsSource = choices;
        navigation.SelectedItem = choices.Single(item => item.Id == currentPage);
    }

    private sealed class PageChoice(SettingsPageId id, string name) : NavigationEntry(name, id switch
    {
        SettingsPageId.General => NavigationIcons.IconGeneral,
        SettingsPageId.Splits => NavigationIcons.IconRoute,
        SettingsPageId.Data => NavigationIcons.IconData,
        SettingsPageId.Ui => NavigationIcons.IconUi,
        SettingsPageId.Effects => NavigationIcons.IconEffects,
        SettingsPageId.Automation => NavigationIcons.IconAutomation,
        SettingsPageId.Sounds => NavigationIcons.IconSounds,
        SettingsPageId.Colors => NavigationIcons.IconColors,
        SettingsPageId.Advanced => NavigationIcons.IconAdvanced,
        SettingsPageId.About => NavigationIcons.IconAbout,
        _ => throw new ArgumentOutOfRangeException(nameof(id))
    })
    {
        public SettingsPageId Id { get; } = id;
    }

    private string T(string key) => Localizer.Get(key, draft);
    private void SetError(string error)
    {
        if (!IsVisible || navigation.SelectedItem is PageChoice page && page.Id != currentPage) return;
        _ = DesktopDialogs.Message(T("TerrariaSplit Settings"), error, T("OK")).ShowDialog(this);
    }

    private Control BuildGeneralPage()
    {
        ComboBox language = ManagementUi.Choice([LanguageNames.English, LanguageNames.Chinese],
            LanguageNames.Normalize(selectedLanguage), value => selectedLanguage = value);
        language.Name = "SettingsLanguage";
        var hotkeys = ManagementUi.Stack(ManagementUi.Heading(T("Hotkeys")),
            ManagementUi.Text(T(HotkeyBindings.Instructions), ManagementDesign.FontSizeSub, ManagementUi.Muted));
        foreach (var field in HotkeyBindings.General)
        {
            hotkeys.Children.Add(ManagementUi.Row(T(field.Label), HotkeyInput(field)));
        }
        StackPanel page = ManagementUi.Stack(
        ManagementUi.Card(ManagementUi.Stack(
            ManagementUi.Heading(T("Common")),
            ManagementUi.Row(T("Language"), language),
            ManagementUi.Row(T("Global scale %"), ManagementUi.Number(draft.Overlay.Columns.ScalePercent, 25, 300,
                value => draft.Overlay.Columns.ScalePercent = value)),
            ManagementUi.Row(T("Always on top"), ManagementUi.Toggle(draft.General.AlwaysOnTop, value => draft.General.AlwaysOnTop = value)))),
        ManagementUi.Card(hotkeys),
        ManagementUi.Card(ManagementUi.Stack(
            ManagementUi.Heading(T("Special Options")),
            ManagementUi.Row(T("Allow right-click time editing"), ManagementUi.Toggle(draft.General.PracticeMode, value => draft.General.PracticeMode = value)),
            ManagementUi.Row(T("Mouse passthrough indicator"), ManagementUi.Toggle(draft.General.ShowMouseClickThroughIndicator, value => draft.General.ShowMouseClickThroughIndicator = value)))));
        if (authorizeHotkeys is not null)
        {
            var authorize = ManagementUi.Button(T("Authorize global shortcuts"),
                async () => await RunActionAsync(() => authorizeHotkeys(AppSettingsCloner.Clone(draft))));
            authorize.Name = "AuthorizeHotkeys";
            authorize.HorizontalAlignment = HorizontalAlignment.Right;
            page.Children.Add(authorize);
        }
        return ManagementUi.Scroll(page);
    }

    private Control BuildGroupDisplaySettings()
    {
        NumericUpDown position = ManagementUi.Number(draft.Route.CurrentGroupPosition, 1, draft.Route.VisibleGroupCountLimit,
            value => draft.Route.CurrentGroupPosition = value);
        NumericUpDown limit = ManagementUi.Number(draft.Route.VisibleGroupCountLimit, 1, 100, value =>
        {
            draft.Route.VisibleGroupCountLimit = value;
            position.Maximum = value;
        });
        CheckBox final = ManagementUi.Toggle(draft.Route.ShowFinalGroup, value => draft.Route.ShowFinalGroup = value);
        CheckBox afterFinal = ManagementUi.Toggle(draft.Route.ShowAllVisibleGroupsAfterFinalGroup, value => draft.Route.ShowAllVisibleGroupsAfterFinalGroup = value);
        CheckBox limitEnabled = ManagementUi.Toggle(draft.Route.EnableVisibleGroupCountLimit, value =>
        {
            draft.Route.EnableVisibleGroupCountLimit = value;
            limit.IsEnabled = position.IsEnabled = final.IsEnabled = afterFinal.IsEnabled = value;
        });
        limit.IsEnabled = position.IsEnabled = final.IsEnabled = afterFinal.IsEnabled = draft.Route.EnableVisibleGroupCountLimit;

        CheckBox multiAfterFinal = ManagementUi.Toggle(draft.Route.ShowAllMultiConditionMainGroupsAfterFinalGroup,
            value => draft.Route.ShowAllMultiConditionMainGroupsAfterFinalGroup = value);
        CheckBox collapse = ManagementUi.Toggle(draft.Route.CollapseSplitDetailsOnCompletion, value =>
        {
            draft.Route.CollapseSplitDetailsOnCompletion = value;
            multiAfterFinal.IsEnabled = value && draft.Route.ExpandSplitDetails;
        });
        CheckBox expandDetails = ManagementUi.Toggle(draft.Route.ExpandSplitDetails, value =>
        {
            draft.Route.ExpandSplitDetails = value;
            collapse.IsEnabled = value;
            multiAfterFinal.IsEnabled = value && draft.Route.CollapseSplitDetailsOnCompletion;
        });
        collapse.IsEnabled = draft.Route.ExpandSplitDetails;
        multiAfterFinal.IsEnabled = draft.Route.ExpandSplitDetails && draft.Route.CollapseSplitDetailsOnCompletion;

        CheckBox attachedAfterFinal = ManagementUi.Toggle(draft.Route.ShowAllAttachedGroupsAfterFinalGroup,
            value => draft.Route.ShowAllAttachedGroupsAfterFinalGroup = value);
        CheckBox hideAttached = ManagementUi.Toggle(draft.Route.AutoHideAttachedGroups, value =>
        {
            draft.Route.AutoHideAttachedGroups = value;
            attachedAfterFinal.IsEnabled = value;
        });
        attachedAfterFinal.IsEnabled = draft.Route.AutoHideAttachedGroups;
        return ManagementUi.Card(ManagementUi.Stack(
            ManagementUi.Heading(T("Group")),
            ManagementUi.Subheading(T("Group count limit")),
            ManagementUi.Row(T("Enabled"), limitEnabled),
            ManagementUi.Row(T("Visible group count"), limit),
            ManagementUi.Row(T("Current group position"), position),
            ManagementUi.Row(T("Always show final group"), final),
            ManagementUi.Row(T("Remove limit after final group completion"), afterFinal),
            ManagementUi.Subheading(T("Main groups")),
            ManagementUi.Row(T("Auto expand multi-condition main groups"), expandDetails),
            ManagementUi.Row(T("Collapse after completion"), collapse),
            ManagementUi.Row(T("Uncollapse multi-condition main groups after final group completion"), multiAfterFinal),
            ManagementUi.Subheading(T("Attached groups")),
            ManagementUi.Row(T("Auto hide attached groups"), hideAttached),
            ManagementUi.Row(T("Uncollapse attached groups after final group completion"), attachedAfterFinal)));
    }

    private Control BuildAdvancedPage()
    {
        TextBox manualHotkey = HotkeyInput(HotkeyBindings.ManualSplit);
        manualHotkey.IsEnabled = draft.Advanced.EnableManualSplit;
        CheckBox manualSplit = ManagementUi.Toggle(draft.Advanced.EnableManualSplit, value =>
        {
            draft.Advanced.EnableManualSplit = value;
            manualHotkey.IsEnabled = value;
        });
        return ManagementUi.Scroll(ManagementUi.Stack(
        ManagementUi.Card(ManagementUi.Stack(
            ManagementUi.Heading(T("Manual split")),
            ManagementUi.Row(T("Enabled"), manualSplit),
            ManagementUi.Row(T("Hotkey"), manualHotkey))),
        ManagementUi.Card(ManagementUi.Stack(
            ManagementUi.Heading(T("Performance")),
            ManagementUi.Row(T("Sampling frequency"), IntChoice(RefreshRateSettings.ReadyWatcherPollHzOptions, draft.Advanced.ReadyWatcherPollHz, value => draft.Advanced.ReadyWatcherPollHz = value)),
            ManagementUi.Row(T("Control frequency"), IntChoice(RefreshRateSettings.StandardRefreshHzOptions, draft.Advanced.ReadyUiControlHz, value => draft.Advanced.ReadyUiControlHz = value)),
            ManagementUi.Row(T("Split timer refresh rate"), IntChoice(RefreshRateSettings.PaintRefreshHzOptions, draft.Advanced.RunningStatusPaintHz, value => draft.Advanced.RunningStatusPaintHz = value)),
            ManagementUi.Row(T("Main timer refresh rate"), IntChoice(RefreshRateSettings.PaintRefreshHzOptions, draft.Advanced.TimerOverlayRefreshHz, value => draft.Advanced.TimerOverlayRefreshHz = value)))),
        ManagementUi.Card(ManagementUi.Stack(
            ManagementUi.Heading(T("Logging")),
            ManagementUi.Row(T("Minimum log level"), ManagementUi.Choice(
                DiagnosticLogLevels.All, draft.Advanced.MinimumLogLevel, value => draft.Advanced.MinimumLogLevel = value,
                value => value == DiagnosticLogLevels.None ? T("No logging") : value)),
            ManagementUi.Button(T("Export diagnostics"), async () => await ExportDiagnosticsAsync()))),
        ManagementUi.Card(ManagementUi.Stack(
            ManagementUi.Heading(T(UserDataFolder.Title)),
            ManagementUi.Button(T(UserDataFolder.OpenLabel), () =>
            {
                if (!UserDataFolder.TryOpen()) SetError(T(UserDataFolder.OpenFailure));
            })))));
    }

    private bool Apply(bool close)
    {
        try
        {
            if (!PlayerAppearanceTemplate.TryParse(draft.Automation.AutoCreate.PlayerTemplateCode, out _))
            {
                navigation.SelectedItem = navigation.Items.OfType<PageChoice>().Single(page => page.Id == SettingsPageId.Automation);
                SetError(T(PlayerAppearanceTemplate.InvalidMessage));
                return false;
            }
            if (!routeEditor.CommitRoute()) return false;
            if (!routeRows.SequenceEqual(GetRouteRows())) OnRouteChanged();
            if (!dataEditor.Commit()) return false;
            UiColumnDescriptors.SynchronizeSharedWidths(draft.Overlay.Columns);
            RouteComparisonService.Capture(draft);
            SettingsNormalizer.Normalize(draft);
            dataEditor.Reload();
            routeEditor.Reload();
            var settings = AppSettingsCloner.Clone(draft);
            settings.General.Language = selectedLanguage;
            OperationResult result = applySettings(settings);
            if (result.Failed)
            {
                SetError(result.Message);
                return false;
            }
            if (close) Close();
            return true;
        }
        catch (Exception exception)
        {
            SetError(exception.Message);
            return false;
        }
    }
}
