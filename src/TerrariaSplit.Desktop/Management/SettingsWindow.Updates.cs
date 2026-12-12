using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using TerrariaSplit.Desktop.Updating;

namespace TerrariaSplit.Desktop.Management;

public sealed partial class SettingsWindow
{
    private Control BuildUpdateSection(Action shutdown)
    {
        var progress = new ProgressBar { Maximum = 100, Height = 5, Margin = new Thickness(0, 0, 0, 10), IsVisible = false };
        var status = ManagementUi.Text(string.Empty, ManagementDesign.FontSizeSub, ManagementUi.Muted);
        status.Margin = new Thickness(0, 8, 0, 0);
        status.IsVisible = false;
        var check = new Button { Content = T("Check for updates"), Classes = { "primary" },
            HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 120 };
        CancellationTokenSource? active = null;
        Closed += (_, _) => active?.Cancel();
        check.Click += async (_, _) =>
        {
            if (active is not null) return;
            using var operation = AppLog.BeginOperation("update.linux.check");
            using var cancellation = new CancellationTokenSource();
            using var service = new GitHubLinuxUpdateService();
            active = cancellation;
            CancellationToken token = cancellation.Token;
            check.IsEnabled = false;
            status.IsVisible = true;
            status.Text = T("Checking for updates...");
            bool started = false;
            try
            {
                var latest = await service.CheckAsync(token);
                token.ThrowIfCancellationRequested();
                if (!latest.IsNewer || latest.Release is not { } release)
                {
                    status.Text = T("TerrariaSplit is up to date.");
                    return;
                }
                if (release.Asset is not { } asset)
                {
                    status.Text = T(release.AssetIssue ?? "No verified Linux package is available.");
                    return;
                }

                var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));
                var issue = await Task.Run(() => LinuxApplicationUpdateLauncher.InstallationIssue(target, service.CurrentVersion), token);
                token.ThrowIfCancellationRequested();
                bool manual = issue is not null || !asset.Name.EndsWith(".tar.gz", StringComparison.Ordinal);
                status.Text = string.Format(T("Version {0} is available."), release.Version.ToString(4));
                var question = manual
                    ? (issue is null ? status.Text : string.Format(T("Manual installation is required for this directory: {0}"), issue.Format(T(issue.Key))))
                    : string.Format(T("Current version: {0}\nNew version: {1}\n\nDownload, install, and restart TerrariaSplit now?"),
                        TerrariaSplit.Client.Updating.GitHubReleaseClient.DisplayVersion(service.CurrentVersion), release.Version.ToString(4));
                var confirm = DesktopDialogs.Message(T("TerrariaSplit Update"), question, T(manual ? "Download and verify…" : "OK"), T("Cancel"));
                if (!await confirm.ShowDialog<bool>(this))
                {
                    status.Text = T("Update cancelled.");
                    return;
                }
                token.ThrowIfCancellationRequested();
                progress.Value = 0;
                status.Text = T("Downloading update...");
                progress.IsVisible = true;
                var updates = new Progress<LinuxUpdateDownloadProgress>(p =>
                {
                    if (active != cancellation || token.IsCancellationRequested || !progress.IsVisible) return;
                    int percent = p.TotalBytes > 0 ? (int)Math.Clamp(p.BytesReceived * 100d / p.TotalBytes, 0, 100) : 0;
                    progress.Value = p.Verifying ? 0 : percent;
                    status.Text = p.Verifying ? T("Verifying update...") : string.Format(T("Downloading update... {0}%"), percent);
                });
                if (manual)
                {
                    using var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                    {
                        SuggestedFileName = asset.Name, ShowOverwritePrompt = true
                    });
                    if (file is null) { status.Text = T("Update cancelled."); return; }
                    string path = file.TryGetLocalPath() ?? throw new LinuxUpdateIssue("LinuxUpdate.LocalDestination").InvalidOperation();
                    var result = await service.DownloadAsync(asset, path, updates, token);
                    status.Text = string.Format(T("SHA-256 verified. Saved to: {0}"), result.Path);
                    return;
                }
                var prepared = await service.PrepareAsync(asset, updates, token);
                try
                {
                    token.ThrowIfCancellationRequested();
                    progress.IsVisible = false;
                    if (!Apply(close: false)) { status.Text = T("Update could not be started."); return; }
                    token.ThrowIfCancellationRequested();
                    LinuxApplicationUpdateLauncher.Launch(prepared, target, service.CurrentVersion);
                    started = true;
                    status.Text = T("Update verified. Preparing to restart...");
                    shutdown();
                }
                finally
                {
                    if (!started) prepared.Discard();
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                AppLog.Event(LogLevel.Information, "LinuxUpdate", "update.operation.cancelled");
            }
            catch (Exception ex)
            {
                AppLog.Failure("LinuxUpdate", "update.operation.failed", "Linux application update operation failed.", ex.Message, ex);
                status.Text = LinuxUpdateIssue.From(ex) is { } reason
                    ? reason.Format(T(reason.Key)) : string.Format(T("Update failed: {0}"), ex.Message);
            }
            finally
            {
                active = null;
                progress.IsVisible = false;
                check.IsEnabled = !started;
            }
        };
        return ManagementUi.Card(ManagementUi.Stack(ManagementUi.Heading(T("Updates")), progress, check, status));
    }
}
