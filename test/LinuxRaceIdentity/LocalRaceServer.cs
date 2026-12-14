using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using TerrariaSplit.Race.Server;

namespace TerrariaSplit.Tests.LinuxRaceIdentity;

internal sealed class LocalRaceServer : IAsyncDisposable
{
    private readonly Process process;
    private readonly Task standardOutput;
    private readonly Task standardError;

    private LocalRaceServer(Process process, string directory, string url)
    {
        this.process = process;
        Directory = directory;
        Url = url;
        standardOutput = CaptureAsync(process.StandardOutput, Path.Combine(directory, "server.stdout.log"));
        standardError = CaptureAsync(process.StandardError, Path.Combine(directory, "server.stderr.log"));
    }

    public string Directory { get; }
    public string Url { get; }

    public static async Task<LocalRaceServer> StartAsync(string directory, CancellationToken cancellationToken)
    {
        System.IO.Directory.CreateDirectory(directory);
        foreach (string source in System.IO.Directory.EnumerateFiles(AppContext.BaseDirectory))
        {
            if (source.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                source.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase) ||
                source.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(source, Path.Combine(directory, Path.GetFileName(source)));
            }
        }

        string serverName = Path.GetFileName(typeof(RaceHub).Assembly.Location);
        string testName = typeof(LocalRaceServer).Assembly.GetName().Name!;
        int port;
        var reservation = new TcpListener(IPAddress.Loopback, 0);
        reservation.Start();
        port = ((IPEndPoint)reservation.LocalEndpoint).Port;
        reservation.Stop();
        string url = $"http://127.0.0.1:{port}";
        var start = new ProcessStartInfo
        {
            FileName = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string argument in new[]
        {
            "exec", "--runtimeconfig", Path.Combine(directory, testName + ".runtimeconfig.json"),
            "--depsfile", Path.Combine(directory, testName + ".deps.json"),
            Path.Combine(directory, serverName), "--urls", url
        })
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["TERRARIA_SPLIT_LOG_LEVEL"] = "ERROR";
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        start.Environment["DOTNET_ENVIRONMENT"] = "Production";
        var process = Process.Start(start) ?? throw new InvalidOperationException("The isolated local Race server did not start.");
        var server = new LocalRaceServer(process, directory, url);
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(1) };
            using var readyTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            readyTimeout.CancelAfter(TimeSpan.FromSeconds(20));
            while (true)
            {
                readyTimeout.Token.ThrowIfCancellationRequested();
                if (process.HasExited)
                {
                    await Task.WhenAll(server.standardOutput, server.standardError);
                    throw new InvalidOperationException("The local Race server exited: " +
                        await File.ReadAllTextAsync(Path.Combine(directory, "server.stderr.log"), cancellationToken));
                }

                try
                {
                    using HttpResponseMessage response = await client.GetAsync(url, readyTimeout.Token);
                    if (response.IsSuccessStatusCode &&
                        await response.Content.ReadAsStringAsync(readyTimeout.Token) == "TerrariaSplit Race Server")
                    {
                        return server;
                    }
                }
                catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
                {
                }

                await Task.Delay(50, readyTimeout.Token);
            }
        }
        catch
        {
            await server.DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await process.WaitForExitAsync(timeout.Token);
        await Task.WhenAll(standardOutput, standardError).WaitAsync(timeout.Token);
        process.Dispose();
    }

    private static async Task CaptureAsync(StreamReader reader, string path)
    {
        await using var writer = new StreamWriter(path, append: false, new UTF8Encoding(false));
        while (await reader.ReadLineAsync() is string line)
        {
            await writer.WriteLineAsync(line);
            await writer.FlushAsync();
        }
    }
}

internal sealed class TcpFaultProxy : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource lifetime = new();
    private readonly ConcurrentDictionary<int, Connection> connections = new();
    private readonly ConcurrentBag<Task> relays = [];
    private readonly Uri upstream;
    private readonly Task accepting;
    private volatile Task? reconnectGate;
    private int nextId;

    public TcpFaultProxy(string upstreamUrl)
    {
        upstream = new Uri(upstreamUrl);
        if (!IPAddress.IsLoopback(IPAddress.Parse(upstream.Host)))
        {
            throw new InvalidOperationException("Race transport tests require an explicit loopback upstream.");
        }

        listener.Start();
        Url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        accepting = AcceptAsync();
    }

    public string Url { get; }

    public void HoldNewConnectionsUntil(Task release) => reconnectGate = release;

    public int DropConnections()
    {
        Connection[] current = connections.Values.ToArray();
        foreach (Connection connection in current)
        {
            connection.Dispose();
        }

        return current.Length;
    }

    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel();
        listener.Stop();
        DropConnections();
        await accepting;
        await Task.WhenAll(relays);
        lifetime.Dispose();
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                TcpClient client = await listener.AcceptTcpClientAsync(lifetime.Token);
                int id = Interlocked.Increment(ref nextId);
                var connection = new Connection(client);
                connections[id] = connection;
                relays.Add(RelayAsync(id, connection));
            }
        }
        catch (Exception exception) when (lifetime.IsCancellationRequested &&
            exception is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }
    }

    private async Task RelayAsync(int id, Connection connection)
    {
        try
        {
            if (reconnectGate is { } gate) await gate.WaitAsync(lifetime.Token);
            await connection.Upstream.ConnectAsync(upstream.Host, upstream.Port, lifetime.Token);
            Task forward = connection.Client.GetStream().CopyToAsync(connection.Upstream.GetStream(), lifetime.Token);
            Task backward = connection.Upstream.GetStream().CopyToAsync(connection.Client.GetStream(), lifetime.Token);
            await Task.WhenAny(forward, backward);
            connection.Dispose();
            await Task.WhenAll(forward, backward);
        }
        catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
        finally
        {
            connections.TryRemove(id, out _);
            connection.Dispose();
        }
    }

    private sealed class Connection(TcpClient client) : IDisposable
    {
        public TcpClient Client { get; } = client;
        public TcpClient Upstream { get; } = new();

        public void Dispose()
        {
            Client.Dispose();
            Upstream.Dispose();
        }
    }
}
