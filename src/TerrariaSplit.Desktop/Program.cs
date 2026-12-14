using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using TerrariaSplit.Desktop.Runtime;
using TerrariaSplit.Desktop.Updating;

namespace TerrariaSplit.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (!OperatingSystem.IsLinux())
        {
            Console.Error.WriteLine("Use the Windows client on Windows.");
            return 1;
        }

        AppLog.Initialize(new AppLogOptions
        {
            MinimumLevel = AppLog.ParseLevel(Environment.GetEnvironmentVariable(AppLog.LevelEnvironmentVariable))
        });
        AppDomain.CurrentDomain.UnhandledException += (_, error) =>
            RecordFault(error.ExceptionObject as Exception ?? new Exception("Unknown unhandled exception."), "process");
        TaskScheduler.UnobservedTaskException += (_, error) =>
        {
            AppLog.Failure("App", "task.unobserved", "An unobserved task failed.", "Source: task scheduler", error.Exception);
            error.SetObserved();
        };
        try
        {
            if (LinuxApplicationUpdateCommandLine.TryRun(args, out int updateExitCode)) return updateExitCode;
            using var instance = Client.ClientLifetime.TryAcquire();
            if (instance is null) return 0;
            return AppBuilder.Configure<DesktopApp>().UsePlatformDetect()
                .StartWithClassicDesktopLifetime(args, ShutdownMode.OnMainWindowClose);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(RecordFault(ex, "main"));
            return 1;
        }
        finally { AppLog.Provider.Dispose(); }
    }

    internal static string RecordFault(Exception error, string source)
    {
        var fault = AppLog.Failure("App", "app.unhandled", "An unhandled exception occurred.", "Source: " + source, error);
        try { AppLog.Provider.FlushAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult(); }
        catch (TimeoutException) { }
        return fault.ToReport();
    }
}

internal sealed class DesktopApp : Avalonia.Application
{
    public override void Initialize()
    {
        ManagementTheme.Install(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            bool handlingError = false;
            Dispatcher.UIThread.UnhandledException += (_, error) =>
            {
                if (handlingError) return;
                handlingError = true;
                error.Handled = true;
                string report = Program.RecordFault(error.Exception, "ui-thread");
                var dialog = DesktopDialogs.Message("TerrariaSplit error", report, "OK");
                dialog.Closed += (_, _) => desktop.Shutdown(1);
                if (desktop.MainWindow is { IsVisible: true } owner) dialog.ShowDialog(owner);
                else dialog.Show();
            };
            desktop.MainWindow = new OverlayWindow(AppContextRuntimeDataPaths.Default);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
