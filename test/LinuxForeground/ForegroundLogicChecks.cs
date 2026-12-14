using TerrariaSplit.Configuration;
using TerrariaSplit.Linux.Foreground;
using TerrariaSplit.Terraria.Automation;

internal static class ForegroundLogicChecks
{
    public static void Run()
    {
        const string pidNamespace = "pid:[4026532224]";
        const string identity = "pid:[4026532224]\nNStgid:\t1344\t1280\n";
        Check(WslgWindowOwner.MatchesIdentity(1280, 1344, pidNamespace, identity), "WSLg uses the game's own PID mapping");
        Check(!WslgWindowOwner.MatchesIdentity(1280, 1292, pidNamespace, identity), "WSLg rejects the timer's inferred offset");
        Check(!WslgWindowOwner.MatchesIdentity(1280, 1344, "pid:[1234]", identity), "WSLg rejects a PID in another namespace");
        Check(!WslgWindowOwner.MatchesIdentity(1280, 1344, pidNamespace, "pid:[4026532224]\nNStgid: 1344"), "WSLg rejects a missing local PID");
        bool Matches(string input, string seed, int width, int mode, int evil, bool[] options, params string[] secrets) =>
            ModernCreationPlan.SeedSubmissionMatches(input, seed, width, mode, evil, options, secrets);
        bool Saved(string seed, bool random, int width, int mode, int evil, bool[] options, string[] secrets, TerrariaWorldSeedMetadata metadata)
        {
            var frozen = new WorldCreationExpectation(seed, random, width, mode, evil, options, secrets);
            return frozen.MatchesSaved(metadata);
        }
        bool[] ordinary = [true, false, false, false, false, false, false, false, false, false];
        bool[] drunk = [false, false, true, false, false, false, false, false, false, false];
        bool[] zenith = [false, true, true, true, true, true, true, true, true, false];
        Check(Matches("123", "123", 4200, 0, 0, ordinary), "plain fixed seed acknowledgement");
        Check(!Matches("123", "124", 4200, 0, 0, ordinary), "changed seed rejected");
        Check(Matches("3.4.2.128.secret|123", "123", 8400, 3, 1, zenith, "secret"), "copied seed overrides size/mode/evil and expands Zenith dependencies");
        Check(!Matches("3.4.2.128.secret|123", "123", 4200, 3, 1, zenith, "secret"), "copied seed requires acknowledged overridden dimensions");
        Check(Matches("2.2.1.alpha", "alpha", 6400, 1, 0, ordinary), "copied seed permits omitted special mask");
        Check(Matches("secret", "", 4200, 0, 0, ordinary, "secret"), "direct secret input acknowledgement");
        Check(Saved("123", false, 8400, 3, 1, zenith, ["secret"], new("secret|123", 3, 4, true, 255)), "saved copied seed matches actual acknowledged configuration");
        Check(!Saved("123", false, 8400, 3, 1, zenith, ["secret"], new("secret|124", 3, 4, true, 255)), "saved fixed seed drift rejected");
        Check(Saved("drunk", true, 4200, 0, -1, drunk, [], new("456", 1, 1, true, 1)), "special seed alias permits game-generated numeric seed and random evil");
        Check(Saved("", true, 4200, 0, 0, ordinary, ["secret"], new("secret|456", 1, 1, false, 0)), "skipped seed menu preserves secret prefix and game random seed");
        Check(!Saved("", true, 4200, 0, 0, ordinary, ["secret"], new("other|456", 1, 1, false, 0)), "saved secret prefix drift rejected");
        Check(!Saved("123", false, 4200, 0, 0, ordinary, [], new("123", 1, 1, true, 0)), "saved explicit evil drift rejected");
        Console.WriteLine("PASS: foreground seed-submission and saved-world logic checks completed.");
    }

    private static void Check(bool success, string name)
    {
        if (!success) throw new InvalidDataException("FAIL: " + name);
        Console.WriteLine("PASS: " + name);
    }
}
