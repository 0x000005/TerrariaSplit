using Microsoft.Extensions.Logging;
using TerrariaSplit.Infrastructure;

namespace TerrariaSplit.Linux.Audio;

public sealed class LinuxSoundPlayerService(string? baseDirectory = null, Action<Exception>? reportFailure = null)
    : EventSoundPlayer(baseDirectory, reportFailure)
{
    private readonly LinuxAudioProcessRunner processes = new();
    private int unavailableReported;

    public LinuxAudioAvailability Availability => LinuxAudioDiagnostics.Probe();

    protected override async Task PlayFileAsync(string file, CancellationToken cancellationToken)
    {
        LinuxAudioAvailability availability = Availability;
        if (!availability.CanPlaySounds)
        {
            if (Interlocked.Exchange(ref unavailableReported, 1) == 0)
                AppLog.Event(LogLevel.Warning, "Audio", "audio.sound.backend-unavailable",
                    new { diagnostic = availability.SoundDiagnostic });
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        LinuxAudioProcessResult result = await processes.RunAsync(
            availability.SoundExecutablePath!, [file], null, cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw new InvalidOperationException(
                $"Sound backend {availability.SoundBackend} exited with code {result.ExitCode}: {result.StandardError.Trim()}");
    }

    protected override void DisposeBackend() => processes.Dispose();
}
