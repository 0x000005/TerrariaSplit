using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Text.Json;
using TerrariaSplit.Linux.Compatibility;
using TerrariaSplit.MemoryBridge.Payload;

int checks = 0;
ClipboardJourney();
ProcessIdentityJourney();
CheckThrows<BadImageFormatException>(() => LinuxTerrariaCompatibilityInspector.Inspect(Array.Empty<byte>()));
CheckThrows<BadImageFormatException>(() => LinuxTerrariaCompatibilityInspector.Inspect(new byte[1024]));
CheckThrows<BadImageFormatException>(() => LinuxTerrariaCompatibilityInspector.Inspect(Fixture("NotTerraria", "1.4.6.2")));

foreach (string version in new[] { "1.4.6.1", "1.4.6.2", "1.4.6.99" })
{
    LinuxTerrariaCompatibilityReport report = LinuxTerrariaCompatibilityInspector.Inspect(Fixture("Terraria", version));
    Check(report.Race.VersionFamilyMatches, "The supported race family should route to static checking.");
    Check(report.Race.RequiredHookCount > 0 && report.Race.MatchedHookCount == 1, "The exact managed SelectPlayer signature should match.");
    Check(!report.Race.StaticContractSatisfied, "Missing race hooks must fail static validation.");
}
foreach (string version in new[] { "1.4.5.8", "1.4.7.0" })
{
    LinuxTerrariaCompatibilityReport report = LinuxTerrariaCompatibilityInspector.Inspect(Fixture("Terraria", version));
    Check(!report.Race.VersionFamilyMatches, "Race must not extend beyond the 1.4.6 family.");
}
Check(LinuxTerrariaCompatibilityInspector.Inspect(Fixture("Terraria", "1.4.6.2", duplicateHook: true)).Race.MatchedHookCount == 0,
    "An ambiguous method identity must not satisfy a hook.");
Check(LinuxTerrariaCompatibilityInspector.Inspect(Fixture("Terraria", "1.4.6.2", genericHook: true)).Race.MatchedHookCount == 0,
    "An open generic method must not satisfy a hook.");

if (args.Length > 0)
{
    if (args.Length != 2 || args[0] is not ("--native" or "--inspect"))
        throw new ArgumentException("Usage: [--native <Terraria.exe> | --inspect <Terraria.exe>]");
    string path = args[1];
    byte[] before = File.ReadAllBytes(path);
    if (args[0] == "--native")
    {
        using var gameImage = new ManagedTerrariaImage(before);
        if (gameImage.AssemblyReferences.Any(reference => reference.StartsWith("FNA, ", StringComparison.Ordinal)))
        {
            using var fna = new ManagedTerrariaImage(File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(path)!, "FNA.dll")));
            Check(fna.Methods.Any(method => method.Identity == "SDL3.SDL.SDL_GetClipboardText()" && method.IsStatic && method.ReturnType == "System.String"),
                "FNA must expose the native raw clipboard text getter.");
            Check(fna.Methods.Any(method => method.Identity == "SDL3.SDL.SDL_GetClipboardMimeTypes(System.UIntPtr&)" && method.IsStatic && method.ReturnType == "System.IntPtr"),
                "FNA must expose native clipboard format enumeration.");
            Check(fna.Methods.Any(method => method.Identity == "SDL3.SDL.SDL_free(System.IntPtr)" && method.IsStatic && method.ReturnType == "System.Void"),
                "FNA must expose the matching native clipboard allocation release.");
        }
    }
    LinuxTerrariaCompatibilityReport report = LinuxTerrariaCompatibilityInspector.Inspect(path);
    Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    if (args[0] == "--inspect")
    {
        Check(before.SequenceEqual(File.ReadAllBytes(path)), "Offline inspection must not modify the game file.");
        Console.WriteLine($"PASS: {checks} Linux compatibility checks; inspection did not load the game.");
        return;
    }
    Check(report.AssemblyName == "Terraria", "The native audit requires Terraria.");
    Check(report.Race.VersionFamilyMatches, "The native audit requires Terraria 1.4.6.x.");
    Check(report.Race.StaticContractSatisfied, "The native race metadata contract did not match: " +
        string.Join(", ", report.Race.MissingOrInvalidHooks.Concat(report.Race.MissingSupplementalMembers)));
    Check(report.Sha256 == Convert.ToHexStringLower(SHA256.HashData(before)), "The inspected fingerprint must match.");
    Check(before.SequenceEqual(File.ReadAllBytes(path)), "Offline inspection must not modify the game file.");
}
Console.WriteLine($"PASS: {checks} Linux compatibility checks.");

void Check(bool condition, string message)
{
    checks++;
    if (!condition) throw new InvalidOperationException(message);
}

void CheckThrows<T>(Action action) where T : Exception
{
    checks++;
    try { action(); }
    catch (T) { return; }
    throw new InvalidOperationException("Expected " + typeof(T).Name);
}

void ClipboardJourney()
{
    RaceClipboardScope.RequirePlainTextFormats(Array.Empty<string>());
    RaceClipboardScope.RequirePlainTextFormats(["text/plain;charset=utf-8", "UTF8_STRING", "TARGETS"]);
    CheckThrows<InvalidOperationException>(() => RaceClipboardScope.RequirePlainTextFormats(["text/plain", "text/html"]));
    CheckThrows<InvalidOperationException>(() => RaceClipboardScope.RequirePlainTextFormats(["image/png"]));
    CheckThrows<InvalidOperationException>(() => RaceClipboardScope.RequirePlainTextFormats(["application/unknown"]));
    string clipboard = "original";
    int pastes = 0;
    RaceClipboardScope.Apply("template", () => clipboard, value => clipboard = value, () =>
    {
        Check(clipboard == "template", "The game paste must see the requested template.");
        pastes++;
    });
    Check(clipboard == "original" && pastes == 1, "A successful template paste must restore the previous text.");
    RaceClipboardScope.Apply("template", () => clipboard, value => clipboard = value, () => clipboard = "third-party");
    Check(clipboard == "third-party", "A newer third-party clipboard value must survive restoration.");
    clipboard = string.Empty;
    RaceClipboardScope.Apply("template", () => clipboard, value => clipboard = value, () => { });
    Check(clipboard.Length == 0, "An empty clipboard must be restored as empty.");
    clipboard = "original";
    CheckThrows<InvalidOperationException>(() => RaceClipboardScope.Apply("template", () => clipboard,
        value => clipboard = value, () => throw new InvalidOperationException("paste failed")));
    Check(clipboard == "original", "A failed game paste must restore the previous text.");
    int writes = 0;
    clipboard = "original";
    CheckThrows<InvalidOperationException>(() => RaceClipboardScope.Apply("template", () => clipboard,
        value => { writes++; clipboard = "concurrent"; }, () => pastes++));
    Check(writes == 1 && clipboard == "concurrent" && pastes == 1,
        "A clipboard replacement before paste must abort without restoring over the new value.");
    clipboard = "first\r\nsecond\t";
    RaceClipboardScope.Apply("{\r\n  \"version\": 1\r\n}", () => clipboard, text => clipboard = text, () => { });
    Check(clipboard == "first\r\nsecond\t", "The raw-text scope must preserve multi-line and control-character text exactly.");
    writes = 0;
    CheckThrows<InvalidOperationException>(() => RaceClipboardScope.Apply("template", () => clipboard,
        text => { writes++; clipboard = text; }, () => { },
        () => RaceClipboardScope.RequirePlainTextFormats(["image/png"])));
    Check(writes == 0 && clipboard == "first\r\nsecond\t", "Unsupported formats must fail before a clipboard write.");
    bool becameRich = false;
    CheckThrows<InvalidOperationException>(() => RaceClipboardScope.Apply("template", () => clipboard,
        text => { writes++; clipboard = text; }, () => { becameRich = true; clipboard = "new image payload"; },
        () => RaceClipboardScope.RequirePlainTextFormats(becameRich ? ["image/png"] : ["text/plain"])));
    Check(writes == 1 && clipboard == "new image payload", "A new non-text payload must not be overwritten during restoration.");
}

void ProcessIdentityJourney()
{
    Check(LinuxRaceSessionContext.IsLinuxX64Process() == (OperatingSystem.IsLinux() &&
        System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64),
        "The native stat ABI must be restricted to Linux x64.");
    string[] fields = Enumerable.Repeat("0", 20).ToArray();
    fields[0] = "S";
    fields[19] = "12345";
    Check(LinuxRaceSessionContext.TryReadStartTime("100 (name with ) spaces) " + string.Join(" ", fields), out string ticks) && ticks == "12345",
        "The raw proc start ticks must be read after the process name's final parenthesis.");
    fields[0] = "Z";
    Check(!LinuxRaceSessionContext.TryReadStartTime("100 (zombie) " + string.Join(" ", fields), out _),
        "A zombie must not count as a live host.");
    Check(!LinuxRaceSessionContext.TryReadStartTime("invalid", out _), "Malformed process stat data must fail closed.");
    Check(!LinuxRaceSessionContext.TryCreate(1, "0", "/", out _), "A broad root and an invalid identity must be rejected.");
}

static byte[] Fixture(string name, string version, bool duplicateHook = false, bool genericHook = false)
{
    var assembly = new PersistedAssemblyBuilder(new AssemblyName(name) { Version = new Version(version) }, typeof(object).Assembly);
    ModuleBuilder module = assembly.DefineDynamicModule(name);
    Type fileData = module.DefineType("Terraria.IO.PlayerFileData", TypeAttributes.Public).CreateType()!;
    TypeBuilder main = module.DefineType("Terraria.Main", TypeAttributes.Public);
    MethodBuilder select = main.DefineMethod("SelectPlayer", MethodAttributes.Public | MethodAttributes.Static, typeof(void), [fileData]);
    if (genericHook) select.DefineGenericParameters("T");
    select.GetILGenerator().Emit(OpCodes.Ret);
    if (duplicateHook)
        main.DefineMethod("SelectPlayer", MethodAttributes.Public | MethodAttributes.Static, typeof(void), [fileData])
            .GetILGenerator().Emit(OpCodes.Ret);
    main.DefineMethod("SelectPlayer", MethodAttributes.Public | MethodAttributes.Static, typeof(void), [typeof(int)])
        .GetILGenerator().Emit(OpCodes.Ret);
    main.CreateType();
    using var stream = new MemoryStream();
    assembly.Save(stream);
    return stream.ToArray();
}
