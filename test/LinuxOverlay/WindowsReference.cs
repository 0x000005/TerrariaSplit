using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Text.Json;
using TerrariaSplit.Application;
using TerrariaSplit.Configuration;
using TerrariaSplit.Domain;
using TerrariaSplit.Models;
using TerrariaSplit.UI;
using TerrariaSplit.UI.Rendering;

internal static class WindowsReference
{
    [STAThread]
    private static void Main(string[] args)
    {
        string output = Path.GetFullPath(args.Single());
        Directory.CreateDirectory(output);
        AppSettings settings = AppSettingsDefaults.Create();
        settings.Comparison.ReferenceSplitSets = [JsonSerializer.Deserialize<ReferenceSplitSet>(EmbeddedDefaults.ReferenceTimesWrJson)!];
        SettingsNormalizer.Normalize(settings);
        SplitStatusSnapshot[] statuses = SplitCatalog.Build(settings).Select(SplitStatusSnapshot.FromDefinition).ToArray();
        int reserved = SplitDisplayRows.GetReservedRowCount(settings, statuses);
        int visible = Math.Max(7, SplitDisplayRows.GetRequiredRowCount(settings, statuses, 0));
        int width = SplitLayoutCalculator.GetDefaultWindowWidth(settings);
        int height = Math.Max(SplitLayoutCalculator.GetDefaultWindowHeight(settings),
            SplitLayoutCalculator.GetMinimumWindowHeightForRows(settings, reserved, 9));
        height = OverlayCompositeLayoutCalculator.GetFittingHeight(width, height, settings, reserved, visible, 9);
        if (!OverlayCompositeLayoutCalculator.TryCreate(new Rectangle(0, 0, width, height), settings, reserved, visible, 9, out var layout))
            throw new InvalidOperationException("Default Windows overlay layout failed.");
        foreach (string category in new[] { "Bosses", "Items", "NPCs", "Biomes" })
        {
            string directory = Path.Combine(AppContext.BaseDirectory, "Assets", "Icons", category);
            foreach (string path in Directory.EnumerateFiles(directory))
                BossIconAssetRegistry.Shared.RegisterPackaged(category, Path.GetFileName(path), path, File.ReadAllBytes(path));
        }
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        bitmap.SetResolution(96, 96);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.Clear(Color.Transparent);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var resources = new OverlayRenderResources();
        var watch = new TerrariaWatchSnapshot(false, null, false, null, new TerrariaGameFacts(), default, false, "Fixture");
        var context = new OverlayRenderContext(settings, UiPalette.From(settings.Overlay.Colors), watch,
            statuses, 0, SplitTimerPhase.NotStarted, TimeSpan.Zero, layout.Layout, visible, false, null,
            new Dictionary<int, SegmentBestDeltaHighlight>(), DateTime.UnixEpoch,
            CheatFilterIndicator: CheatFilterIndicator.Resolve(settings.Automation.AutoCreate));
        OverlayRenderer.RenderStatus(graphics, context, resources);
        OverlayRenderer.RenderTimer(graphics, context, resources);
        bitmap.Save(Path.Combine(output, "windows-default.png"), ImageFormat.Png);
        Rectangle timer = layout.Layout.TimerRect;
        double timerCenterY = TimerInk.CenterY(bitmap.Width, timer.Top, timer.Bottom,
            (x, y) => bitmap.GetPixel(x, y) is { A: > 180, R: > 185, G: > 185, B: > 185 });
        SplitStatusSnapshot[] completed = statuses.ToArray();
        completed[0] = completed[0] with { Time = TimeSpan.FromSeconds(400), IsManuallyCompleted = true };
        var paused = context with { Statuses = completed, CurrentSplitIndex = 1, TimerPhase = SplitTimerPhase.Paused, TimerElapsed = TimeSpan.FromSeconds(420) };
        graphics.Clear(Color.Transparent);
        OverlayRenderer.RenderStatus(graphics, paused, resources);
        OverlayRenderer.RenderTimer(graphics, paused, resources);
        bitmap.Save(Path.Combine(output, "windows-paused-fixture.png"), ImageFormat.Png);
        SplitCompletionAnimation animation = SplitCompletionAnimationFactory.Create(settings, completed, 0, DateTime.UnixEpoch)!;
        SplitCompletionAnimationGeometry geometry = SplitCompletionAnimationRenderer.CaptureGeometry(graphics, context, resources);
        graphics.Clear(Color.Transparent);
        OverlayRenderer.RenderStatus(graphics, paused with { SplitCompletionAnimation = animation, NowUtc = DateTime.UnixEpoch.AddSeconds(1), CompletionGeometry = geometry }, resources);
        bitmap.Save(Path.Combine(output, "windows-animation-fixture.png"), ImageFormat.Png);
        double duration = SplitCompletionAnimationRenderer.GetAnimationDuration(settings).TotalSeconds;
        double[] moments = [-0.01, 0, 0.09, 0.18, 0.315, 0.45, 0.51, 0.70125, 0.8925, 1, duration - 0.6975, duration - 0.45, duration - 0.315, duration - 0.18, duration];
        File.WriteAllText(Path.Combine(output, "windows-layout.json"), JsonSerializer.Serialize(new
        {
            width, height, reserved, visible, timerCenterY,
            firstRow = Rect(layout.Layout.FirstRowRect), timer = Rect(layout.Layout.TimerRect), rowGap = layout.Layout.RowGap,
            rows = SplitDisplayRows.Build(settings, statuses, 0, visible).Select(row => new
            {
                row.StatusIndex, row.RowIndex, row.ConditionIndex,
                bounds = Rect(layout.Layout.GetRowRect(row.RowIndex)),
                columns = SplitListRenderer.GetColumnRects(settings, layout.Layout.GetRowRect(row.RowIndex)),
                statuses[row.StatusIndex].Definition.DisplayName
            }),
            fonts = new { settings.Overlay.Columns.Time.FontFamily, settings.Overlay.Columns.Time.FontSize,
                mainWidth = resources.MeasureStableTimerTextWidth(graphics, "00:00", resources.Fonts.GetColumnFont(settings.Overlay.Columns.Timer, 1), layout.Layout.TimerRect.Size) },
            scenarios = new[] { "scale25", "scale75", "scale100", "scale150", "scale300", "names", "noIcons", "onlyTime" }.Select(id => Scenario(id, settings, completed)),
            animation = new { bounds = Rect(geometry.Bounds), geometry.CenterX, duration,
                timeline = moments.Select(seconds => new { seconds,
                    listOpacity = SplitCompletionAnimationRenderer.GetListOpacity(TimeSpan.FromSeconds(seconds), TimeSpan.FromSeconds(duration)),
                    opacity = SplitCompletionAnimationRenderer.GetAnimationOpacity(TimeSpan.FromSeconds(seconds), TimeSpan.FromSeconds(duration)),
                    delta = SplitCompletionAnimationRenderer.GetDeltaMotion(TimeSpan.FromSeconds(seconds), TimeSpan.FromSeconds(duration), 16) }) }
        }, new JsonSerializerOptions { WriteIndented = true, IncludeFields = true }));
        Console.WriteLine($"Windows default overlay: {width}x{height}; {visible} visible / {reserved} reserved rows.");
    }

    private static object Rect(Rectangle rect) => new { rect.X, rect.Y, rect.Width, rect.Height };

    private static object Scenario(string id, AppSettings original, SplitStatusSnapshot[] statuses)
    {
        AppSettings settings = AppSettingsCloner.Clone(original);
        Configure(settings, id);
        int reserved = SplitDisplayRows.GetReservedRowCount(settings, statuses);
        int visible = Math.Max(7, SplitDisplayRows.GetRequiredRowCount(settings, statuses, 1));
        int width = SplitLayoutCalculator.GetDefaultWindowWidth(settings);
        int height = Math.Max(SplitLayoutCalculator.GetDefaultWindowHeight(settings), SplitLayoutCalculator.GetMinimumWindowHeightForRows(settings, reserved, 9));
        height = OverlayCompositeLayoutCalculator.GetFittingHeight(width, height, settings, reserved, visible, 9);
        if (!OverlayCompositeLayoutCalculator.TryCreate(new Rectangle(0, 0, width, height), settings, reserved, visible, 9, out var layout))
            throw new InvalidOperationException($"Windows scenario layout failed: {id}.");
        return new { id, width, height, firstRow = Rect(layout.Layout.FirstRowRect), timer = Rect(layout.Layout.TimerRect), rowGap = layout.Layout.RowGap,
            rows = SplitDisplayRows.Build(settings, statuses, 1, visible).Where(row => row.StatusIndex == 0).Select(row => new
            {
                row.RowIndex, bounds = Rect(layout.Layout.GetRowRect(row.RowIndex)),
                time = SplitListRenderer.GetColumnRects(settings, layout.Layout.GetRowRect(row.RowIndex)).Time is Rectangle time ? Rect(time) : null
            }) };
    }

    private static void Configure(AppSettings settings, string id)
    {
        if (id.StartsWith("scale", StringComparison.Ordinal)) settings.Overlay.Columns.ScalePercent = int.Parse(id[5..]);
        if (id == "names") settings.Overlay.Columns.Name.Show = settings.Overlay.Columns.AttachedName.Show = true;
        if (id is "noIcons" or "onlyTime") settings.Overlay.Columns.Icon.Show = settings.Overlay.Columns.AttachedIcon.Show = false;
        if (id == "onlyTime") settings.Overlay.Columns.Delta.Show = settings.Overlay.Columns.AttachedDelta.Show = false;
    }
}
