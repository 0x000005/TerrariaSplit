using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using TerrariaSplit.Desktop.Management;
using TerrariaSplit.Configuration;
using TerrariaSplit.Localization;
using TerrariaSplit.Models;

internal static class Program
{
    private static int assertions;
    private static readonly string Output = Path.GetFullPath(Path.Combine("test", "Results", "LinuxVisualSettings"));

    [STAThread]
    private static int Main(string[] args)
    {
        if (!OperatingSystem.IsLinux() || !args.Contains("--virtual-display", StringComparer.Ordinal))
        {
            Console.Error.WriteLine("Run this UI smoke check inside an isolated Linux virtual display: xvfb-run -a dotnet run --project test/LinuxVisualSettings/TerrariaSplit.Linux.VisualSettings.Smoke.csproj --no-build -- --virtual-display");
            return 2;
        }
        Directory.CreateDirectory(Output);
        return AppBuilder.Configure<SmokeApp>().UsePlatformDetect().StartWithClassicDesktopLifetime(Array.Empty<string>());
    }

    private static async Task RunAsync(Window host)
    {
        foreach (string language in new[] { LanguageNames.English, LanguageNames.Chinese })
        {
            AppSettings settings = AppSettingsDefaults.Create();
            settings.General.Language = language;
            SettingsNormalizer.Normalize(settings);
            await TestColorInputAsync(host, settings);
            await TestPreviewsAsync(host, settings, language);
        }
        host.Content = null;
        Console.WriteLine($"PASS: {assertions} visual-settings assertions; English and Chinese.");
    }

    private static async Task TestColorInputAsync(Window host, AppSettings settings)
    {
        string stored = "#FFFFFF";
        string Expected(string english, string chinese) => LanguageNames.IsChinese(settings.General.Language) ? chinese : english;
        var editor = new ColorPickerInput(stored, value => stored = value, key => Localizer.Get(key, settings));
        host.Content = editor;
        await Task.Delay(150);
        TextBox text = editor.GetLogicalDescendants().OfType<TextBox>().Single();
        text.Text = "#80402010";
        await Task.Delay(30);
        Assert(editor.IsValid && stored == "#80402010", "exact ARGB input updates the draft");
        text.Text = "not a color";
        await Task.Delay(30);
        Assert(!editor.IsValid && stored == "#FFFFFF", "invalid color uses the same white fallback as WPF");
        text.Text = "LightGreen";
        await Task.Delay(30);
        Assert(editor.IsValid && stored == "#90EE90", "named colors use the shared canonical hex format");

        text.Text = "#80402010";
        await Task.Delay(30);
        Button choose = editor.GetLogicalDescendants().OfType<Button>()
            .Single(button => AutomationProperties.GetName(button) == Expected("Choose color", "选择颜色"));
        choose.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(150);
        var picker = host.OwnedWindows.OfType<Window>().Single();
        Assert(picker.IsVisible, "color button opens a modal chooser");
        NumericUpDown Channel(string english, string chinese) => picker.GetLogicalDescendants().OfType<NumericUpDown>()
            .Single(channel => AutomationProperties.GetName(channel) == Expected(english, chinese));
        Assert(Channel("Red", "红色").Value == 64 && Channel("Green", "绿色").Value == 32 &&
            Channel("Blue", "蓝色").Value == 16 && Channel("Alpha", "透明度").Value == 128,
            "opened chooser displays the text color as RGBA");
        using (RenderTargetBitmap image = Capture(picker)) image.Save(Path.Combine(Output, "color-picker-" + settings.General.Language + ".png"));
        Channel("Alpha", "透明度").Value = 0;
        await Task.Delay(30);
        Assert(stored == "#80402010", "changes remain pending before confirmation");
        picker.GetLogicalDescendants().OfType<Button>().Single(b => b.IsCancel)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(30);
        Assert(stored == "#80402010", "cancel preserves the original color");
        choose.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(150);
        picker = host.OwnedWindows.OfType<Window>().Single();
        Assert(Channel("Alpha", "透明度").Value == 128, "reopening reflects the original color");
        picker.GetLogicalDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == "#60CDFF")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert(stored == "#80402010", "selecting a preset still needs confirmation");
        picker.GetLogicalDescendants().OfType<Button>().Single(b => b.IsDefault)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(30);
        Assert(stored == "#60CDFF", "confirm commits the selected preset");
        host.Content = null;
        await Task.Delay(30);
    }

    private static async Task TestPreviewsAsync(Window host, AppSettings settings, string language)
    {
        foreach (AppearancePreviewKind kind in Enum.GetValues<AppearancePreviewKind>())
        {
            var preview = new AppearancePreview(settings, kind) { VerticalAlignment = VerticalAlignment.Top };
            host.Content = preview;
            await Task.Delay(150);
            using RenderTargetBitmap image = Capture(preview);
            image.Save(Path.Combine(Output, $"preview-{kind}-{language}.png"));
            Assert(CountForeground(image) > 100, "attached preview paints visible content: " + kind);
            host.Content = null;
            await Task.Delay(30);
        }

        var live = new AppearancePreview(settings, AppearancePreviewKind.Gradient) { VerticalAlignment = VerticalAlignment.Top };
        host.Content = live;
        await Task.Delay(150);
        using RenderTargetBitmap before = Capture(live);
        settings.Overlay.Colors.TimerAheadText = "#FF0000";
        await Task.Delay(150);
        using RenderTargetBitmap after = Capture(live);
        Assert(!ImageBytes(before).SequenceEqual(ImageBytes(after)), "draft color changes alter rendered preview without Apply");

        var animated = new AppearancePreview(settings, AppearancePreviewKind.Outline) { VerticalAlignment = VerticalAlignment.Top };
        bool detached = false;
        animated.DetachedFromVisualTree += (_, _) => detached = true;
        host.Content = animated;
        await Task.Delay(150);
        using RenderTargetBitmap firstFrame = Capture(animated);
        await Task.Delay(300);
        using RenderTargetBitmap nextFrame = Capture(animated);
        Assert(!ImageBytes(firstFrame).SequenceEqual(ImageBytes(nextFrame)), "attached outline animation advances with the UI lifecycle");
        host.Content = null;
        await Task.Delay(30);
        using RenderTargetBitmap detachedFrame = Capture(animated);
        await Task.Delay(300);
        using RenderTargetBitmap laterDetachedFrame = Capture(animated);
        Assert(detached && ImageBytes(detachedFrame).SequenceEqual(ImageBytes(laterDetachedFrame)),
            "removing the preview detaches it and freezes its animation");
    }

    private static RenderTargetBitmap Capture(Control control)
    {
        // RenderTargetBitmap retains the captured visual's parent-space offset.
        // Align captured content to the native test host's origin rather than its vertical center.
        if (control.Bounds.Position != default(Point) || control.Bounds.Width <= 0 || control.Bounds.Height <= 0)
            throw new InvalidOperationException($"Cannot capture {control.GetType().Name} at non-origin or empty bounds: {control.Bounds}.");
        control.InvalidateVisual();
        var image = new RenderTargetBitmap(new PixelSize(Math.Max(1, (int)Math.Ceiling(control.Bounds.Width)),
            Math.Max(1, (int)Math.Ceiling(control.Bounds.Height))));
        image.Render(control);
        return image;
    }

    private static byte[] ImageBytes(RenderTargetBitmap image)
    {
        using var stream = new MemoryStream();
        image.Save(stream);
        return stream.ToArray();
    }

    private static int CountForeground(RenderTargetBitmap image, PixelRect? region = null)
    {
        using var converted = new WriteableBitmap(image.PixelSize, image.Dpi, PixelFormat.Bgra8888, AlphaFormat.Premul);
        using ILockedFramebuffer frame = converted.Lock();
        image.CopyPixels(frame, AlphaFormat.Premul);
        var pixels = new byte[frame.RowBytes * frame.Size.Height];
        Marshal.Copy(frame.Address, pixels, 0, pixels.Length);
        PixelRect area = region ?? new PixelRect(8, 8, image.PixelSize.Width - 16, image.PixelSize.Height - 16);
        int count = 0;
        for (int y = area.Y; y < area.Bottom; y++)
            for (int x = area.X; x < area.Right; x++)
            {
                int offset = y * frame.RowBytes + x * 4;
                if (pixels[offset + 3] > 0 && (pixels[offset] > 40 || pixels[offset + 1] > 40 || pixels[offset + 2] > 40)) count++;
            }
        return count;
    }

    private static void Assert(bool value, string label)
    {
        if (!value) throw new InvalidOperationException("FAIL: " + label);
        assertions++;
        Console.WriteLine("PASS: " + label);
    }

    private sealed class SmokeApp : Avalonia.Application
    {
        public override void Initialize()
        {
            TerrariaSplit.Desktop.Theme.ManagementTheme.Install(this);
        }

        public override void OnFrameworkInitializationCompleted()
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                var host = new Window { Width = 640, Height = 480, ShowInTaskbar = false, ShowActivated = false, Title = "Visual settings smoke" };
                desktop.MainWindow = host;
                host.Opened += async (_, _) =>
                {
                    try
                    {
                        await RunAsync(host);
                        desktop.Shutdown(0);
                    }
                    catch (Exception exception)
                    {
                        Console.Error.WriteLine(exception);
                        desktop.Shutdown(1);
                    }
                };
            }
            base.OnFrameworkInitializationCompleted();
        }
    }
}
