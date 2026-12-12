namespace TerrariaSplit.Localization;

public static class Localizer
{
    private static readonly ILocalizedStringProvider English = new EnglishStrings();
    private static readonly ILocalizedStringProvider Chinese = new ChineseStrings();

    public static string Get(string key, AppSettings settings) =>
        Get(key, LanguageNames.IsChinese(settings.General.Language));

    public static string Get(string key, bool isChinese)
    {
        ILocalizedStringProvider provider = isChinese ? Chinese : English;
        return provider.TryGet(key, out string value)
            ? value
            : key;
    }
}
