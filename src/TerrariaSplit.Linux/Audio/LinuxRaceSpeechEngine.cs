using System.Globalization;
using TerrariaSplit.Configuration;

namespace TerrariaSplit.Linux.Audio;

public sealed record LinuxRaceVoiceOption(string Name, string CultureName, string DisplayName);

public sealed class LinuxRaceSpeechEngine : IDisposable
{
    private const int DefaultWordsPerMinute = 175;
    private readonly LinuxAudioProcessRunner processes = new();
    private bool disposed;

    public LinuxAudioAvailability Availability => LinuxAudioDiagnostics.Probe();

    public IReadOnlyList<LinuxRaceVoiceOption> GetInstalledVoices() =>
        GetInstalledVoicesAsync().GetAwaiter().GetResult();

    public async Task<IReadOnlyList<LinuxRaceVoiceOption>> GetInstalledVoicesAsync(
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        LinuxAudioAvailability availability = Availability;
        if (!availability.CanSpeak)
        {
            return [];
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        LinuxAudioProcessResult result;
        try
        {
            result = await processes.RunAsync(
                availability.SpeechExecutablePath!,
                ["--voices"],
                null,
                timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && !disposed)
        {
            throw new TimeoutException("Speech voice enumeration did not finish within three seconds.");
        }

        EnsureSuccess(result, "enumerate voices");
        return ParseVoices(result.StandardOutput);
    }

    public async Task SpeakAsync(
        string text,
        RaceVoiceSettings settings,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(settings);
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(text) || settings.Volume <= 0)
        {
            return;
        }

        LinuxAudioAvailability availability = Availability;
        if (!availability.CanSpeak)
        {
            throw new InvalidOperationException(availability.SpeechDiagnostic);
        }

        int wordsPerMinute = ToWordsPerMinute(settings.SpeedPercent);
        var arguments = new List<string>
        {
            "--stdin", "-b", "1",
            "-s", wordsPerMinute.ToString(CultureInfo.InvariantCulture),
            "-a", Math.Clamp(settings.Volume, 0, 100).ToString(CultureInfo.InvariantCulture)
        };
        if (!string.IsNullOrWhiteSpace(settings.VoiceName))
        {
            IReadOnlyList<LinuxRaceVoiceOption> voices = await GetInstalledVoicesAsync(cancellationToken).ConfigureAwait(false);
            LinuxRaceVoiceOption? selected = voices.FirstOrDefault(voice =>
                string.Equals(voice.Name, settings.VoiceName.Trim(), StringComparison.OrdinalIgnoreCase));
            if (selected is not null)
            {
                arguments.Add("-v");
                arguments.Add(selected.Name);
            }
        }

        LinuxAudioProcessResult result = await processes.RunAsync(
            availability.SpeechExecutablePath!,
            arguments,
            text,
            cancellationToken).ConfigureAwait(false);
        EnsureSuccess(result, "speak");
    }

    public Task PreviewAsync(
        RaceVoiceSettings settings,
        bool isChinese,
        CancellationToken cancellationToken = default) =>
        SpeakAsync(
            isChinese
                ? "玩家完成分段：月亮领主，用时一小时一分二秒。"
                : "Player completed split: Moon Lord. Time: one hour, one minute, two seconds.",
            settings,
            cancellationToken);

    public void StopAll() => processes.StopAll();

    public void Dispose()
    {
        disposed = true;
        processes.Dispose();
    }

    internal static int ToWordsPerMinute(int speedPercent) =>
        (int)Math.Round(DefaultWordsPerMinute * Math.Clamp(speedPercent, 50, 200) / 100d);

    internal static IReadOnlyList<LinuxRaceVoiceOption> ParseVoices(string output)
    {
        var voices = new List<LinuxRaceVoiceOption>();
        foreach (string line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] columns = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (columns.Length < 5 || !int.TryParse(columns[0], CultureInfo.InvariantCulture, out _))
            {
                continue;
            }

            string culture = columns[1];
            string label = columns[3].Replace('_', ' ');
            voices.Add(new LinuxRaceVoiceOption(columns[4], culture, $"{label} ({culture})"));
        }

        return voices
            .DistinctBy(static voice => voice.Name, StringComparer.OrdinalIgnoreCase)
            .OrderBy(static voice => voice.CultureName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static voice => voice.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static void EnsureSuccess(LinuxAudioProcessResult result, string operation)
    {
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Speech backend failed to {operation} (exit code {result.ExitCode}): {result.StandardError.Trim()}");
        }
    }
}
