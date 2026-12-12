using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace TerrariaSplit.Desktop.Overlay;

internal sealed class OverlayIconFrameSet : IDisposable
{
    private readonly IReadOnlyList<Bitmap> frames;
    private readonly IReadOnlyList<int> delays;
    private readonly long totalDurationMilliseconds;

    private OverlayIconFrameSet(IReadOnlyList<Bitmap> frames, IReadOnlyList<int> delays)
    {
        this.frames = frames;
        this.delays = delays;
        totalDurationMilliseconds = delays.Sum(delay => (long)delay);
    }

    public bool IsAnimated => frames.Count > 1;

    public Bitmap GetFrame(DateTime nowUtc) => frames[Locate(nowUtc).Index];

    public TimeSpan? GetNextFrameDelay(DateTime nowUtc) => IsAnimated ? TimeSpan.FromMilliseconds(Locate(nowUtc).Remaining) : null;

    public static OverlayIconFrameSet Decode(byte[] data, string iconKey)
    {
        if (data.Length >= 6 && data[0] == 'G' && data[1] == 'I' && data[2] == 'F')
        {
            using SKData encoded = SKData.CreateCopy(data);
            using SKCodec codec = SKCodec.Create(encoded) ?? throw new ArgumentException("The overlay GIF could not be decoded.");
            int count = codec.FrameCount;
            if (count > 1)
            {
                SKCodecFrameInfo[] metadata = codec.FrameInfo;
                var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                var decoded = new List<Bitmap>(count);
                var delays = new List<int>(count);
                try
                {
                    for (int index = 0; index < count; index++)
                    {
                        var bitmap = new WriteableBitmap(new PixelSize(info.Width, info.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
                        try
                        {
                            using ILockedFramebuffer target = bitmap.Lock();
                            // Let Skia restore and composite every prerequisite frame,
                            // including GIF RestorePrevious/RestoreBackground disposal.
                            SKCodecResult result = codec.GetPixels(info, target.Address, target.RowBytes, new SKCodecOptions(index, -1));
                            if (result != SKCodecResult.Success) throw new ArgumentException($"Overlay GIF frame decoding failed: {result}.");
                        }
                        catch
                        {
                            bitmap.Dispose();
                            throw;
                        }
                        decoded.Add(bitmap);
                        delays.Add(index < metadata.Length ? Math.Max(20, metadata[index].Duration) : 100);
                    }
                    return new OverlayIconFrameSet(decoded, delays);
                }
                catch
                {
                    foreach (Bitmap bitmap in decoded) bitmap.Dispose();
                    throw;
                }
            }
        }

        using var stream = new MemoryStream(data, writable: false);
        using var source = new Bitmap(stream);
        return new OverlayIconFrameSet([OverlayIconCache.GetFirstFrame(source, iconKey)], [100]);
    }

    public OverlayIconFrameSet Map(Func<Bitmap, Bitmap> transform)
    {
        var mapped = new List<Bitmap>(frames.Count);
        try
        {
            foreach (Bitmap bitmap in frames) mapped.Add(transform(bitmap));
            return new OverlayIconFrameSet(mapped, delays);
        }
        catch
        {
            foreach (Bitmap bitmap in mapped) bitmap.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        foreach (Bitmap bitmap in frames) bitmap.Dispose();
    }

    private (int Index, long Remaining) Locate(DateTime nowUtc)
    {
        if (!IsAnimated) return (0, 0);
        long elapsed = Math.Max(0, (long)(nowUtc.ToUniversalTime() - DateTime.UnixEpoch).TotalMilliseconds);
        long position = elapsed % totalDurationMilliseconds;
        long end = 0;
        for (int index = 0; index < frames.Count; index++)
        {
            end += delays[index];
            if (position < end) return (index, end - position);
        }
        return (frames.Count - 1, 1);
    }
}
