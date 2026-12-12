using Avalonia;
using TerrariaSplit.Configuration;

namespace TerrariaSplit.Desktop.Race;

internal enum RaceLeaderboardColumnKind { Rank, Player, Icon, Time }

internal sealed record RaceLeaderboardColumn(
    RaceLeaderboardColumnKind Kind,
    UiColumnSettings Style,
    RaceLeaderboardColumnEffectSettings Effect,
    string Alignment,
    int Width,
    int Gap);

internal sealed record RaceLeaderboardCell(RaceLeaderboardColumn Column, Rect Bounds);

/// <summary>Windows leaderboard dimensions expressed in Avalonia logical pixels.</summary>
internal sealed class RaceLeaderboardLayout
{
    private readonly IReadOnlyList<RaceLeaderboardColumn> columns;

    public RaceLeaderboardLayout(AppSettings settings)
    {
        Scale = Math.Clamp(settings.Overlay.Columns.ScalePercent, 25, 300) / 100d;
        RaceLeaderboardSettings source = settings.Race?.Leaderboard ?? new RaceLeaderboardSettings();
        RaceLeaderboardSettings defaults = new();
        UiColumnSettings rank = source.Rank ?? defaults.Rank;
        UiColumnSettings player = source.Player ?? defaults.Player;
        UiColumnSettings icon = source.Icon ?? defaults.Icon;
        UiColumnSettings time = source.Time ?? defaults.Time;
        RaceLeaderboardTextEffectSettings effects = source.TextEffects ?? new();
        columns =
        [
            Column(RaceLeaderboardColumnKind.Rank, rank, effects.Rank, source.RankAlignment, 0),
            Column(RaceLeaderboardColumnKind.Player, player, effects.Player, source.PlayerAlignment,
                rank.Show && player.Show ? source.RankPlayerGap : 0),
            Column(RaceLeaderboardColumnKind.Icon, icon, effects.Icon, source.IconAlignment,
                icon.Show && (rank.Show || player.Show) ? source.PlayerIconGap : 0),
            Column(RaceLeaderboardColumnKind.Time, time, effects.Time, source.TimeAlignment,
                time.Show && (rank.Show || player.Show || icon.Show) ? source.IconTimeGap : 0)
        ];
        float maximumFont = new[] { rank.FontSize, player.FontSize, icon.FontSize, time.FontSize }.Max();
        RowHeight = Math.Max(ScaleInt(36), ScaleInt((int)Math.Ceiling(maximumFont + 14)));
        LayoutWidth = ScaleInt(16) + columns.Sum(column => column.Width + column.Gap);

        RaceLeaderboardColumn Column(RaceLeaderboardColumnKind kind, UiColumnSettings style,
            RaceLeaderboardColumnEffectSettings? effect, string alignment, int gap) => new(kind, style,
            effect ?? new(), UiColumnAlignment.Normalize(alignment, UiColumnAlignment.Right),
            style.Show ? ScaleInt(Math.Max(1, style.Width)) : 0, ScaleInt(Math.Clamp(gap, 0, 1000)));
    }

    public double Scale { get; }
    public int RowHeight { get; }
    public int LayoutWidth { get; }
    public int VerticalPadding => ScaleInt(6);
    public static Size MinimumSize { get; } = new(220, 80);

    public Size PreferredSize(int rowCount) => new(Math.Max(MinimumSize.Width, LayoutWidth),
        Math.Max(MinimumSize.Height, ScaleInt(12) + Math.Max(1, rowCount) * RowHeight));

    public IReadOnlyList<RaceLeaderboardCell> GetCells(double clientWidth, double y)
    {
        int available = Math.Max(1, (int)Math.Round(clientWidth) - ScaleInt(16));
        int requested = columns.Sum(column => column.Width + column.Gap);
        double ratio = requested > available && requested > 0 ? available / (double)requested : 1;
        int[] widths = columns.Select(column => column.Style.Show ? Math.Max(1, (int)Math.Round(column.Width * ratio)) : 0).ToArray();
        int[] gaps = columns.Select(column => column.Gap > 0 ? Math.Max(1, (int)Math.Round(column.Gap * ratio)) : 0).ToArray();
        int overflow = widths.Sum() - Math.Max(1, available - gaps.Sum());
        // The Windows renderer trims rounding overflow in time/player/icon/rank order.
        foreach (int index in new[] { 3, 1, 2, 0 })
        {
            int reduction = Math.Min(Math.Max(0, widths[index] - 1), Math.Max(0, overflow));
            widths[index] -= reduction;
            overflow -= reduction;
        }

        var result = new List<RaceLeaderboardCell>(4);
        int x = ScaleInt(8);
        for (int index = 0; index < columns.Count; index++)
        {
            if (!columns[index].Style.Show) continue;
            x += gaps[index];
            int padding = Math.Min(ScaleInt(4), Math.Max(0, (widths[index] - 1) / 2));
            result.Add(new RaceLeaderboardCell(columns[index], new Rect(x + padding, y, Math.Max(1, widths[index] - padding * 2), RowHeight)));
            x += widths[index];
        }
        return result;
    }

    public int ScaleInt(int value)
    {
        if (value == 0) return 0;
        int scaled = (int)Math.Round(value * Scale, MidpointRounding.AwayFromZero);
        return scaled == 0 ? Math.Sign(value) : scaled;
    }
}
