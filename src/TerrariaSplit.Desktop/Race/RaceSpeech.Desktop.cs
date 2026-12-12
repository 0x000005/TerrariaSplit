using TerrariaSplit.Linux.Audio;

namespace TerrariaSplit.UI;

internal sealed class DesktopRaceSpeechEngine : IRaceSpeechEngine, IDisposable
{
    private readonly LinuxRaceSpeechEngine engine = new();

    public IReadOnlyList<RaceVoiceOption> GetInstalledVoices()
    {
        return engine.GetInstalledVoices()
            .Select(static voice => new RaceVoiceOption(voice.Name, voice.CultureName))
            .ToArray();
    }

    public Task SpeakAsync(string text, RaceVoiceSettings settings, CancellationToken cancellationToken)
    {
        return engine.SpeakAsync(text, settings, cancellationToken);
    }

    public void Dispose()
    {
        engine.Dispose();
    }
}
