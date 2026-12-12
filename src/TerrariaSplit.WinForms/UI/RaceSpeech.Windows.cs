using System.Speech.Synthesis;

namespace TerrariaSplit.UI;

internal sealed class WindowsRaceSpeechEngine : IRaceSpeechEngine
{
    public IReadOnlyList<RaceVoiceOption> GetInstalledVoices()
    {
        try
        {
            using var synthesizer = new SpeechSynthesizer();
            return synthesizer.GetInstalledVoices()
                .Where(static voice => voice.Enabled)
                .Select(static voice => new RaceVoiceOption(
                    voice.VoiceInfo.Name,
                    voice.VoiceInfo.Culture?.Name ?? string.Empty))
                .DistinctBy(static voice => voice.Name, StringComparer.OrdinalIgnoreCase)
                .OrderBy(static voice => voice.CultureName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(static voice => voice.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException)
        {
            return [];
        }
    }

    public async Task SpeakAsync(
        string text,
        RaceVoiceSettings settings,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var synthesizer = new SpeechSynthesizer
        {
            Volume = Math.Clamp(settings.Volume, 0, 100),
            Rate = ToSynthesizerRate(settings.SpeedPercent)
        };
        if (!string.IsNullOrWhiteSpace(settings.VoiceName) &&
            synthesizer.GetInstalledVoices().Any(voice =>
                voice.Enabled &&
                string.Equals(voice.VoiceInfo.Name, settings.VoiceName, StringComparison.OrdinalIgnoreCase)))
        {
            synthesizer.SelectVoice(settings.VoiceName);
        }

        synthesizer.SetOutputToDefaultAudioDevice();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<SpeakCompletedEventArgs>? completed = null;
        completed = (_, args) =>
        {
            if (args.Cancelled)
            {
                completion.TrySetCanceled(cancellationToken);
            }
            else if (args.Error is not null)
            {
                completion.TrySetException(args.Error);
            }
            else
            {
                completion.TrySetResult();
            }
        };
        synthesizer.SpeakCompleted += completed;
        using CancellationTokenRegistration registration = cancellationToken.Register(
            static state => ((SpeechSynthesizer)state!).SpeakAsyncCancelAll(),
            synthesizer);
        try
        {
            synthesizer.SpeakAsync(text);
            await completion.Task.ConfigureAwait(false);
        }
        finally
        {
            synthesizer.SpeakCompleted -= completed;
        }
    }

    internal static int ToSynthesizerRate(int speedPercent)
    {
        double multiplier = Math.Clamp(speedPercent, 50, 200) / 100d;
        return Math.Clamp((int)Math.Round(5d * Math.Log2(multiplier)), -10, 10);
    }
}
