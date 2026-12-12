using System.Windows.Forms;

namespace TerrariaSplit.UI;

internal sealed class MainFormContextMenuBuilder
{
    internal const string CheatsToggleItemName = "CheatsToggle";
    internal const string SettingsItemName = "Settings";
    internal const string SettingsFileMenuItemName = "SettingsFileMenu";
    internal const string RouteMenuItemName = "RouteMenu";
    private readonly ISettingsRepository settingsRepository;

    public MainFormContextMenuBuilder()
        : this(new AppSettingsRepository())
    {
    }

    public MainFormContextMenuBuilder(ISettingsRepository settingsRepository)
    {
        this.settingsRepository = settingsRepository;
    }

    public void Rebuild(
        ContextMenuStrip menu,
        AppSettings settings,
        bool canOpenSettings,
        bool canSwitchSettingsFile,
        bool canSwitchRoute,
        bool canUseStandardAutomation,
        Action openStatistics,
        Action openRacePanel,
        Action openSettings,
        Action toggleCheats,
        Action<string> switchSettingsFile,
        Action<string> switchRoute,
        Action exit)
    {
        menu.Items.Clear();
        menu.Items.Add(Localizer.Get("Statistics...", settings), null, (_, _) => openStatistics());
        menu.Items.Add(Localizer.Get("Race...", settings), null, (_, _) => openRacePanel());
        var settingsItem = new ToolStripMenuItem(Localizer.Get("Settings...", settings))
        {
            Name = SettingsItemName,
            Enabled = canOpenSettings
        };
        settingsItem.Click += (_, _) => openSettings();
        menu.Items.Add(settingsItem);
        menu.Items.Add(CreateCheatsToggle(settings, canUseStandardAutomation, toggleCheats));
        menu.Items.Add(CreateRouteMenu(settings, canSwitchRoute, switchRoute));
        menu.Items.Add(CreateSettingsFileMenu(settings, canSwitchSettingsFile, switchSettingsFile));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Localizer.Get("Exit", settings), null, (_, _) => exit());
    }

    private static ToolStripMenuItem CreateCheatsToggle(
        AppSettings settings,
        bool enabled,
        Action toggleCheats)
    {
        var item = new ToolStripMenuItem(Localizer.Get("Seed Filtering", settings))
        {
            Name = CheatsToggleItemName,
            Checked = settings.Automation.AutoCreate.EnableSeedFiltering,
            Enabled = enabled
        };
        item.Click += (_, _) => toggleCheats();
        return item;
    }

    private static string MenuText(string name) => name.Replace("&", "&&", StringComparison.Ordinal);

    private static ToolStripMenuItem CreateRouteMenu(AppSettings settings, bool enabled, Action<string> switchRoute)
    {
        var menu = new ToolStripMenuItem(Localizer.Get("Switch route", settings))
        {
            Name = RouteMenuItemName,
            Enabled = enabled && settings.Route.Presets.Count > 0
        };
        foreach (RoutePreset route in settings.Route.Presets)
        {
            bool active = string.Equals(route.Id, settings.Route.ActiveRouteId, StringComparison.OrdinalIgnoreCase);
            var item = new ToolStripMenuItem(MenuText(route.Name))
            {
                Checked = active,
                Enabled = !active && !string.IsNullOrEmpty(route.Id)
            };
            string routeId = route.Id;
            item.Click += (_, _) => switchRoute(routeId);
            menu.DropDownItems.Add(item);
        }
        return menu;
    }

    private ToolStripMenuItem CreateSettingsFileMenu(
        AppSettings settings,
        bool canSwitchSettingsFile,
        Action<string> switchSettingsFile)
    {
        var menu = new ToolStripMenuItem(Localizer.Get("Switch config", settings))
        {
            Name = SettingsFileMenuItemName,
            Enabled = canSwitchSettingsFile
        };
        PopulateSettingsFileMenu(menu, settings, switchSettingsFile);
        return menu;
    }

    private void PopulateSettingsFileMenu(
        ToolStripMenuItem menu,
        AppSettings settings,
        Action<string> switchSettingsFile)
    {
        menu.DropDownItems.Clear();
        IReadOnlyList<string> files = settingsRepository.GetSettingsFiles();
        if (files.Count == 0)
        {
            ToolStripMenuItem empty = new(Localizer.Get("No config files", settings))
            {
                Enabled = false
            };
            menu.DropDownItems.Add(empty);
            return;
        }

        string activePath = Path.GetFullPath(settingsRepository.SettingsPath);
        foreach (string file in files)
        {
            string filePath = Path.GetFullPath(file);
            string fileName = Path.GetFileName(file);
            bool active = string.Equals(filePath, activePath, StringComparison.OrdinalIgnoreCase);
            var item = new ToolStripMenuItem(MenuText(fileName))
            {
                Checked = active,
                Enabled = !active
            };
            item.Click += (_, _) => switchSettingsFile(filePath);
            menu.DropDownItems.Add(item);
        }
    }
}
