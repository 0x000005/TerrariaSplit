using Avalonia.Controls;
using TerrariaSplit.Configuration;
using TerrariaSplit.Desktop.Management;
using TerrariaSplit.UI;

namespace TerrariaSplit.Desktop.Race;

internal sealed partial class RaceWindow
{
    private Control BuildPenaltyPage()
    {
        var table = new SettingsTable("*,66,92,66,92,66,92,66,92", T("BOSS"),
            T("Journey base"), T("Journey proportional"), T("Classic base"), T("Classic proportional"),
            T("Expert base"), T("Expert proportional"), T("Master base"), T("Master proportional"));
        string[] difficulties = [AutoCreateWorldDifficulty.Journey, AutoCreateWorldDifficulty.Classic,
            AutoCreateWorldDifficulty.Expert, AutoCreateWorldDifficulty.Master];
        foreach (var descriptor in RaceBossPenaltyConfiguration.Bosses)
        {
            var boss = descriptor.GetSettings(draft.BossPenalty);
            List<Control> fields = [ManagementUi.Text(T(descriptor.Label))];
            foreach (string difficulty in difficulties)
            {
                var (baseSeconds, proportional) = ReadPenalty(boss, difficulty);
                fields.Add(ManagementUi.Number(baseSeconds, 0, RaceBossPenaltySettings.MaximumSeconds,
                    value => WritePenalty(boss, difficulty, value, false)));
                fields.Add(ManagementUi.Number(proportional, 0, RaceBossPenaltySettings.MaximumSeconds,
                    value => WritePenalty(boss, difficulty, value, true)));
            }
            table.AddRow(fields.ToArray());
        }
        penaltyControls = ManagementUi.Card(ManagementUi.Stack(ManagementUi.Heading(T("Penalty")), table,
            ApplyButton("Apply penalty settings", () => shell.SaveBossPenaltySettings(draft.BossPenalty))));
        return Page(penaltyControls);
    }

    private Control BuildLeaderboardPage()
    {
        var l = draft.Leaderboard;
        var table = SettingsTable.CreateStyles(T);

        void Column(string label, UiColumnSettings column, string alignment, Action<string> align,
            RaceLeaderboardColumnEffectSettings effect, int? gap, Action<int>? setGap, bool icon = false)
        {
            Control?[] options =
            [
                ManagementUi.Number(column.Width, 1, 1000, value => column.Width = value),
                ManagementUi.Choice(UiColumnAlignment.All, alignment, align, value => T(UiColumnAlignment.GetDisplayName(value))),
                icon ? null : SettingsWindow.FontInput(column.FontFamily, value => column.FontFamily = value),
                DecimalNumber(column.FontSize, 6, 96, value => column.FontSize = value),
                icon ? null : ManagementUi.Check(column.Bold, value => column.Bold = value),
                icon ? null : ManagementUi.Check(column.Italic, value => column.Italic = value),
                ManagementUi.Number(effect.OpacityPercent, 0, 100, value => effect.OpacityPercent = value),
                ManagementUi.Number(effect.ShadowPercent, 0, 100, value => effect.ShadowPercent = value),
                ManagementUi.Number(effect.OutlineThicknessPercent, 0, 100, value => effect.OutlineThicknessPercent = value)
            ];
            var spacing = gap.HasValue ? ManagementUi.Number(gap.Value, 0, 1000, setGap!) : null;
            void Show(bool show)
            {
                column.Show = show;
                foreach (var input in options) if (input is not null) input.IsEnabled = show;
                if (spacing is not null) spacing.IsEnabled = show;
            }
            Show(column.Show);
            table.AddRow([ManagementUi.Text(T(label)), ManagementUi.Check(column.Show, Show), .. options]);
            if (spacing is not null) table.AddRow(ManagementUi.Text(T("Spacing"), 12, ManagementUi.Muted), null, spacing);
        }

        Column("Rank", l.Rank, l.RankAlignment, value => l.RankAlignment = value, l.TextEffects.Rank, l.RankPlayerGap, value => l.RankPlayerGap = value);
        Column("Nickname", l.Player, l.PlayerAlignment, value => l.PlayerAlignment = value, l.TextEffects.Player, l.PlayerIconGap, value => l.PlayerIconGap = value);
        Column("Icon", l.Icon, l.IconAlignment, value => l.IconAlignment = value, l.TextEffects.Icon, l.IconTimeGap, value => l.IconTimeGap = value, true);
        Column("Time", l.Time, l.TimeAlignment, value => l.TimeAlignment = value, l.TextEffects.Time, null, null);
        return Page(ManagementUi.Card(ManagementUi.Stack(ManagementUi.Heading(T("Leaderboard display")), table,
            ApplyButton("Apply UI settings", ApplyLeaderboard))));
    }

    private Control BuildColorsPage()
    {
        var l = draft.Leaderboard;
        var colors = l.Colors;
        var gradient = colors.RankGradient;
        Control ColorField(string color, Action<string> save) => new ColorPickerInput(color, save, T, color);

        var table = new SettingsTable("*,3*,*,*", T("Text type"), T("Text"), T("Outline"), T("Shadow"));
        void Column(string label, RaceLeaderboardColumnColorSettings c, bool text = true) =>
            table.AddRow(ManagementUi.Text(T(label)), text ? ColorField(c.Text, v => c.Text = v) : null,
                ColorField(c.Outline, v => c.Outline = v), ColorField(c.Shadow, v => c.Shadow = v));

        var bar = new Border { Height = 9, CornerRadius = new Avalonia.CornerRadius(3), Margin = new Avalonia.Thickness(0, 5, 0, 0) };
        void RefreshGradient()
        {
            static Avalonia.Media.Color Parse(string text) => Avalonia.Media.Color.TryParse(text, out var color) ? color : Avalonia.Media.Colors.White;
            bar.Background = new Avalonia.Media.LinearGradientBrush
            {
                StartPoint = new Avalonia.RelativePoint(0, 0.5, Avalonia.RelativeUnit.Relative),
                EndPoint = new Avalonia.RelativePoint(1, 0.5, Avalonia.RelativeUnit.Relative),
                GradientStops = [new(Parse(gradient.Start), 0), new(Parse(gradient.Middle), 0.5), new(Parse(gradient.End), 1)]
            };
        }
        var inputs = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*"), ColumnSpacing = 5 };
        inputs.Children.Add(ColorField(gradient.Start, v => { gradient.Start = v; RefreshGradient(); }));
        inputs.Children.Add(ColorField(gradient.Middle, v => { gradient.Middle = v; RefreshGradient(); }));
        inputs.Children.Add(ColorField(gradient.End, v => { gradient.End = v; RefreshGradient(); }));
        for (int i = 0; i < inputs.Children.Count; i++) Grid.SetColumn(inputs.Children[i], i);
        RefreshGradient();
        table.AddRow(ManagementUi.Text(T("Rank")), new StackPanel { Children = { inputs, bar } },
            ColorField(colors.Rank.Outline, v => colors.Rank.Outline = v), ColorField(colors.Rank.Shadow, v => colors.Rank.Shadow = v));
        Column("Nickname: self", colors.PlayerSelf);
        Column("Nickname: other", colors.PlayerOther);
        Column("Icon", colors.Icon, false);
        Column("Time", colors.Time);

        return Page(ManagementUi.Card(ManagementUi.Stack(ManagementUi.Heading(T("Colors")),
            ManagementUi.Row(T("Use rank color for main timer"), ManagementUi.Toggle(l.UseRankColorForMainTimer, value => l.UseRankColorForMainTimer = value)),
            table, ApplyButton("Apply color settings", ApplyLeaderboard))));
    }
}
