using System.Windows;
using static TerrariaSplit.Presentation.Theme.NavigationIcons;
using TerrariaSplit.UI.Wpf.Controls;
using TerrariaSplit.UI.Wpf.Settings;
using FormsDialogResult = System.Windows.Forms.DialogResult;

namespace TerrariaSplit.UI.Wpf.Windows;

internal sealed partial class SettingsWindow : ModernWindow, IWpfSettingsWindowOwner, IDisposable
{

    private readonly AppSettings settings;
    private readonly ISettingsSnapshotFactory settingsSnapshots;
    private readonly WpfSettingsDialogService dialogService;
    private readonly IApplicationUpdateService applicationUpdateService;
    private readonly Func<bool> canSaveSettings;
    private readonly WpfSettingsPageHost pageHost;
    private bool disposed;

    public SettingsWindow(
        AppSettings currentSettings,
        SettingsMessageBoxPresenter? messageBoxPresenter = null,
        ISettingsSnapshotFactory? settingsSnapshots = null,
        IApplicationUpdateService? applicationUpdateService = null,
        Func<bool>? canSaveSettings = null)
    {
        WpfBootstrap.EnsureInitialized();
        InitializeComponent();

        this.settingsSnapshots = settingsSnapshots ?? new SettingsSnapshotFactory();
        settings = this.settingsSnapshots.CreateSnapshot(currentSettings);
        this.applicationUpdateService = applicationUpdateService ?? new GitHubApplicationUpdateService();
        this.canSaveSettings = canSaveSettings ?? (() => true);
        dialogService = new WpfSettingsDialogService(this, Localize, messageBoxPresenter);

        Title = Localize("TerrariaSplit Settings");
        OkActionButton.Content = Localize("OK");
        ApplyActionButton.Content = Localize("Apply");
        CancelActionButton.Content = Localize("Cancel");

        OkActionButton.Click += (_, _) => CommitAndClose();
        ApplyActionButton.Click += (_, _) => ApplyAndNotify();
        CancelActionButton.Click += (_, _) =>
        {
            CloseResult = FormsDialogResult.Cancel;
            Close();
        };

        pageHost = new WpfSettingsPageHost(this, settings, dialogService, this.settingsSnapshots, PageHostGrid);
        pageHost.Register("General", IconGeneral, new WpfGeneralSettingsPage());
        pageHost.Register("Route", IconRoute, new WpfSplitSettingsPage());
        pageHost.Register("Data", IconData, new WpfDataSettingsPage());
        pageHost.Register("UI", IconUi, new WpfUiSettingsPage());
        pageHost.Register("Effects", IconEffects, new WpfAnimationSettingsPage());
        pageHost.Register("Automation", IconAutomation, new WpfAutomationSettingsPage());
        pageHost.Register("Sounds", IconSounds, new WpfSoundSettingsPage());
        pageHost.Register("Colors", IconColors, new WpfColorSettingsPage());
        pageHost.Register("Advanced", IconAdvanced, new WpfAdvancedSettingsPage());
        pageHost.Register("About", IconAbout, new WpfAboutSettingsPage(this.applicationUpdateService), pinBottom: true);
        pageHost.AttachNavigation(PrimaryNavPanel, BottomNavPanel);
        pageHost.Select(SettingsPageId.General);
    }

    public AppSettings Result => settings;

    public FormsDialogResult CloseResult { get; private set; } = FormsDialogResult.Cancel;

    internal WpfSettingsPageHost PageHost => pageHost;

    public Window Window => this;

    public bool IsDisposed => disposed;

    internal event Action<bool>? ApplyRequested;

    internal event Action<PreparedApplicationUpdate>? UpdateRestartRequested;

    public string Localize(string key)
    {
        return Localizer.Get(key, settings);
    }

    public bool RequestApplicationUpdate(PreparedApplicationUpdate update)
    {
        if (!CanSaveSettings() || !TryApplyToSettings(showError: true, out _))
        {
            return false;
        }

        if (UpdateRestartRequested is null)
        {
            dialogService.ShowWarning(
                Localize("Update could not be started."),
                Localize("TerrariaSplit Update"));
            return false;
        }

        UpdateRestartRequested(update);
        return true;
    }

    internal void ApplyForTests()
    {
        if (!TryApplyToSettings(showError: false, out string message))
        {
            throw new SettingsApplyFailedException(message);
        }
    }

    internal bool TryApplyForTests(out string message)
    {
        return TryApplyToSettings(showError: false, out message);
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        pageHost.DisposePages();
        applicationUpdateService.Dispose();
    }

    protected override void OnClosed(EventArgs e)
    {
        Dispose();
        base.OnClosed(e);
    }

    private void CommitAndClose()
    {
        if (!CanSaveSettings() || !TryApplyToSettings(showError: true, out _))
        {
            return;
        }

        if (ApplyRequested is not null) ApplyRequested(true);
        else AcceptAndClose();
    }

    internal void AcceptAndClose()
    {
        CloseResult = FormsDialogResult.OK;
        Close();
    }

    private void ApplyAndNotify()
    {
        if (!CanSaveSettings() || !TryApplyToSettings(showError: true, out _))
        {
            return;
        }

        ApplyRequested?.Invoke(false);
    }

    private bool TryApplyToSettings(bool showError, out string message)
    {
        message = string.Empty;
        try
        {
            pageHost.ApplyToSettings();
            return true;
        }
        catch (SettingsApplyFailedException ex)
        {
            message = ex.Message;
            if (showError)
            {
                dialogService.ShowWarning(ex.Message, Localize("TerrariaSplit Settings"));
            }

            return false;
        }
    }

    private bool CanSaveSettings()
    {
        if (canSaveSettings())
        {
            return true;
        }

        dialogService.ShowWarning(
            Localize("Settings cannot be saved while in a Race room."),
            Localize("TerrariaSplit Settings"));
        return false;
    }
}
