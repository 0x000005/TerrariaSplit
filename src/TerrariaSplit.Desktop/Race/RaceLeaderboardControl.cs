using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using TerrariaSplit.Configuration;
using TerrariaSplit.Desktop.Overlay;
using TerrariaSplit.Domain.Formatting;
using TerrariaSplit.Race.Contracts;
using TerrariaSplit.UI;
using TerrariaSplit.UI.Rendering;

namespace TerrariaSplit.Desktop.Race;

internal sealed class RaceLeaderboardControl : Control, IDisposable
{
    private readonly Func<string?> getNickname;
    private readonly OverlayTextRenderer text = new();
    private readonly RaceLeaderboardIconCache icons = new();
    private readonly DispatcherTimer animationTimer = new();
    private bool attachedToVisualTree;
    private AppSettings settings;
    private RaceLeaderboardLayout layout;
    private RaceRoomState? state;
    private IReadOnlyList<LeaderboardRow> rows = [];

    public RaceLeaderboardControl(AppSettings settings, Func<string?> getNickname)
    {
        this.settings = AppSettingsCloner.Clone(settings);
        this.getNickname = getNickname;
        layout = new RaceLeaderboardLayout(this.settings);
        ClipToBounds = true;
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
        animationTimer.Tick += (_, _) =>
        {
            animationTimer.Stop();
            if (attachedToVisualTree && TopLevel.GetTopLevel(this)?.IsVisible == true) InvalidateVisual();
        };
    }

    public Size PreferredSize => layout.PreferredSize(rows.Count);

    public void ApplySettings(AppSettings value)
    {
        settings = AppSettingsCloner.Clone(value);
        layout = new RaceLeaderboardLayout(settings);
        text.Clear();
        icons.Clear();
        PrepareRows();
    }

    public void UpdateState(RaceRoomState? value)
    {
        if (state?.PackageRevision != value?.PackageRevision) icons.Clear();
        state = value;
        PrepareRows();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        animationTimer.Stop();
        if (rows.Count == 0) return;
        DateTime nowUtc = DateTime.UtcNow;
        DateTime? nextAnimationFrameUtc = null;
        RaceLeaderboardColorSettings colors = settings.Race?.Leaderboard?.Colors ?? new();
        RaceLeaderboardColorSettings defaults = new();
        string? localNickname = getNickname();
        double y = layout.VerticalPadding;
        foreach (LeaderboardRow row in rows)
        {
            foreach (RaceLeaderboardCell cell in layout.GetCells(Bounds.Width, y))
            {
                RaceLeaderboardColumn column = cell.Column;
                RaceLeaderboardColumnColorSettings appearance = column.Kind switch
                {
                    RaceLeaderboardColumnKind.Rank => colors.Rank ?? defaults.Rank,
                    RaceLeaderboardColumnKind.Player => !string.IsNullOrWhiteSpace(localNickname) &&
                        string.Equals(row.Entry.Nickname, localNickname.Trim(), StringComparison.OrdinalIgnoreCase)
                            ? colors.PlayerSelf ?? colors.Player ?? defaults.PlayerSelf
                            : colors.PlayerOther ?? colors.Player ?? defaults.PlayerOther,
                    RaceLeaderboardColumnKind.Icon => colors.Icon ?? defaults.Icon,
                    _ => colors.Time ?? defaults.Time
                };
                if (column.Kind == RaceLeaderboardColumnKind.Icon)
                {
                    if (row.Icon is not null && column.Effect.OpacityPercent > 0)
                    {
                        DrawIcon(context, row.Icon.GetFrame(nowUtc), cell, appearance);
                        if (row.Icon.GetNextFrameDelay(nowUtc) is TimeSpan delay)
                        {
                            DateTime next = nowUtc + delay;
                            if (!nextAnimationFrameUtc.HasValue || next < nextAnimationFrameUtc.Value) nextAnimationFrameUtc = next;
                        }
                    }
                    continue;
                }
                Color fill = column.Kind == RaceLeaderboardColumnKind.Rank
                    ? ConvertColor(RaceLeaderboardColorMath.GetRankFillColor(row.Entry.Rank, rows.Count, colors.RankGradient))
                    : Parse(appearance.Text, column.Kind == RaceLeaderboardColumnKind.Time ? defaults.Time.Text : defaults.Player.Text);
                string value = column.Kind switch
                {
                    RaceLeaderboardColumnKind.Rank => "#" + row.Entry.Rank.ToString(CultureInfo.InvariantCulture),
                    RaceLeaderboardColumnKind.Player => row.Entry.Nickname,
                    _ => row.Entry.LastSplitElapsedMilliseconds is long elapsed ? TimeText.FormatSplit(TimeSpan.FromMilliseconds(elapsed)) : "--"
                };
                var style = new OverlayTextStyle(fill, Parse(appearance.Outline, "#101010"), Parse(appearance.Shadow, "#000000"),
                    column.Effect.OpacityPercent, column.Effect.ShadowPercent, column.Effect.OutlineThicknessPercent, LinearEffects: true);
                text.DrawFitted(context, value, column.Style, layout.Scale, cell.Bounds, column.Alignment, style);
            }
            y += layout.RowHeight;
            if (y > Bounds.Height) break;
        }
        if (nextAnimationFrameUtc.HasValue && attachedToVisualTree && TopLevel.GetTopLevel(this)?.IsVisible == true)
        {
            animationTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, (nextAnimationFrameUtc.Value - DateTime.UtcNow).TotalMilliseconds));
            animationTimer.Start();
        }
    }

    public void Dispose()
    {
        icons.Dispose();
        animationTimer.Stop();
        text.Clear();
        rows = [];
    }

    private void PrepareRows()
    {
        animationTimer.Stop();
        rows = state is null ? [] : state.Leaderboard.Select(entry => new LeaderboardRow(entry, icons.Resolve(entry, state, settings))).ToArray();
        InvalidateMeasure();
        InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs args)
    {
        base.OnAttachedToVisualTree(args);
        attachedToVisualTree = true;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs args)
    {
        attachedToVisualTree = false;
        animationTimer.Stop();
        base.OnDetachedFromVisualTree(args);
    }

    private void DrawIcon(DrawingContext context, Bitmap image, RaceLeaderboardCell cell, RaceLeaderboardColumnColorSettings colors)
    {
        double size = Math.Min(Math.Min(cell.Bounds.Height, cell.Bounds.Width), Math.Max(12, layout.ScaleInt((int)Math.Round(cell.Column.Style.FontSize))));
        double x = cell.Column.Alignment switch
        {
            UiColumnAlignment.Left => cell.Bounds.Left,
            UiColumnAlignment.Center => cell.Bounds.Left + Math.Max(0, (cell.Bounds.Width - size) / 2),
            _ => cell.Bounds.Right - size
        };
        double y = cell.Bounds.Top + Math.Max(0, (cell.Bounds.Height - size) / 2);
        double fit = Math.Min(size / image.Size.Width, size / image.Size.Height);
        double width = Math.Max(1, Math.Round(image.Size.Width * fit));
        double height = Math.Max(1, Math.Round(image.Size.Height * fit));
        var bounds = new Rect(x + Math.Floor((size - width) / 2), y + Math.Floor((size - height) / 2), width, height);
        RaceLeaderboardColumnEffectSettings effect = cell.Column.Effect;
        using var opacity = context.PushOpacity(Math.Clamp(effect.OpacityPercent / 100d, 0, 1));
        OverlayImageEffects.Draw(context, image, bounds, size, Parse(colors.Shadow, "#000000"), Parse(colors.Outline, "#101010"), effect.ShadowPercent, effect.OutlineThicknessPercent);
        context.DrawImage(image, bounds);
    }

    private static Color Parse(string? value, string fallback) => ConvertColor(ColorText.Parse(value, ColorText.Parse(fallback, System.Drawing.Color.White)));
    private static Color ConvertColor(System.Drawing.Color color) => Color.FromArgb(color.A, color.R, color.G, color.B);
    private sealed record LeaderboardRow(RaceLeaderboardEntry Entry, OverlayIconFrameSet? Icon);
}
