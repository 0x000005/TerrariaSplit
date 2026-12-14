using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using TerrariaSplit.Desktop.Management;
using TerrariaSplit.Infrastructure;

namespace TerrariaSplit.Desktop;

internal static class DesktopDialogs
{
    internal static Window Message(string title, string message, string ok, string? cancel = null,
        AppFault? fault = null, bool chinese = false, bool showHeading = false)
    {
        var window = new Window { Title = title, Width = fault is null ? 420 : 680, SizeToContent = SizeToContent.Height,
            MaxHeight = 500, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        window.Classes.Add("management");
        var panel = new StackPanel { Margin = new Thickness(18), Spacing = 16 };
        if (showHeading)
            panel.Children.Add(ManagementUi.Heading(title));
        panel.Children.Add(new ScrollViewer { MaxHeight = 360, Content = new SelectableTextBlock
            { Text = message, TextWrapping = TextWrapping.Wrap } });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        if (fault is not null)
        {
            var export = new Button { Content = Localizer.Get("Export diagnostics", chinese) };
            var status = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
            panel.Children.Add(status);
            var copy = new Button { Content = Localizer.Get("Copy details", chinese) };
            copy.Click += async (_, _) =>
            {
                try
                {
                    if (window.Clipboard is not { } clipboard)
                        throw new InvalidOperationException(Localizer.Get("The desktop clipboard is unavailable.", chinese));
                    await clipboard.SetTextAsync(message);
                }
                catch (Exception ex)
                {
                    status.Text = ex.Message;
                    status.IsVisible = true;
                }
            };
            buttons.Children.Add(copy);
            export.Click += async (_, _) =>
            {
                export.IsEnabled = false;
                try
                {
                    status.IsVisible = false;
                    await ExportDiagnosticsAsync(window, fault);
                }
                catch (Exception ex)
                {
                    status.Text = ex.Message;
                    status.IsVisible = true;
                }
                finally { export.IsEnabled = true; }
            };
            buttons.Children.Add(export);
        }
        if (cancel is not null)
        {
            var no = new Button { Content = cancel, IsCancel = true };
            no.Click += (_, _) => window.Close(false);
            buttons.Children.Add(no);
        }
        var yes = new Button { Content = ok, IsDefault = true, Classes = { "primary" }, MinWidth = 76 };
        yes.Click += (_, _) => window.Close(true);
        buttons.Children.Add(yes);
        var footer = new Border { Classes = { "footer" }, Child = buttons };
        DockPanel.SetDock(footer, Dock.Bottom);
        window.Content = new DockPanel { Children = { footer, panel } };
        return window;
    }

    internal static async Task<bool> ExportDiagnosticsAsync(Window owner, AppFault? fault = null)
    {
        using var destination = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = "TerrariaSplit-diagnostics-" + DateTime.Now.ToString("yyyyMMdd-HHmmss",
                System.Globalization.CultureInfo.InvariantCulture) + ".zip",
            DefaultExtension = "zip",
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType("ZIP") { Patterns = ["*.zip"] }]
        });
        if (destination is null) return false;
        if (destination.TryGetLocalPath() is not string path)
            throw new IOException("Select a local destination for the diagnostic archive.");
        await AppLog.Provider.ExportAsync(path, fault);
        return true;
    }

    // The shared finalization policy asks for a synchronous decision. Pump the
    // owner thread while the modal window is open instead of blocking its dispatcher.
    internal static bool Confirm(Window owner, string message, string yes, string no, string? title = null)
    {
        var frame = new DispatcherFrame();
        var dialog = Message(title ?? "TerrariaSplit", message, yes, no, showHeading: title is not null);
        dialog.Closed += (_, _) => frame.Continue = false;
        var result = dialog.ShowDialog<bool>(owner);
        if (!result.IsCompleted) Dispatcher.UIThread.PushFrame(frame);
        return result.IsCompletedSuccessfully && result.Result;
    }
}
