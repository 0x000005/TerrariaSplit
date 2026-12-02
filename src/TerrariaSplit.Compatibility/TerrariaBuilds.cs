using System;

namespace TerrariaSplit.Compatibility
{
    public static class TerrariaBuilds
    {
        public const string RaceVersionFamily = "1.4.6.x";
        public const string RaceCompatibilityId = "terraria-1.4.6-win-x86-race-v6";
        public const int RaceWorldFileVersion = 329;

        public static bool IsRaceVersion(Version version)
        {
            return version != null && version.Major == 1 && version.Minor == 4 && version.Build == 6;
        }
    }
}
