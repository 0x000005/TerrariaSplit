using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using TerrariaSplit.Configuration;
using TerrariaSplit.Models;
using TerrariaSplit.UI.Rendering;

namespace TerrariaSplit.Desktop.Overlay;

/// <summary>Owns decoded image resources; file access occurs while preparing a snapshot, not while painting.</summary>
internal sealed class OverlayIconCache : IDisposable
{
    private readonly Dictionary<string, IconFrames?> images = new(StringComparer.Ordinal);

    public Action<string, Exception>? LoadFailed { get; set; }
    public DateTime? NextAnimationFrameUtc { get; private set; }

    public void BeginRenderFrame() => NextAnimationFrameUtc = null;

    public void Prepare(IReadOnlyList<SplitStatusSnapshot> statuses, AppSettings settings, bool prepareLighting = true)
    {
        foreach (SplitStatusSnapshot status in statuses)
        {
            for (int index = 0; index < status.Definition.IconFileNames.Count; index++)
            {
                string fileName = status.Definition.IconFileNames[index];
                string iconKey = OverlayIconSelection.Key(status.Definition, index);
                string key = GetKey(fileName, iconKey);
                if (images.ContainsKey(key))
                {
                    continue;
                }

                IconFrames? prepared = null;
                try
                {
                    string? path = Client.OverlayIconFiles.Resolve(fileName, iconKey, out _);
                    if (path is null)
                    {
                        images[key] = null;
                        LoadFailed?.Invoke(fileName, new FileNotFoundException("Overlay icon was not found.", fileName));
                        continue;
                    }

                    OverlayIconFrameSet original = OverlayIconFrameSet.Decode(File.ReadAllBytes(path), iconKey);
                    int gray = settings.Overlay.UndefeatedIconGrayscalePercent;
                    int brightness = settings.Overlay.UndefeatedIconBrightnessPercent;
                    prepared = new IconFrames(original,
                        () => original.Map(frame => Transform(frame, gray, brightness)),
                        () => original.Map(frame => Transform(frame,
                            Math.Max(0, gray - settings.Overlay.CurrentBossIconGrayscaleWeakenPercent),
                            Math.Min(100, brightness + settings.Overlay.CurrentBossIconBrightnessBoostPercent))));
                    if (prepareLighting) prepared.PrepareLighting();
                    images[key] = prepared;
                    prepared = null;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    prepared?.Dispose();
                    images[key] = null;
                    LoadFailed?.Invoke(fileName, exception);
                }
            }
        }
    }

    public Bitmap? Get(SplitDefinition definition, int index, bool lit, bool current, DateTime? nowUtc = null)
    {
        OverlayIconFrameSet? frames = GetFrames(definition, index, lit, current);
        if (frames is null) return null;
        DateTime now = nowUtc ?? DateTime.UtcNow;
        if (frames.GetNextFrameDelay(now) is TimeSpan delay)
        {
            DateTime next = now + delay;
            if (!NextAnimationFrameUtc.HasValue || next < NextAnimationFrameUtc.Value) NextAnimationFrameUtc = next;
        }
        return frames.GetFrame(now);
    }

    internal OverlayIconFrameSet? GetFrames(SplitDefinition definition, int index, bool lit, bool current)
    {
        string key = OverlayIconSelection.Key(definition, index);
        if (!images.TryGetValue(GetKey(definition.IconFileNames[index], key), out IconFrames? image) || image is null)
        {
            return null;
        }

        return lit ? image.Original : current ? image.Current.Value : image.Pending.Value;
    }

    public void Clear()
    {
        foreach (IconFrames? image in images.Values)
        {
            image?.Dispose();
        }

        images.Clear();
        NextAnimationFrameUtc = null;
    }

    public void Dispose() => Clear();

    private static string GetKey(string fileName, string iconKey) => fileName + "\u001f" + iconKey;

    internal static Bitmap GetFirstFrame(Bitmap source, string iconKey)
    {
        int height = source.PixelSize.Height;
        if (SplitCatalog.TryParseItemTargetId(iconKey, out int itemId) &&
            ItemIconAnimationCatalog.TryGetAnimation(itemId, out ItemIconAnimation animation) &&
            height % animation.FrameCount == 0 && height / animation.FrameCount > 2)
        {
            height = height / animation.FrameCount - 2;
        }

        int width = source.PixelSize.Width;
        using var converted = new WriteableBitmap(source.PixelSize, source.Dpi, PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (ILockedFramebuffer frame = converted.Lock())
        {
            source.CopyPixels(frame, AlphaFormat.Premul);
        }

        var output = new WriteableBitmap(new PixelSize(width, height), source.Dpi, PixelFormat.Bgra8888, AlphaFormat.Premul);
        using ILockedFramebuffer outputFrame = output.Lock();
        converted.CopyPixels(new PixelRect(0, 0, width, height), outputFrame.Address, outputFrame.RowBytes * height, outputFrame.RowBytes);
        return output;
    }

    private static Bitmap Transform(Bitmap source, int grayscalePercent, int brightnessPercent)
    {
        var output = new WriteableBitmap(source.PixelSize, source.Dpi, PixelFormat.Bgra8888, AlphaFormat.Premul);
        using ILockedFramebuffer frame = output.Lock();
        int byteCount = frame.RowBytes * frame.Size.Height;
        source.CopyPixels(new PixelRect(source.PixelSize), frame.Address, byteCount, frame.RowBytes);
        var pixels = new byte[byteCount];
        Marshal.Copy(frame.Address, pixels, 0, pixels.Length);
        double grayAmount = Math.Clamp(grayscalePercent / 100d, 0, 1);
        double brightness = Math.Clamp(brightnessPercent / 100d, 0, 1);
        for (int y = 0; y < frame.Size.Height; y++)
        {
            for (int x = 0; x < frame.Size.Width; x++)
            {
                int offset = y * frame.RowBytes + x * 4;
                double gray = Math.Round(pixels[offset] * 0.114 + pixels[offset + 1] * 0.587 + pixels[offset + 2] * 0.299);
                for (int component = 0; component < 3; component++)
                {
                    pixels[offset + component] = (byte)Math.Clamp(Math.Round(
                        Math.Round(pixels[offset + component] * (1 - grayAmount) + gray * grayAmount) * brightness), 0, 255);
                }
            }
        }

        Marshal.Copy(pixels, 0, frame.Address, pixels.Length);
        return output;
    }

    private sealed class IconFrames(OverlayIconFrameSet original, Func<OverlayIconFrameSet> pending, Func<OverlayIconFrameSet> current) : IDisposable
    {
        public OverlayIconFrameSet Original { get; } = original;
        public Lazy<OverlayIconFrameSet> Pending { get; } = new(pending);
        public Lazy<OverlayIconFrameSet> Current { get; } = new(current);

        public void PrepareLighting()
        {
            _ = Pending.Value;
            _ = Current.Value;
        }

        public void Dispose()
        {
            Original.Dispose();
            if (Pending.IsValueCreated) Pending.Value.Dispose();
            if (Current.IsValueCreated) Current.Value.Dispose();
        }
    }
}
