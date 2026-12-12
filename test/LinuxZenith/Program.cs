using System.Drawing;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using TerrariaSplit.Compatibility;
using TerrariaSplit.Configuration;
using TerrariaSplit.Linux;
using TerrariaSplit.Linux.Zenith;
using TerrariaSplit.Terraria.Automation;

if (args is ["inspect-assembly", string assemblyPath])
{
    InspectAssembly(assemblyPath);
    return;
}
if (args is ["--x11"])
{
    await X11FixtureChecks.RunAsync();
    return;
}

var settings = new AutoCreateWorldSettings
{
    EnableZenithStarCatch = true,
    SpecialSeeds = AutoCreateSpecialWorldSeed.Zenith,
    ZenithStarCatchStopStage = AutoCreateZenithStarCatchStage.Pots
};
Check(LinuxZenithStarCatchAutomation.IsEnabledFor(settings), "Zenith setting enables star catch");
settings.SpecialSeeds = AutoCreateSpecialWorldSeed.Drunk;
Check(!LinuxZenithStarCatchAutomation.IsEnabledFor(settings), "non-Zenith seed does not enable star catch");
settings.SpecialSeeds = AutoCreateSpecialWorldSeed.Zenith;
settings.EnableZenithStarCatch = false;
var session = new FakeSession();
await LinuxZenithStarCatchAutomation.RunCoreAsync(settings, session, default);
Check(session.Reads == 0 && session.ForegroundChecks == 0 && session.Moves.Count == 0, "disabled catch performs no observation or input");
settings.EnableZenithStarCatch = true;

var path = new ZenithCursorPath(1);
Point far = path.Advance(new Size(1001, 501), TimeSpan.FromSeconds(0.16));
Point near = path.Advance(new Size(1001, 501), TimeSpan.FromSeconds(0.16));
Check(far == new Point(960, 450) && near == new Point(40, 450), "Windows-equivalent 4%-96% triangular sweep at 90% height");
var fastPath = new ZenithCursorPath(5);
Check(fastPath.Advance(new Size(1001, 501), TimeSpan.FromSeconds(0.032)) == far, "speed multiplier scales sweep time");
Check(path.Advance(Size.Empty, TimeSpan.FromMilliseconds(5)) == Point.Empty, "empty viewport has no cursor target");

session = new FakeSession { Sample = elapsed => Generation(elapsed < TimeSpan.FromMilliseconds(60) ? "Pots" : "Hellforge") };
await LinuxZenithStarCatchAutomation.RunCoreAsync(settings, session, default);
Check(session.Elapsed == TimeSpan.FromMilliseconds(60) && session.Moves.Count == 13 && session.Moves[^1].Point == new Point(8, 8),
    "selected pass remains active and next pass stops with an in-client rest point");
Check(session.Moves.Take(12).All(move => move.Point.Y == 197 && move.Screen == new Size(320, 220)), "sweep stays on the observed viewport bottom row");

session = new FakeSession { Sample = _ => Generation("Hellforge") };
await LinuxZenithStarCatchAutomation.RunCoreAsync(settings, session, default);
Check(session.Moves.Count == 0, "first observed pass beyond selected stage emits no input");
session = new FakeSession { Sample = _ => new(true, false, default, null) };
await LinuxZenithStarCatchAutomation.RunCoreAsync(settings, session, default);
Check(session.Moves.Count == 0, "already-ended generation emits no input");
session = new FakeSession { Sample = _ => new(false, false, default, null) };
await LinuxZenithStarCatchAutomation.RunCoreAsync(settings, session, default);
Check(session.Moves.Count == 0, "in-world observation emits no input");

session = new FakeSession { Sample = elapsed => elapsed < TimeSpan.FromMilliseconds(30) ? Generation("Pots") : new(true, false, default, null) };
await LinuxZenithStarCatchAutomation.RunCoreAsync(settings, session, default);
Check(session.Moves.Count == 6 && session.Moves.All(move => move.Point != new Point(8, 8)), "generation completion does not reposition on the next menu");

session = new FakeSession { Sample = elapsed => elapsed < TimeSpan.FromMilliseconds(30) ? throw new InvalidDataException("fixture initializing") : Generation("Hellforge") };
await LinuxZenithStarCatchAutomation.RunCoreAsync(settings, session, default);
Check(session.Reads == 2 && session.Moves.Count == 0, "initial unresolved runtime is retried without input");
session = new FakeSession
{
    Sample = elapsed => elapsed < TimeSpan.FromMilliseconds(1500)
        ? new(true, true, new Size(320, 220), null)
        : Generation(elapsed < TimeSpan.FromMilliseconds(1530) ? "Pots" : "Hellforge")
};
await LinuxZenithStarCatchAutomation.RunCoreAsync(settings, session, default);
Check(session.Elapsed == TimeSpan.FromMilliseconds(1530) && session.Moves.Count == 7,
    "slow controller startup is a valid loading state and authorizes no early pointer motion");
session = new FakeSession { Sample = _ => throw new InvalidDataException("fixture unavailable") };
await ThrowsAsync<InvalidDataException>(() => LinuxZenithStarCatchAutomation.RunCoreAsync(settings, session, default));
Check(session.Elapsed >= TimeSpan.FromSeconds(1) && session.Moves.Count == 0, "unresolved observation fails after bounded attach grace without input");

session = new FakeSession { Sample = elapsed => elapsed < TimeSpan.FromMilliseconds(30) ? Generation("Pots") : throw new InvalidDataException("fixture observation lost") };
await ThrowsAsync<InvalidDataException>(() => LinuxZenithStarCatchAutomation.RunCoreAsync(settings, session, default));
Check(session.Moves.Count == 6, "lost generation observation stops all subsequent movement including cleanup");
session = new FakeSession
{
    Sample = elapsed => elapsed < TimeSpan.FromMilliseconds(30) ? Generation("Pots") :
        elapsed < TimeSpan.FromMilliseconds(60) ? throw new InvalidDataException("fixture pass transition") : Generation("Hellforge")
};
await LinuxZenithStarCatchAutomation.RunCoreAsync(settings, session, default);
Check(session.Moves.Count == 7 && session.Moves[^1].Point == new Point(8, 8), "transient pass transition retries without stale motion and still honors the stop stage");
session = new FakeSession { Foreground = elapsed => elapsed < TimeSpan.FromMilliseconds(20) };
await ThrowsAsync<InvalidOperationException>(() => LinuxZenithStarCatchAutomation.RunCoreAsync(settings, session, default));
Check(session.Moves.Count == 4, "focus loss stops input before any motion or cleanup on the unknown target");
session = new FakeSession { Sample = _ => new(true, true, Size.Empty, "Pots") };
await ThrowsAsync<InvalidDataException>(() => LinuxZenithStarCatchAutomation.RunCoreAsync(settings, session, default));
Check(session.Moves.Count == 0, "missing viewport is never guessed");

using (var cancellation = new CancellationTokenSource())
{
    cancellation.Cancel();
    session = new FakeSession();
    await ThrowsAsync<OperationCanceledException>(() => LinuxZenithStarCatchAutomation.RunCoreAsync(settings, session, cancellation.Token));
    Check(session.Moves.Count == 0 && session.Reads == 0, "pre-cancellation emits no observation or input");
}
using (var cancellation = new CancellationTokenSource())
{
    session = new FakeSession { AfterDelay = elapsed => { if (elapsed >= TimeSpan.FromMilliseconds(20)) cancellation.Cancel(); } };
    await ThrowsAsync<OperationCanceledException>(() => LinuxZenithStarCatchAutomation.RunCoreAsync(settings, session, cancellation.Token));
    Check(session.Moves.Count == 5 && session.Moves[^1].Point == new Point(8, 8), "mid-sweep cancellation rests only inside the still-verified generation window");
}

session = new FakeSession { DelayAdvance = TimeSpan.FromSeconds(30) };
await LinuxZenithStarCatchAutomation.RunCoreAsync(settings, session, default);
Check(session.Elapsed == TimeSpan.FromMinutes(5) && session.Moves.Count == 11, "five-minute safety deadline is bounded with a verified rest point");
foreach ((string selected, string next) in new[]
{
    (AutoCreateZenithStarCatchStage.LifeCrystals, "Statues"),
    (AutoCreateZenithStarCatchStage.Statues, "Buried Chests"),
    (AutoCreateZenithStarCatchStage.BuriedChests, "Surface Chests"),
    (AutoCreateZenithStarCatchStage.GemCaves, "Moss"),
    (AutoCreateZenithStarCatchStage.Pots, "Hellforge"),
    (AutoCreateZenithStarCatchStage.Traps, "Piles")
})
{
    settings.ZenithStarCatchStopStage = selected;
    session = new FakeSession { Sample = elapsed => Generation(elapsed < TimeSpan.FromMilliseconds(30) ? selected : next) };
    await LinuxZenithStarCatchAutomation.RunCoreAsync(settings, session, default);
    Check(session.Elapsed == TimeSpan.FromMilliseconds(30) && session.Moves.Count == 7, "stop-stage contract: " + selected);
}
Console.WriteLine("PASS: deterministic Linux Zenith behavior checks completed.");

static LinuxZenithGenerationSnapshot Generation(string pass) => new(true, true, new Size(320, 220), pass);

static async Task ThrowsAsync<T>(Func<Task> action) where T : Exception
{
    try { await action(); }
    catch (T) { return; }
    throw new InvalidOperationException("Expected exception: " + typeof(T).Name);
}

static void Check(bool value, string label)
{
    if (!value) throw new InvalidOperationException("FAIL: " + label);
    Console.WriteLine("PASS: " + label);
}

static void InspectAssembly(string path)
{
    using FileStream stream = File.OpenRead(path);
    using var pe = new PEReader(stream);
    MetadataReader reader = pe.GetMetadataReader();
    AssemblyDefinition assembly = reader.GetAssemblyDefinition();
    Version version = assembly.Version;
    Check(reader.GetString(assembly.Name) == "Terraria" &&
        LinuxGameSupport.CanAttempt(TerrariaFeature.ForegroundWorldCreation, version.ToString()),
        "native game assembly supports the Linux foreground automation version policy");
    (string Type, string Field, SignatureTypeCode Code, bool Static, string? Target)[] expected =
    [
        ("Terraria.Main", "gameMenu", SignatureTypeCode.Boolean, true, null),
        ("Terraria.WorldGen", "generatingWorld", SignatureTypeCode.Boolean, true, null),
        ("Terraria.GameInput.PlayerInput", "_originalScreenWidth", SignatureTypeCode.Int32, true, null),
        ("Terraria.GameInput.PlayerInput", "_originalScreenHeight", SignatureTypeCode.Int32, true, null),
        ("Terraria.WorldBuilding.WorldGenerator", "CurrentController", SignatureTypeCode.TypeHandle, true, ".Controller"),
        (".Controller", "_generator", SignatureTypeCode.TypeHandle, false, "Terraria.WorldBuilding.WorldGenerator"),
        ("Terraria.WorldBuilding.WorldGenerator", "_currentPass", SignatureTypeCode.TypeHandle, false, "Terraria.WorldBuilding.GenPass"),
        ("Terraria.WorldBuilding.GenPass", "Name", SignatureTypeCode.String, false, null)
    ];
    foreach (var contract in expected)
    {
        TypeDefinition type = reader.TypeDefinitions.Select(reader.GetTypeDefinition)
            .Single(type => $"{reader.GetString(type.Namespace)}.{reader.GetString(type.Name)}" == contract.Type);
        FieldDefinition field = type.GetFields().Select(reader.GetFieldDefinition).Single(field => reader.GetString(field.Name) == contract.Field);
        BlobReader signature = reader.GetBlobReader(field.Signature);
        Check(signature.ReadSignatureHeader().Kind == SignatureKind.Field && signature.ReadSignatureTypeCode() == contract.Code &&
            ((field.Attributes & System.Reflection.FieldAttributes.Static) != 0) == contract.Static, contract.Type + "." + contract.Field + " signature");
        if (contract.Target is not null)
        {
            EntityHandle handle = signature.ReadTypeHandle();
            Check(handle.Kind == HandleKind.TypeDefinition, contract.Field + " has an in-game target type");
            TypeDefinition target = reader.GetTypeDefinition((TypeDefinitionHandle)handle);
            Check($"{reader.GetString(target.Namespace)}.{reader.GetString(target.Name)}" == contract.Target, contract.Field + " target type");
        }
    }
    Console.WriteLine($"PASS: read-only Zenith field contract; assembly version={version}; path={path}");
}

sealed class FakeSession : ILinuxZenithStarCatchSession
{
    public TimeSpan Elapsed { get; private set; }
    public Func<TimeSpan, LinuxZenithGenerationSnapshot> Sample { get; init; } = _ => new(true, true, new Size(320, 220), "Pots");
    public Func<TimeSpan, bool> Foreground { get; init; } = _ => true;
    public Action<TimeSpan>? AfterDelay { get; init; }
    public TimeSpan? DelayAdvance { get; init; }
    public int Reads { get; private set; }
    public int ForegroundChecks { get; private set; }
    public List<(Point Point, Size Screen)> Moves { get; } = [];
    public void RequireForeground()
    {
        ForegroundChecks++;
        if (!Foreground(Elapsed)) throw new InvalidOperationException("fixture focus lost");
    }
    public LinuxZenithGenerationSnapshot Read() { Reads++; return Sample(Elapsed); }
    public void Move(Point point, Size screen) => Moves.Add((point, screen));
    public Task DelayAsync(TimeSpan delay, CancellationToken token)
    {
        Elapsed += DelayAdvance ?? delay;
        AfterDelay?.Invoke(Elapsed);
        token.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }
}
