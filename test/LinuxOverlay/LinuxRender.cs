global using TerrariaSplit.Configuration;
global using TerrariaSplit.Domain;
global using TerrariaSplit.Domain.Formatting;
global using TerrariaSplit.Models;
using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using TerrariaSplit.Application;
using TerrariaSplit.Desktop.Overlay;

internal static class LinuxRender
{
    [STAThread]
    private static int Main(string[] args)
    {
        AppBuilder.Configure<Avalonia.Application>().UsePlatformDetect().SetupWithoutStarting();
        string output = Path.GetFullPath(args.Single());
        Directory.CreateDirectory(output);
        AppSettings settings = AppSettingsDefaults.Create();
        settings.Comparison.ReferenceSplitSets = [JsonSerializer.Deserialize<ReferenceSplitSet>(EmbeddedDefaults.ReferenceTimesWrJson)!];
        SettingsNormalizer.Normalize(settings);
        RuntimeRunSnapshot state = RuntimeRunSnapshot.FromDefinitions(SplitCatalog.Build(settings));
        using var control = new TimerOverlayControl();
        var missingIcons = new List<string>();
        control.IconLoadFailed += (path, _) => missingIcons.Add(path);
        control.SetSettings(settings);
        control.SetState(state);
        Render(control, "linux-default.png");
        Assert(missingIcons.Count == 0, "All default route icons must load.");
        OverlayLayout layout = OverlayLayout.Create(settings, state.Statuses, 0, false);
        using var reference = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "windows-layout.json")));
        JsonElement root = reference.RootElement;
        Assert(layout.Size.Width == root.GetProperty("width").GetInt32(), "Default width must match Windows.");
        Assert(layout.Size.Height == root.GetProperty("height").GetInt32(), "Default height must match Windows.");
        AssertRect(layout.FirstRow, root.GetProperty("firstRow"));
        AssertRect(layout.Timer, root.GetProperty("timer"));
        double windowsCenterY = root.GetProperty("timerCenterY").GetDouble();
        double timerCenterY;
        using (var image = SkiaSharp.SKBitmap.Decode(Path.Combine(output, "linux-default.png")))
        {
            timerCenterY = TimerInk.CenterY(image.Width, (int)layout.Timer.Top, (int)layout.Timer.Bottom,
                (x, y) => image.GetPixel(x, y) is { Alpha: > 180, Red: > 185, Green: > 185, Blue: > 185 });
        }
        Assert(Math.Abs(timerCenterY - windowsCenterY) <= 2,
            $"Rendered timer center differs: Linux={timerCenterY}, Windows={windowsCenterY}.");
        Assert(layout.RowGap == root.GetProperty("rowGap").GetInt32(), "Row gap must match Windows.");
        foreach (var row in root.GetProperty("rows").EnumerateArray())
        {
            int index = row.GetProperty("RowIndex").GetInt32();
            Rect bounds = layout.Row(index);
            AssertRect(bounds, row.GetProperty("bounds"));
            Assert(control.HitTestSplit(bounds.Center) == row.GetProperty("StatusIndex").GetInt32(), "Row hit testing must use the painted layout.");
        }
        control.SetMouseClickThrough(true);
        Render(control, "linux-click-through.png");
        control.SetMouseClickThrough(false);
        var completed = state.Statuses.ToArray();
        completed[0] = completed[0] with { Time = TimeSpan.FromSeconds(400), IsManuallyCompleted = true };
        var paused = state with { Statuses = completed, CurrentSplitIndex = 1,
            TimerState = new SplitTimerState(SplitTimerPhase.Paused, TimeSpan.FromSeconds(420), 0) };
        settings.Overlay.ShowSplitCompletionAnimation = false;
        control.SetSettings(settings);
        control.SetState(paused);
        Render(control, "linux-paused-fixture.png");
        Assert(control.HitTestCompletedSplitTime(new Point(400, layout.Row(4).Center.Y)) == 0,
            "Completed split time must remain editable inside its Windows column.");
        int scenarioCount = 0;
        foreach (JsonElement scenario in root.GetProperty("scenarios").EnumerateArray())
        {
            AppSettings variant = AppSettingsCloner.Clone(settings);
            string id = scenario.GetProperty("id").GetString()!;
            if (id.StartsWith("scale", StringComparison.Ordinal)) variant.Overlay.Columns.ScalePercent = int.Parse(id[5..]);
            if (id == "names") variant.Overlay.Columns.Name.Show = variant.Overlay.Columns.AttachedName.Show = true;
            if (id is "noIcons" or "onlyTime") variant.Overlay.Columns.Icon.Show = variant.Overlay.Columns.AttachedIcon.Show = false;
            if (id == "onlyTime") variant.Overlay.Columns.Delta.Show = variant.Overlay.Columns.AttachedDelta.Show = false;
            OverlayLayout candidate = OverlayLayout.Create(variant, completed, 1, false);
            Assert(candidate.Size.Width == scenario.GetProperty("width").GetInt32() && candidate.Size.Height == scenario.GetProperty("height").GetInt32(), $"Scenario size differs: {id}.");
            AssertRect(candidate.FirstRow, scenario.GetProperty("firstRow"));
            AssertRect(candidate.Timer, scenario.GetProperty("timer"));
            using var hitTest = new TimerOverlayControl();
            hitTest.SetSettings(variant);
            hitTest.SetState(paused);
            hitTest.Measure(candidate.Size);
            hitTest.Arrange(new Rect(candidate.Size));
            foreach (JsonElement row in scenario.GetProperty("rows").EnumerateArray())
            {
                Rect bounds = candidate.Row(row.GetProperty("RowIndex").GetInt32());
                JsonElement time = row.GetProperty("time");
                if (time.ValueKind == JsonValueKind.Null) continue;
                double left = time.GetProperty("X").GetDouble();
                double right = left + time.GetProperty("Width").GetDouble();
                Assert(hitTest.HitTestCompletedSplitTime(new Point(left, bounds.Center.Y)) == 0, $"Time column left edge differs: {id}.");
                Assert(hitTest.HitTestCompletedSplitTime(new Point(right - 0.1, bounds.Center.Y)) == 0, $"Time column right edge differs: {id}.");
                Assert(hitTest.HitTestCompletedSplitTime(new Point(left - 0.1, bounds.Center.Y)) is null, $"Time column includes left gutter: {id}.");
                Assert(hitTest.HitTestCompletedSplitTime(new Point(right, bounds.Center.Y)) is null, $"Time column includes right gutter: {id}.");
            }
            scenarioCount++;
        }
        var animationData = root.GetProperty("animation");
        double duration = animationData.GetProperty("duration").GetDouble();
        foreach (JsonElement moment in animationData.GetProperty("timeline").EnumerateArray())
        {
            double seconds = moment.GetProperty("seconds").GetDouble();
            Close(OverlayCompletionAnimation.ListOpacityAt(seconds, duration), moment.GetProperty("listOpacity").GetDouble());
            Close(OverlayCompletionAnimation.OpacityAt(seconds, duration), moment.GetProperty("opacity").GetDouble());
            (double offset, double alpha) = OverlayCompletionAnimation.DeltaMotionAt(seconds, duration, 16);
            Close(offset, moment.GetProperty("delta").GetProperty("OffsetX").GetDouble());
            Close(alpha, moment.GetProperty("delta").GetProperty("Opacity").GetDouble());
        }
        AppSettings large = AppSettingsCloner.Clone(settings);
        large.Overlay.Columns.ScalePercent = 300;
        var longRoute = Enumerable.Repeat(completed[0], 80).ToArray();
        OverlayLayout tall = OverlayLayout.Create(large, longRoute, 0, false);
        Assert(tall.Timer.Bottom <= tall.Size.Height && tall.Size.Height > 10000,
            "A long route must retain space for the timer before cropping the transparent margin.");
        using var preview = new CompletionPreview(settings, paused, animationData);
        preview.Measure(layout.Size);
        preview.Arrange(new Rect(layout.Size));
        using (var animationImage = new RenderTargetBitmap(PixelSize.FromSize(layout.Size, 1), new Vector(96, 96)))
        {
            animationImage.Render(preview);
            animationImage.Save(Path.Combine(output, "linux-animation-fixture.png"));
        }
        for (int index = 0; index < 20; index++) RenderFrame(control);
        control.SetState(paused with { TimerState = new SplitTimerState(SplitTimerPhase.Running, TimeSpan.FromSeconds(420), Stopwatch.GetTimestamp()) });
        const int samples = 250;
        var timings = new double[samples];
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        for (int index = 0; index < samples; index++)
        {
            long started = Stopwatch.GetTimestamp();
            RenderFrame(control);
            timings[index] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        }
        long allocation = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Array.Sort(timings);
        File.WriteAllText(Path.Combine(output, "linux-render-metrics.json"), JsonSerializer.Serialize(new
        {
            environment = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            isolation = "Offscreen RenderTargetBitmap only; no top-level windows, game observation, saves, or session writes.",
            fixture = "Embedded default route and WR; paused fixture is explicitly synthetic, not observed gameplay.",
            layout = new { width = layout.Size.Width, height = layout.Size.Height, layout.RowGap, layout.VisibleRows },
            font = new Typeface(new OverlayTextRenderer().ResolveFamily(settings.Overlay.Columns.Time.FontFamily), weight: FontWeight.Bold).GlyphTypeface.FamilyName,
            timerMainWidth = new OverlayTextRenderer().MeasureTimerWidth("00:00", settings.Overlay.Columns.Timer, 1),
            windowsTimerMainWidth = root.GetProperty("fonts").GetProperty("mainWidth").GetDouble(),
            timerCenterY, windowsCenterY, geometryScenarios = scenarioCount,
            render = new { samples, meanMilliseconds = timings.Average(), p95Milliseconds = timings[(int)(samples * 0.95) - 1],
                maxMilliseconds = timings[^1], allocatedBytesPerFrame = allocation / samples,
                scope = "Offscreen render including new render target allocation; not physical presentation or gameplay latency." },
            assertions = "Default composite size, first row, timer bounds, row gap, visible row bounds, hit testing, and Windows completion animation timeline passed."
        }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"PASS: Windows geometry parity; offscreen mean {timings.Average():F2} ms, p95 {timings[(int)(samples * 0.95) - 1]:F2} ms.");
        return 0;

        void Render(TimerOverlayControl target, string name)
        {
            Size size = target.PreferredSize;
            target.Measure(size);
            target.Arrange(new Rect(size));
            using var bitmap = new RenderTargetBitmap(PixelSize.FromSize(size, 1), new Vector(96, 96));
            bitmap.Render(target);
            bitmap.Save(Path.Combine(output, name));
        }
    }

    private static void RenderFrame(TimerOverlayControl control)
    {
        using var bitmap = new RenderTargetBitmap(PixelSize.FromSize(control.PreferredSize, 1), new Vector(96, 96));
        bitmap.Render(control);
    }

    private static void AssertRect(Rect actual, JsonElement expected) => Assert(
        actual.X == expected.GetProperty("X").GetDouble() && actual.Y == expected.GetProperty("Y").GetDouble() &&
        actual.Width == expected.GetProperty("Width").GetDouble() && actual.Height == expected.GetProperty("Height").GetDouble(),
        $"Layout bounds differ: {actual} versus {expected}.");

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Close(double actual, double expected) => Assert(Math.Abs(actual - expected) < 0.00001, $"Animation timing differs: {actual} versus {expected}.");

    private sealed class CompletionPreview : Control, IDisposable
    {
        private readonly AppSettings settings;
        private readonly OverlayCompletionAnimation animation;
        private readonly OverlayTextRenderer text = new();
        private readonly OverlayIconCache icons = new();
        private readonly double center;
        public CompletionPreview(AppSettings settings, RuntimeRunSnapshot current, JsonElement reference)
        {
            this.settings = settings;
            RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.None);
            JsonElement bounds = reference.GetProperty("bounds");
            var area = new Rect(bounds.GetProperty("X").GetDouble(), bounds.GetProperty("Y").GetDouble(), bounds.GetProperty("Width").GetDouble(), bounds.GetProperty("Height").GetDouble());
            // The geometry fixture freezes Windows' actual anchor, isolating the
            // animation renderer from platform font advance differences.
            center = reference.GetProperty("CenterX").GetDouble();
            var model = TerrariaSplit.UI.Rendering.SplitCompletionAnimationFactory.Create(settings, current.Statuses, 0, DateTime.UnixEpoch)
                ?? throw new InvalidOperationException("The completed split must produce an animation.");
            animation = new OverlayCompletionAnimation(settings, model, area, 1, () => 1);
            icons.Prepare(current.Statuses, settings);
        }
        public override void Render(DrawingContext context) => animation.Render(context, settings, text, icons, animation.Bounds, center, 1);
        public void Dispose() => icons.Dispose();
    }
}
