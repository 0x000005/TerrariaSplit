using System.Runtime.Versioning;

namespace TerrariaSplit.Linux.Audio;

public sealed record LinuxAudioAvailability(
    bool IsLinux,
    string? SoundBackend,
    string? SoundExecutablePath,
    string? SpeechExecutablePath)
{
    public bool CanPlaySounds => IsLinux && SoundExecutablePath is not null;
    public bool CanSpeak => IsLinux && SpeechExecutablePath is not null;

    public string SoundDiagnostic => !IsLinux
        ? "Native audio requires Linux."
        : CanPlaySounds
            ? $"Found {SoundBackend}: {SoundExecutablePath}. Audio device access is checked when playback starts."
            : "No WAV playback backend found. Install pipewire-bin (pw-play), pulseaudio-utils (paplay), or alsa-utils (aplay).";

    public string SpeechDiagnostic => !IsLinux
        ? "Native speech requires Linux."
        : CanSpeak
            ? $"Found speech backend: {SpeechExecutablePath}. Voice data and audio device access are checked when used."
            : "No speech backend found. Install espeak-ng and its voice data.";
}

public static class LinuxAudioDiagnostics
{
    public static LinuxAudioAvailability Probe()
    {
        if (!OperatingSystem.IsLinux())
        {
            return new LinuxAudioAvailability(false, null, null, null);
        }

        string? soundBackend = null;
        string? soundExecutable = null;
        foreach (string candidate in new[] { "pw-play", "paplay", "aplay" })
        {
            soundExecutable = FindExecutable(candidate);
            if (soundExecutable is not null)
            {
                soundBackend = candidate;
                break;
            }
        }

        return new LinuxAudioAvailability(
            true,
            soundBackend,
            soundExecutable,
            FindExecutable("espeak-ng") ?? FindExecutable("espeak"));
    }

    [SupportedOSPlatform("linux")]
    private static string? FindExecutable(string name)
    {
        string path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (string directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            // Do not execute a program from an implicit working-directory PATH entry.
            if (!Path.IsPathFullyQualified(directory))
            {
                continue;
            }

            string candidate = Path.Combine(directory, name);
            try
            {
                if (File.Exists(candidate) &&
                    (File.GetUnixFileMode(candidate) &
                        (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0)
                {
                    return candidate;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A later PATH directory may still contain a usable backend.
            }
        }

        return null;
    }
}
