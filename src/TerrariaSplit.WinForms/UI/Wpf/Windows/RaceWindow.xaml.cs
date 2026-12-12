using System.ComponentModel;
using System.Windows;
using static TerrariaSplit.Presentation.Theme.NavigationIcons;
using TerrariaSplit.Race.Contracts;
using TerrariaSplit.UI.Wpf.Controls;
using TerrariaSplit.UI.Wpf.Race;
using TerrariaSplit.UI.Wpf.Settings;
using WpfRadioButton = System.Windows.Controls.RadioButton;

namespace TerrariaSplit.UI.Wpf.Windows;

internal sealed partial class RaceWindow : ModernWindow
{

    private enum RacePageId
    {
        Connection,
        Penalty,
        Interface,
        Colors,
        Voice
    }

    private readonly IRacePanelShell shell;
    private readonly WpfSettingsDialogService dialogs;
    private readonly WpfRaceConnectionPage connectionPage;
    private readonly WpfRacePenaltyPage penaltyPage;
    private readonly WpfRaceLeaderboardPages leaderboardPages;
    private readonly WpfRaceVoicePage voicePage;
    private readonly Dictionary<RacePageId, FrameworkElement> pageElements = new();
    private readonly Dictionary<RacePageId, WpfRadioButton> navButtons = new();
    private RacePageId? selectedPage;

    public RaceWindow(IRacePanelShell shell)
    {
        WpfBootstrap.EnsureInitialized();
        InitializeComponent();

        this.shell = shell;
        dialogs = new WpfSettingsDialogService(this, shell.Localize);
        connectionPage = new WpfRaceConnectionPage(shell, dialogs);
        penaltyPage = new WpfRacePenaltyPage(shell);
        leaderboardPages = new WpfRaceLeaderboardPages(shell, dialogs);
        voicePage = new WpfRaceVoicePage(shell);

        Title = shell.Localize("Race");

        AddPage(RacePageId.Connection, "Connection", IconConnection, connectionPage.Build());
        AddPage(RacePageId.Penalty, "Penalty", IconPenalty, penaltyPage.Build());
        AddPage(RacePageId.Interface, "UI", IconUi, leaderboardPages.BuildInterfacePage());
        AddPage(RacePageId.Colors, "Colors", IconColors, leaderboardPages.BuildColorsPage());
        AddPage(RacePageId.Voice, "Voice", IconVoice, voicePage.Build());
        SelectPage(RacePageId.Connection);
    }

    internal int PageCount => pageElements.Count;

    public void UpdateRaceState(RaceRoomState? state)
    {
        if (!Dispatcher.CheckAccess())
        {
            _ = Dispatcher.BeginInvoke(new Action(() => UpdateRaceState(state)));
            return;
        }

        connectionPage.UpdateState(state);
        penaltyPage.UpdateState(state);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        connectionPage.PersistDraftState();
        base.OnClosing(e);
    }

    private void AddPage(RacePageId id, string titleKey, string iconGeometry, FrameworkElement content)
    {
        content.Visibility = Visibility.Collapsed;
        pageElements[id] = content;
        PageHostGrid.Children.Add(content);

        WpfRadioButton nav = WpfSettingsUi.CreateNavRadio(shell.Localize(titleKey), iconGeometry);
        nav.GroupName = "RaceNav";
        nav.Checked += (_, _) =>
        {
            if (selectedPage != id)
            {
                SelectPage(id);
            }
        };
        navButtons[id] = nav;
        NavPanel.Children.Add(nav);
    }

    private void SelectPage(RacePageId id)
    {
        selectedPage = id;
        foreach ((RacePageId key, FrameworkElement element) in pageElements)
        {
            element.Visibility = key == id ? Visibility.Visible : Visibility.Collapsed;
        }

        foreach ((RacePageId key, WpfRadioButton nav) in navButtons)
        {
            bool isSelected = key == id;
            if (nav.IsChecked != isSelected)
            {
                nav.IsChecked = isSelected;
            }
        }
    }
}
