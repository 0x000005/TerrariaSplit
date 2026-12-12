using System.Text;
using TerrariaSplit.Desktop.Race;
using TerrariaSplit.Race.Contracts;

int assertions = 0;
string temporary = Path.Combine(Environment.CurrentDirectory, "test", "Temp", "LinuxRaceImport", Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(temporary);
RaceWorldSettings preferences = new("1.4.6.2", 1, 1, false, 0,
    new RaceCheatSettings(true, true, 7, true, "Near", 15, 6, 3, 3),
    SecretSeeds: "old secret", RngControlEnabled: false, BossFailurePenaltyEnabled: false);

foreach (int size in new[] { 1, 2, 3 })
foreach (int difficulty in new[] { 1, 2, 3, 4 })
foreach (bool crimson in new[] { false, true })
{
    string path = Path.Combine(temporary, $"{size}-{difficulty}-{crimson}.wld");
    WriteFixture(path, size, difficulty, crimson);
    RaceWorldImport imported = RaceWorldImport.Read(path, preferences);
    Assert(imported.SeedText == "actual-seed|98765", "read actual file seed");
    Assert(imported.WorldSettings.SizeCode == size && imported.WorldSettings.DifficultyCode == difficulty && imported.WorldSettings.HasCrimson == crimson,
        "file metadata overrides stale size, difficulty and evil preferences");
    Assert(imported.WorldSettings.PlayerDifficultyCode == (difficulty == 4 ? RacePlayerDifficultyCodes.Journey : RacePlayerDifficultyCodes.Softcore),
        "player difficulty follows the imported world");
    Assert(imported.WorldSettings.SpecialSeedMask == 257 && imported.WorldSettings.WorldName == "Imported world", "file flags and world identity are retained");
    Assert(imported.WorldSettings.Cheats == RaceCheatSettings.Disabled && imported.WorldSettings.SecretSeeds == string.Empty,
        "import does not claim saved filters or requested secret seed settings were applied");
    Assert(!imported.WorldSettings.RngControlEnabled && !imported.WorldSettings.BossFailurePenaltyEnabled, "room runtime policy preferences are retained");
}

foreach (string invalid in new[] { "version", "footer", "dimensions", "mode", "truncated", "missing" })
{
    string path = Path.Combine(temporary, "invalid-" + invalid + ".wld");
    if (invalid != "missing") WriteFixture(path, 1, 1, false, invalid);
    try
    {
        RaceWorldImport.Read(path, preferences);
        throw new InvalidOperationException("Invalid world was accepted: " + invalid);
    }
    catch (RacePanelException exception)
    {
        Assert(exception.Localize(true).StartsWith("无法导入世界文件。", StringComparison.Ordinal),
            "invalid import reports a Chinese failure: " + invalid);
        Assert(exception.Message.StartsWith("Could not import the world file.", StringComparison.Ordinal) &&
            exception.Localize(false) == exception.Message, "diagnostics remain English after switching languages: " + invalid);
    }
}

Console.WriteLine($"PASS: {assertions} Race world metadata assertions.");
return;

void Assert(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException("FAIL: " + label);
    assertions++;
}

static void WriteFixture(string path, int size, int difficulty, bool crimson, string? invalid = null)
{
    using var stream = new FileStream(path, FileMode.Create, FileAccess.ReadWrite);
    using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
    writer.Write(invalid == "version" ? 328 : RaceTerrariaCompatibility.WorldFileVersion);
    writer.Write(27981915666277746UL | (2UL << 56));
    writer.Write(0U);
    writer.Write(0UL);
    writer.Write((short)3);
    long sectionTable = stream.Position;
    writer.Write(0); writer.Write(0); writer.Write(0);
    writer.Write((short)0);
    int header = (int)stream.Position;
    writer.Write("Imported world");
    writer.Write("actual-seed|98765");
    writer.Write(0UL);
    writer.Write(Guid.Parse("e5e9456f-8806-4460-aabe-88a7e96a144c").ToByteArray());
    writer.Write(123);
    for (int index = 0; index < 4; index++) writer.Write(0);
    (int width, int height) = size switch { 1 => (4200, 1200), 3 => (8400, 2400), _ => (6400, 1800) };
    writer.Write(height);
    writer.Write(invalid == "dimensions" ? width + 1 : width);
    writer.Write(invalid == "mode" ? 4 : difficulty - 1);
    foreach (bool flag in new[] { true, false, false, false, false, false, false, false, true }) writer.Write(flag);
    writer.Write(0L); writer.Write(0L); writer.Write((byte)0);
    for (int index = 0; index < 19; index++) writer.Write(0);
    for (int index = 0; index < 3; index++) writer.Write(0d);
    writer.Write(false); writer.Write(0); writer.Write(false); writer.Write(false); writer.Write(0); writer.Write(0); writer.Write(crimson);
    int tiles = (int)stream.Position;
    writer.Write((byte)0);
    int footer = (int)stream.Position;
    writer.Write(true);
    writer.Write(invalid == "footer" ? "Wrong world" : "Imported world");
    writer.Write(123);
    stream.Position = sectionTable;
    writer.Write(header); writer.Write(tiles); writer.Write(footer);
    writer.Flush();
    if (invalid == "truncated") stream.SetLength(footer + 1);
}
