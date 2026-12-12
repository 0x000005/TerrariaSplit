using NAudio.Vorbis;
using NAudio.Wave;

namespace TerrariaSplit.UI;

internal sealed class SoundPlayerService : EventSoundPlayer
{
    internal static WaveStream OpenSound(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".ogg" => new VorbisWaveReader(path),
        ".wav" => new WaveFileReader(path),
        _ => new MediaFoundationReader(path)
    };

    protected override async Task PlayFileAsync(string file, CancellationToken cancellationToken)
    {
        using var source = OpenSound(file);
        using var output = new WasapiOut();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        output.PlaybackStopped += (_, args) =>
        {
            if (args.Exception is { } error) completion.TrySetException(error);
            else completion.TrySetResult();
        };
        output.Init(source);
        cancellationToken.ThrowIfCancellationRequested();
        output.Play();
        await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }
}
