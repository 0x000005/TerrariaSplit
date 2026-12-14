using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using TerrariaSplit.Configuration;
using TerrariaSplit.Desktop;

internal static class PracticeInputChecks
{
    internal static void Run()
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("TERRARIA_SPLIT_ISOLATED_X11") != "1")
            throw new InvalidOperationException("Run this input test only on a new isolated Xvfb display.");
        var settings = AppSettingsDefaults.Create();
        for (int i = 0; i < 10; i++) settings.PracticeWorlds.Slots[i].Name = $"Fixture {i}";
        var owner = new Window { Title = "Practice test owner", Width = 480, Height = 400 };
        owner.Show();
        try
        {
            for (int i = 0; i < 10; i++) Select(((i + 1) % 10).ToString(), i);
            Select("End Return", 9);
            Select("Escape", null);
            Select("click", 2);
        }
        finally { owner.Close(); }

        void Select(string input, int? expected)
        {
            var picker = new PracticeWorldWindow(settings);
            var closed = picker.ShowDialog(owner);
            var frame = new DispatcherFrame();
            Exception? failure = null;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            var watch = Stopwatch.StartNew();
            bool sent = false;
            PixelPoint? movedTo = null;
            string geometry = "unmeasured";
            timer.Tick += (_, _) =>
            {
                try
                {
                    if (closed.IsCompleted) { frame.Continue = false; return; }
                    if (watch.Elapsed > TimeSpan.FromSeconds(4)) throw new TimeoutException(
                        $"No response to {input}; sent={sent}; active={picker.IsActive}; focus={picker.IsKeyboardFocusWithin}; {geometry}");
                    if (sent || !picker.IsActive || !picker.IsKeyboardFocusWithin) return;
                    var start = new ProcessStartInfo("xdotool") { UseShellExecute = false };
                    bool moving = false;
                    if (input == "click")
                    {
                        var button = picker.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "PracticeSlot3");
                        if (!button.IsArrangeValid || !button.IsEffectivelyVisible ||
                            button.Bounds.Width <= 0 || button.Bounds.Height <= 0) return;
                        var center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), picker);
                        if (center is not Point local || picker.TryGetPlatformHandle() is not { HandleDescriptor: "XID" } window)
                            return;
                        // The compositor can move a mapped dialog before Avalonia receives its new origin.
                        // Let X11 translate the client point. Click only on an actual pointer enter.
                        var point = PixelPoint.FromPoint(local, picker.RenderScaling);
                        moving = movedTo != point || !button.IsPointerOver;
                        geometry = $"xid={window.Handle}; picker={picker.Position}; slot={button.Bounds}; target={point}; hover={button.IsPointerOver}";
                        start.Arguments = moving ? $"mousemove --window {window.Handle} {point.X} {point.Y}" : "click 1";
                        movedTo = point;
                    }
                    else start.Arguments = "key " + input;
                    using var command = Process.Start(start) ?? throw new InvalidOperationException("Missing xdotool.");
                    if (!command.WaitForExit(1500) || command.ExitCode != 0) throw new InvalidOperationException("Input failed.");
                    sent = !moving;
                }
                catch (Exception ex) { failure = ex; frame.Continue = false; }
            };
            timer.Start();
            try { Dispatcher.UIThread.PushFrame(frame); }
            finally { timer.Stop(); if (!closed.IsCompleted) picker.Close(); }
            if (failure is not null) throw failure;
            string? wanted = expected is int index ? settings.PracticeWorlds.Slots[index].Name : null;
            if (!sent || picker.SelectedSlot?.Name != wanted) throw new InvalidOperationException($"Wrong selection for {input}.");
            Console.WriteLine($"PASS: immediate practice selector input {input} => {wanted ?? "canceled"}");
        }
    }
}
