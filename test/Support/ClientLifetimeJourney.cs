using System.Diagnostics;
using System.Reflection;
using TerrariaSplit.Client;

internal static class ClientLifetimeJourney
{
    internal static int Probe(string name)
    {
        using var instance = ClientLifetime.TryAcquire(name);
        return instance is null ? 17 : 0;
    }

    internal static async Task Run(CancellationToken token)
    {
        var name = "TerrariaSplit.Tests." + Guid.NewGuid().ToString("N");
        async Task Expect(int expected)
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
            if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(Assembly.GetEntryAssembly()!.Location);
            start.ArgumentList.Add("--instance-probe");
            start.ArgumentList.Add(name);
            using var child = Process.Start(start)!;
            await child.WaitForExitAsync(token).ConfigureAwait(false);
            if (child.ExitCode != expected) throw new InvalidOperationException($"Instance probe: expected {expected}, got {child.ExitCode}.");
        }

        using (var first = ClientLifetime.TryAcquire(name) ?? throw new InvalidOperationException("Initial lock failed."))
            await Expect(17).ConfigureAwait(false);
        await Expect(0).ConfigureAwait(false);

        var events = new List<string>();
        await ClientLifetime.CloseAsync(() => Task.FromCanceled(new CancellationToken(true)),
            () => { events.Add("save"); return Task.CompletedTask; },
            new Resource(() => events.Add("pool")), new Resource(() => events.Add("race")));
        if (!events.SequenceEqual(["save", "pool", "race"]))
            throw new InvalidOperationException("Shutdown skipped persistence or stopped services too early.");
    }

    private sealed class Resource(Action close) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() { close(); return ValueTask.CompletedTask; }
    }
}
