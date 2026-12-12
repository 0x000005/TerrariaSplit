namespace Terraria;

// Metadata/IL fixture only: no game assembly or live game process is involved.
internal static class Main
{
    public static string SavePath => Program.SavePath;
}

internal static class Program
{
    public static string SavePath = string.Empty;
}
