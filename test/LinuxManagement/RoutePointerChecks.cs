using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using TerrariaSplit.Configuration;
using TerrariaSplit.Desktop.Management;
using TerrariaSplit.Infrastructure;
using TerrariaSplit.Models;

internal static partial class Program
{
    private static void TestPointerReordering()
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("TERRARIA_SPLIT_ISOLATED_X11") != "1")
            throw new InvalidOperationException("Run this test on an isolated X11 display.");
        AppSettings settings = AppSettingsDefaults.Create();
        var bosses = SplitCatalog.Targets.Where(t => t.Kind == SplitTargetKind.Boss).Take(3).ToArray();
        settings.Route.ActiveRouteId = string.Empty;
        settings.Route.Presets = [];
        settings.Route.SplitRoute = Enumerable.Range(0, 3).Select(index => new SplitRouteEntry
        {
            Id = $"entry-{index}", DisplayName = $"Group {index}", Enabled = true,
            Condition = SplitCondition.All(bosses.Select(b => SplitCondition.Fact(b.FactKey)).ToList())
        }).ToList();
        RoutePresetService.CaptureActive(settings.Route);
        AppSettings? applied = null;
        var window = new SettingsWindow(settings, snapshot => { applied = snapshot; return OperationResult.Success(); });
        Find<ListBox>(window, "SettingsNavigation").SelectedIndex = 1;
        var groups = Find<ListBox>(window, "RouteEntries");
        var conditions = Find<ListBox>(window, "ConditionList");
        var frame = new DispatcherFrame();
        Exception? failure = null;
        window.Show();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                await Task.Delay(300);
                await Drag(groups, 0, groups, 2);
                Assert(groups.SelectedIndex == 2, "quick group drag selects the moved entry");
                await Drag(conditions, 0, conditions, 2);
                Assert(conditions.SelectedIndex == 2, "quick condition drag selects the moved condition");
                Click(window, "ApplySettings");
                Assert(applied?.Route.SplitRoute[2].Id == "entry-0", "group drag persists");
                Assert(applied!.Route.SplitRoute[2].Condition.GetFactConditions().Last().FactKey == bosses[0].FactKey,
                    "condition drag persists");
                await Drag(groups, 1, groups, 0, gradual: true);
                Assert(groups.SelectedIndex == 0 && Find<TextBox>(window, "SplitName").Text == "Group 2",
                    "drag an unselected group upward");
                await Drag(conditions, 2, conditions, 0);
                Assert(conditions.SelectedIndex == 0, "drag an unselected condition upward");
                await Drag(groups, 0, groups, 2, cancel: true);
                Assert(window.IsVisible && groups.SelectedIndex == 0, "Escape cancels the drag, not the settings window");
                await Drag(groups, 0, conditions, 2, gradual: true);
                Click(window, "ApplySettings");
                Assert(applied.Route.SplitRoute[0].Id == "entry-2" &&
                    applied.Route.SplitRoute[0].Condition.GetFactConditions().First().FactKey == bosses[2].FactKey,
                    "moving outside the list cancels without changing either list");
            }
            catch (Exception ex) { failure = ex; }
            finally { window.Close(); frame.Continue = false; }
        });
        Dispatcher.UIThread.PushFrame(frame);
        if (failure is not null) throw failure;
    }

    private static async Task Drag(ListBox source, int from, ListBox target, int to, bool gradual = false, bool cancel = false)
    {
        static PixelPoint PointInRow(ListBox list, int index, double fraction)
        {
            var row = list.ContainerFromIndex(index) ?? throw new InvalidOperationException("Row is not visible.");
            return row.PointToScreen(new Point(row.Bounds.Width / 2, row.Bounds.Height * fraction));
        }
        var start = PointInRow(source, from, 0.5);
        var end = PointInRow(target, to, from < to ? 0.8 : 0.2);
        using var input = Process.Start(new ProcessStartInfo("xdotool",
            $"mousemove {start.X} {start.Y} sleep 0.06 mousedown 1 sleep 0.08 " +
            (gradual ? $"mousemove {start.X + 12} {start.Y} sleep 0.06 " : "") +
            $"mousemove {end.X} {end.Y} sleep 0.12 " + (cancel ? "key Escape " : "") + "mouseup 1")
            { UseShellExecute = false }) ?? throw new InvalidOperationException("Missing xdotool.");
        await input.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        if (input.ExitCode != 0) throw new InvalidOperationException("Pointer input failed.");
        await Task.Delay(150);
    }
}
