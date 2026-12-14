namespace TerrariaSplit.Client;

internal static class ClientLifetime
{
    // The handle exists for the lifetime of the desktop process. A helper must
    // still be able to wait for the old process while it is applying an update.
    internal static Mutex? TryAcquire(string name = "TerrariaSplit.Desktop")
    {
        var handle = new Mutex(false, name,
            new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = false }, out bool created);
        if (created) return handle;
        handle.Dispose();
        return null;
    }

    // Keep the owner synchronization context: finalization may prompt for a PB.
    // A failed automation task must not skip persistence or any later cleanup.
    internal static async Task CloseAsync(Func<Task> stopAutomation, Func<Task> finalize,
        params IAsyncDisposable[] services)
    {
        try { await stopAutomation(); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Report("Stopping automation", ex); }

        try { await finalize(); }
        catch (Exception ex) { Report("Saving the last run", ex); }

        foreach (var service in services)
        {
            try { await service.DisposeAsync(); }
            catch (Exception ex) { Report($"Stopping {service.GetType().Name}", ex); }
        }
    }

    private static void Report(string stage, Exception error) =>
        AppLog.Failure("App", "app.shutdown.failed", "Desktop shutdown step failed.", stage, error);
}
