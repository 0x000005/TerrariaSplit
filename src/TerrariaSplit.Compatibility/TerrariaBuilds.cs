using System;

namespace TerrariaSplit.Compatibility
{
    public enum TerrariaRacePlatform
    {
        Unknown,
        WindowsX86,
        LinuxX64
    }

    public static class TerrariaBuilds
    {
        public const string RaceVersionFamily = "1.4.6.x";
        public const string WindowsRaceCompatibilityId = "terraria-1.4.6-win-x86-race-v6";
        public const string LinuxRaceCompatibilityId = "terraria-1.4.6-linux-x64-race-v6";
        // Keep the established wire value for the common determinism rules package.
        public const string RaceCompatibilityId = WindowsRaceCompatibilityId;
        public const int RaceWorldFileVersion = 329;

        public static bool TryGetRacePlatform(string compatibilityId, out TerrariaRacePlatform platform)
        {
            if (string.Equals(compatibilityId, WindowsRaceCompatibilityId, StringComparison.Ordinal))
            {
                platform = TerrariaRacePlatform.WindowsX86;
                return true;
            }

            if (string.Equals(compatibilityId, LinuxRaceCompatibilityId, StringComparison.Ordinal))
            {
                platform = TerrariaRacePlatform.LinuxX64;
                return true;
            }

            platform = TerrariaRacePlatform.Unknown;
            return false;
        }

        public static string GetRaceCompatibilityId(TerrariaRacePlatform platform)
        {
            switch (platform)
            {
                case TerrariaRacePlatform.WindowsX86:
                    return WindowsRaceCompatibilityId;
                case TerrariaRacePlatform.LinuxX64:
                    return LinuxRaceCompatibilityId;
                default:
                    throw new ArgumentOutOfRangeException(nameof(platform));
            }
        }

        public static bool IsRaceVersion(Version version)
        {
            return version != null && version.Major == 1 && version.Minor == 4 && version.Build == 6;
        }
    }
}
