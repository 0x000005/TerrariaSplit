using System.Drawing;
using TerrariaSplit.Linux.Foreground;
using TerrariaSplit.Terraria.Automation;

internal static class MenuObservationChecks
{
    private enum Change { TornRead, NewButton, SeedArrived, AlwaysMoving, InvalidSelection, ExactHover, ChildHover }

    public static async Task RunAsync(FixtureWindow target, Action<bool, string> assert)
    {
        using (var input = new X11ForegroundInput(Environment.ProcessId, () => true))
        {
            target.Drain();
            var keyboard = new KeyboardMenu(target);
            var session = new LinuxForegroundWorldCreator.MenuSession(input, keyboard);
            string text = string.Concat(Enumerable.Repeat("Abcd 01|", 80));
            await session.EnterTextAsync(text, default);
            assert(keyboard.Text == text && keyboard.Batches.SequenceEqual(Enumerable.Repeat(64, 10)),
                "640 ASCII characters are acknowledged in ten bounded batches");
            await session.EnterTextAsync(text, default);
            assert(keyboard.Batches.Count == 10 && !input.HasUnreleasedInput, "acknowledged text is not repeated");
        }

        foreach (Change change in Enum.GetValues<Change>())
        {
            target.Drain();
            using var input = new X11ForegroundInput(Environment.ProcessId, () => true);
            var menu = new SeedMenu(target, change);
            var session = new LinuxForegroundWorldCreator.MenuSession(input, menu);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                await session.ClickAsync("RandomSeed", TerrariaMenuPage.Advanced, s => s.Ready && s.Seed == "456",
                    timeout.Token, idempotent: true, beforePressValidation: _ =>
                    {
                        if (change == Change.InvalidSelection) throw new InvalidDataException("Invalid selection.");
                    });
                assert(change switch
                {
                    Change.TornRead or Change.ExactHover or Change.ChildHover => menu.Presses == 1 && menu.Releases == 1,
                    Change.NewButton => menu.Presses == 1 && menu.Releases == 1 && target.QueryPointer() == SeedMenu.NewPoint,
                    Change.SeedArrived => menu.Presses == 0 && menu.Releases == 0,
                    _ => false
                }, $"RandomSeed: {change} uses the current target and sends no duplicate click");
            }
            catch (InvalidDataException error) when (change is Change.AlwaysMoving or Change.InvalidSelection)
            {
                string? stage = error.Data["AutomationStage"] as string;
                assert(stage?.Contains("RandomSeed") == true &&
                    (change == Change.AlwaysMoving ? error.Message.Contains("attempt 3") : error.Message == "Invalid selection.") &&
                    menu.Presses == 0 && menu.Releases == 0, $"RandomSeed: {change} stops before pressing and identifies the stage");
            }
            assert(!input.HasUnreleasedInput && target.DrainCount(4) == 0 && target.DrainCount(5) == 0,
                $"RandomSeed: {change} leaves no outstanding input");
        }
    }

    private sealed class KeyboardMenu(FixtureWindow window) : ILinuxMenuReader
    {
        public string Text { get; private set; } = "";
        public List<int> Batches { get; } = [];
        public LinuxMenuSnapshot Read()
        {
            string typed = window.DrainText();
            if (typed.Length > 0) Batches.Add(typed.Length);
            Text += typed;
            return new LinuxMenuSnapshot(TerrariaMenuPage.Keyboard, 1, 2, true, false, 0, default, 1,
                new Size(320, 220), 4200, 0, 1, null, null, Text, 640, true, null, null, "keyboard");
        }

        public LinuxMenuButton Locate(LinuxMenuSnapshot menu, string target, int index = 0, string? filePath = null)
            => throw new InvalidOperationException("Typing must not move the pointer.");
        public bool HoverMatches(LinuxMenuSnapshot menu, ulong element)
            => throw new InvalidOperationException("Typing must not move the pointer.");
    }

    private sealed class SeedMenu(FixtureWindow window, Change change) : ILinuxMenuReader
    {
        public static readonly Point NewPoint = new(177, 76);
        private LinuxMenuButton button = new(new Point(40, 50), 11, "fixture");
        private int observations;
        private bool receivedSeed;
        public int Presses { get; private set; }
        public int Releases { get; private set; }

        public LinuxMenuSnapshot Read()
        {
            Presses += window.DrainCount(4);
            Releases += window.DrainCount(5);
            bool down = Presses != Releases;
            Point pointer = window.QueryPointer();
            ulong hover = pointer == button.Point ? button.Element : 0;
            bool scaled = change is Change.ExactHover or Change.ChildHover;
            PointF cursor = pointer;
            if (scaled && hover != 0)
            {
                // 50 / 1.9755555 = 25.31. A child needs cursor verification at 24;
                // an exact object match must not depend on a separate cursor frame.
                cursor = new(20, change == Change.ChildHover ? 24 : 23);
                if (change == Change.ChildHover) hover = 22;
            }
            return new LinuxMenuSnapshot(TerrariaMenuPage.Advanced, 1, 2, !down, down, hover, cursor, scaled ? 1.9755555f : 1,
                new Size(320, 220), 4200, 0, 1, null, null, null, null, false,
                receivedSeed || (scaled ? Releases : Presses) != 0 ? "456" : "123", null, "advanced menu")
            { UiMouseDown = down, LastMouseDown = down ? hover : 0 };
        }

        public LinuxMenuButton Locate(LinuxMenuSnapshot menu, string target, int index = 0, string? filePath = null)
        {
            observations++;
            if (observations == 2 && change is Change.TornRead or Change.SeedArrived)
            {
                receivedSeed = change == Change.SeedArrived;
                throw new InvalidDataException("The menu or screen changed during button observation.");
            }
            if (observations == 2 && change == Change.NewButton)
                button = new(NewPoint, 12, "replacement");
            if (change == Change.AlwaysMoving)
                button = button with { Element = button.Element + 1 };
            return button;
        }

        public bool HoverMatches(LinuxMenuSnapshot menu, ulong element) =>
            menu.Hover == element || change == Change.ChildHover && menu.Hover == 22 && element == button.Element;
    }
}
