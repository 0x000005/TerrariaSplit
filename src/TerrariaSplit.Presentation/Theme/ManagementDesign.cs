namespace TerrariaSplit.Presentation.Theme;

/// <summary>Default Fluent dark palette and compact metrics, in device-independent units.</summary>
public static class ManagementDesign
{
    public const double SettingsWidth = 1120;
    public const double SettingsHeight = 700;
    public const double RaceHeight = 650;
    public const double NavigationWidth = 156;
    public const double FontSizeBody = 13;
    public const double FontSizeHeading = 14;
    public const double FontSizeSub = 11.5;
    public const double FontSizeTitle = 12.5;
    public const double FontSizeKpi = 16.5;
    public const double ControlHeight = 26;
    public const double NavItemHeight = 30;
    public const double SettingRowHeight = 36;
    public const double FilterToggleWidth = 184;
    public const double FilterGap = 14;
    public const double TableHeaderHeight = 28;
    public const double TableRowHeight = 34;
    public const double ToggleWidth = 36;
    public const double ToggleHeight = 18;
    public const double ToggleThumbSize = 10;
    public const double CardCornerRadius = 8;
    public const double ControlCornerRadius = 4;
    public const double PagePadding = 14;
    public const double CardPaddingX = 14;
    public const double CardPaddingY = 9;
    public const double SectionGap = 10;

    // Final pill-slider colors over the card surface. Do not dim nested controls a second time.
    public const string DisabledTextRgb = "#777777";
    public const string DisabledSelectedRgb = "#404040";
    public static IReadOnlyList<(string Name, string Argb)> DisabledPalette { get; } = Array.AsReadOnly<(string, string)>(
    [
        ("DisabledTrack", "#FF2E2E2E"), ("DisabledFill", "#FF363636"),
        ("DisabledSelected", DisabledSelectedRgb), ("DisabledText", DisabledTextRgb)
    ]);

    public static IReadOnlyList<(string Name, string Argb)> Palette { get; } = Array.AsReadOnly<(string, string)>(
    [
        .. DisabledPalette,
        ("WindowBg", "#FF202020"), ("SidebarBg", "#FF1C1C1C"), ("PageLayerBg", "#FF202020"),
        ("LayerBg", "#FF252525"), ("Surface", "#FF2B2B2B"), ("SurfaceHover", "#FF383838"),
        ("SurfaceRaised", "#FF323232"), ("ControlPressed", "#FF272727"),
        ("FieldBg", "#FF252525"), ("FieldHover", "#FF2D2D2D"), ("FieldFocused", "#FF1E1E1E"),
        ("PopupBg", "#FF2C2C2C"), ("FooterBg", "#FF1A1A1A"),
        ("Border", "#14FFFFFF"), ("BorderStrong", "#22FFFFFF"), ("CardStroke", "#FF1D1D1D"),
        ("TextPrimary", "#FFFFFFFF"), ("TextSecondary", "#D0FFFFFF"), ("TextMuted", "#96FFFFFF"),
        ("Accent", "#FF4CC2FF"), ("AccentHover", "#FF60CDFF"), ("AccentPressed", "#FF42B0E8"),
        ("AccentText", "#FF000000"), ("AccentSoft", "#1A4CC2FF"), ("Secondary", "#D0FFFFFF"),
        ("Success", "#FF6CCB5F"), ("SuccessSoft", "#1C6CCB5F"), ("Warning", "#FFFCE100"),
        ("WarningSoft", "#1CFCE100"), ("Danger", "#FFFF99A4"), ("DangerSoft", "#20FF99A4")
    ]);

    public static IReadOnlyList<(string Name, double Value)> CompactMetrics { get; } = Array.AsReadOnly<(string, double)>(
    [
        (nameof(FontSizeBody), FontSizeBody), (nameof(FontSizeTitle), FontSizeTitle),
        (nameof(FontSizeSub), FontSizeSub), (nameof(FontSizeHeading), FontSizeHeading),
        (nameof(FontSizeKpi), FontSizeKpi), (nameof(ControlHeight), ControlHeight),
        (nameof(NavItemHeight), NavItemHeight), (nameof(SettingRowHeight), SettingRowHeight),
        (nameof(TableHeaderHeight), TableHeaderHeight), (nameof(TableRowHeight), TableRowHeight),
        (nameof(ToggleWidth), ToggleWidth), (nameof(ToggleHeight), ToggleHeight),
        (nameof(ToggleThumbSize), ToggleThumbSize)
    ]);
}
