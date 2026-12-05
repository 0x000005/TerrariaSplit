using Microsoft.Diagnostics.Runtime;
using System.ComponentModel;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Reflection.Metadata;
using System.Runtime.InteropServices;
using System.Text.Json;
using TerrariaSplit.Compatibility;
using TerrariaSplit.MemoryBridge.Protocol;

namespace TerrariaSplit.MemoryBridge;

internal static class Program
{
    private static string runtimeLayoutStage = "Arguments";
    private static int runtimeLayoutProcessId;
    private const int X86ArrayLengthOffset = 0x4;
    private const int X86ArrayFirstElementFallbackOffset = 0x8;
    private const int X86InstanceFieldOffsetBias = 0x4;
    private const int X86ObjectReferenceSize = 4;
    private const int UiStateNestedReferenceScanStart = 0x8;
    private const int UiStateNestedReferenceScanEnd = 0x300;
    private static readonly string[] ZoneBitsByteFieldNames = ["zone1", "zone2", "zone3", "zone4", "zone5"];
    private static readonly IReadOnlyDictionary<string, string> BossNpcFieldByFactKey =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["boss:king-slime:defeated"] = "downedSlimeKing",
            ["boss:eye-of-cthulhu:defeated"] = "downedBoss1",
            ["boss:eater-of-worlds:defeated"] = "downedBoss2",
            ["boss:brain-of-cthulhu:defeated"] = "downedBoss2",
            ["boss:queen-bee:defeated"] = "downedQueenBee",
            ["boss:skeletron:defeated"] = "downedBoss3",
            ["boss:deerclops:defeated"] = "downedDeerclops",
            ["boss:queen-slime:defeated"] = "downedQueenSlime",
            ["boss:destroyer:defeated"] = "downedMechBoss1",
            ["boss:twins:defeated"] = "downedMechBoss2",
            ["boss:skeletron-prime:defeated"] = "downedMechBoss3",
            ["boss:plantera:defeated"] = "downedPlantBoss",
            ["boss:golem:defeated"] = "downedGolemBoss",
            ["boss:duke-fishron:defeated"] = "downedFishron",
            ["boss:empress-of-light:defeated"] = "downedEmpressOfLight",
            ["boss:lunatic-cultist:defeated"] = "downedAncientCultist",
            ["boss:moon-lord:defeated"] = "downedMoonlord"
        };

    private static int Main(string[] args)
    {
        if (args.Length > 0 && string.Equals(args[0], MemoryBridgeCommands.Inject, StringComparison.OrdinalIgnoreCase))
        {
            return InjectorCommand.Run(args[1..]);
        }

        if (args.Length > 0 &&
            string.Equals(args[0], MemoryBridgeCommands.RandomSeedBatch, StringComparison.OrdinalIgnoreCase))
        {
            return RunRandomSeedBatch(args);
        }

        if (args.Length != 2 ||
            !int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int processId))
        {
            WriteResponse(new RuntimeLayoutResponse(false, "usage: runtime-layout <pid>", null));
            return 2;
        }

        if (!string.Equals(args[0], MemoryBridgeCommands.RuntimeLayout, StringComparison.OrdinalIgnoreCase))
        {
            WriteResponse(new RuntimeLayoutResponse(false, "usage: runtime-layout <pid>", null));
            return 2;
        }

        runtimeLayoutProcessId = processId;
        if (Environment.Is64BitProcess)
        {
            WriteResponse(new RuntimeLayoutResponse(false, "MemoryBridge must run as x86", null));
            return 3;
        }

        try
        {
            if (!TryResolveRuntimeLayout(processId, out RuntimeLayoutDto? layout) || layout is null)
            {
                WriteResponse(new RuntimeLayoutResponse(false, "runtime layout unavailable", null));
                return 1;
            }

            WriteResponse(new RuntimeLayoutResponse(true, null, layout));
            return 0;
        }
        catch (InvalidOperationException ex)
        {
            WriteResponse(new RuntimeLayoutResponse(false, ex.Message, null));
            return 1;
        }
        catch (UnauthorizedAccessException ex)
        {
            WriteResponse(new RuntimeLayoutResponse(false, ex.Message, null));
            return 1;
        }
        catch (ClrDiagnosticsException ex)
        {
            WriteResponse(new RuntimeLayoutResponse(false, ex.Message, null));
            return 1;
        }
        catch (Win32Exception ex)
        {
            WriteResponse(new RuntimeLayoutResponse(false, ex.Message, null, NativeErrorCode: ex.NativeErrorCode));
            return 1;
        }
        catch (ArgumentException ex)
        {
            WriteResponse(new RuntimeLayoutResponse(false, ex.Message, null));
            return 1;
        }
        catch (Exception ex)
        {
            WriteResponse(new RuntimeLayoutResponse(false, ex.ToString(), null));
            return 1;
        }
    }

    private static int RunRandomSeedBatch(string[] args)
    {
        if (args.Length != 3 ||
            !int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int processId) ||
            !int.TryParse(args[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int count) ||
            count is < 1 or > 256)
        {
            WriteResponse(new RandomSeedBatchResponse(
                false,
                "usage: random-seed-batch <pid> <count:1..256>",
                null,
                null));
            return 2;
        }

        if (Environment.Is64BitProcess)
        {
            WriteResponse(new RandomSeedBatchResponse(
                false,
                "MemoryBridge must run as x86",
                null,
                null));
            return 3;
        }

        try
        {
            if (!TryPredictRandomSeedBatch(processId, count, out RandomSeedBatchDto? batch) ||
                batch is null)
            {
                WriteResponse(new RandomSeedBatchResponse(
                    false,
                    "Terraria.Main.rand on the UI thread is unavailable",
                    null,
                    null));
                return 1;
            }

            WriteResponse(new RandomSeedBatchResponse(true, null, batch.Seeds, batch.OsThreadId));
            return 0;
        }
        catch (InvalidOperationException ex)
        {
            WriteResponse(new RandomSeedBatchResponse(false, ex.Message, null, null));
            return 1;
        }
        catch (UnauthorizedAccessException ex)
        {
            WriteResponse(new RandomSeedBatchResponse(false, ex.Message, null, null));
            return 1;
        }
        catch (ClrDiagnosticsException ex)
        {
            WriteResponse(new RandomSeedBatchResponse(false, ex.Message, null, null));
            return 1;
        }
        catch (Win32Exception ex)
        {
            WriteResponse(new RandomSeedBatchResponse(false, ex.Message, null, null));
            return 1;
        }
    }

    private static bool TryPredictRandomSeedBatch(
        int targetProcessId,
        int count,
        out RandomSeedBatchDto? batch)
    {
        batch = null;
        using DataTarget target = DataTarget.CreateSnapshotAndAttach(targetProcessId);
        ClrInfo? clrInfo = target.ClrVersions.FirstOrDefault();
        if (clrInfo is null)
        {
            return false;
        }

        using ClrRuntime runtime = clrInfo.CreateRuntime();
        ClrType? mainType = FindType(runtime, "Terraria.Main");
        ClrThreadStaticField? randomField = mainType?.ThreadStaticFields
            .FirstOrDefault(field => string.Equals(field.Name, "rand", StringComparison.Ordinal));
        if (randomField is null)
        {
            return false;
        }

        uint windowThreadId = GetTerrariaWindowThreadId(targetProcessId);
        RandomStateCandidate? selected = null;
        foreach (ClrThread thread in runtime.Threads)
        {
            if (!thread.IsAlive || !randomField.IsInitialized(thread))
            {
                continue;
            }

            ClrObject random = randomField.ReadObject(thread);
            if (!TryReadUnifiedRandom(random, out UnifiedRandomState? state) || state is null)
            {
                continue;
            }

            int score = ScoreRandomThread(thread, windowThreadId);
            if (selected is null || score > selected.Score)
            {
                selected = new RandomStateCandidate(thread.OSThreadId, score, state);
            }
        }

        if (selected is null)
        {
            return false;
        }

        string[] seeds = new string[count];
        for (int index = 0; index < seeds.Length; index++)
        {
            seeds[index] = Next(selected.State)
                .ToString(CultureInfo.InvariantCulture);
        }

        batch = new RandomSeedBatchDto(seeds, selected.OsThreadId);
        return true;
    }

    private static bool TryReadUnifiedRandom(
        ClrObject random,
        out UnifiedRandomState? state)
    {
        state = null;
        if (random.IsNull ||
            !string.Equals(
                random.Type?.Name,
                "Terraria.Utilities.UnifiedRandom",
                StringComparison.Ordinal))
        {
            return false;
        }

        uint inext = random.ReadField<uint>("inext");
        ClrObject seedArrayObject = random.ReadObjectField("SeedArray");
        if (seedArrayObject.IsNull)
        {
            return false;
        }

        ClrArray seedArray = seedArrayObject.AsArray();
        if (seedArray.Length != 56)
        {
            return false;
        }

        int[]? values = seedArray.ReadValues<int>(0, seedArray.Length);
        if (values is null || values.Length != 56)
        {
            return false;
        }

        state = new UnifiedRandomState(inext, values);
        return true;
    }

    private static int ScoreRandomThread(ClrThread thread, uint windowThreadId)
    {
        if (windowThreadId != 0 && thread.OSThreadId == windowThreadId)
        {
            return 100_000;
        }

        int score = 0;
        foreach (ClrStackFrame frame in thread.EnumerateStackTrace(includeContext: false, maxFrames: 64))
        {
            ClrMethod? method = frame.Method;
            if (method is null ||
                !string.Equals(method.Type?.Name, "Terraria.Main", StringComparison.Ordinal))
            {
                continue;
            }

            score = Math.Max(
                score,
                method.Name is "DoUpdate" or "Update" or "Run" ? 10_000 : 1_000);
        }

        return score;
    }

    private static uint GetTerrariaWindowThreadId(int targetProcessId)
    {
        try
        {
            using Process process = Process.GetProcessById(targetProcessId);
            IntPtr window = process.MainWindowHandle;
            if (window == IntPtr.Zero)
            {
                return 0;
            }

            uint threadId = GetWindowThreadProcessId(window, out uint windowProcessId);
            return windowProcessId == (uint)targetProcessId ? threadId : 0;
        }
        catch (InvalidOperationException)
        {
            return 0;
        }
        catch (Win32Exception)
        {
            return 0;
        }
    }

    private static int Next(UnifiedRandomState state)
    {
        uint index = state.Inext + 1;
        if (index > 55)
        {
            index = 1;
        }

        uint subtractIndex = index + 21;
        if (subtractIndex > 55)
        {
            subtractIndex -= 55;
        }

        int value = state.SeedArray[index] - state.SeedArray[subtractIndex];
        if (value == int.MaxValue)
        {
            value--;
        }

        value += (value >> 31) & int.MaxValue;
        state.SeedArray[index] = value;
        state.Inext = index;
        return value;
    }

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(
        IntPtr window,
        out uint processId);

    private static bool TryResolveRuntimeLayout(int targetProcessId, out RuntimeLayoutDto? layout)
    {
        layout = null;
        runtimeLayoutStage = "Process";
        using Process process = Process.GetProcessById(targetProcessId);
        string? version = null;
        try { version = process.MainModule?.FileVersionInfo.FileVersion; }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        { Console.Error.WriteLine($"Game file metadata unavailable; pid={targetProcessId}; error={ex}"); }
        long startTime = process.StartTime.ToUniversalTime().Ticks;
        runtimeLayoutStage = "ClrRuntime";
        using DataTarget target = DataTarget.CreateSnapshotAndAttach(targetProcessId);
        ClrInfo? clrInfo = target.ClrVersions.FirstOrDefault();
        if (clrInfo is null)
        {
            throw new InvalidOperationException($"No CLR runtime is available in Terraria PID {targetProcessId}.");
        }

        using ClrRuntime runtime = clrInfo.CreateRuntime();
        runtimeLayoutStage = "MainType";
        ClrType? mainType = FindType(runtime, "Terraria.Main");
        ClrType? npcType = FindType(runtime, "Terraria.NPC");
        ClrAppDomain? domain = FindDomain(runtime, mainType);
        if (mainType is null || domain is null)
        {
            throw new InvalidOperationException($"Terraria.Main or its application domain is unavailable in PID {targetProcessId}.");
        }
        runtimeLayoutStage = "Version";
        if (!TerrariaFeatureCatalog.TryParseVersion(version, out _))
            version = ReadAssemblyVersion(target, mainType.Module);
        TerrariaFeatureMatch coreCapability = TerrariaFeatureCatalog.Resolve(TerrariaFeature.GameStateDetection, version);
        if (!coreCapability.CanAttempt) throw new InvalidOperationException(coreCapability.Diagnostic);
        runtimeLayoutStage = "CoreLayout";
        CoreLayoutDto core = ResolveCoreLayout(mainType, domain);
        TerrariaFeatureMatch menuCapability = TerrariaFeatureCatalog.Resolve(TerrariaFeature.ForegroundWorldCreation, version);
        bool modernMenu = menuCapability.CanAttempt && menuCapability.Implementation == TerrariaImplementation.StateDrivenMenu;
        RuntimeStartupLayoutDto? startup = null;
        if (modernMenu)
        {
            long splash = GetStaticFieldAddress(mainType, domain, "showSplash");
            long engine = GetStaticFieldAddress(mainType, domain, "IsEngineLoaded");
            bool ready = splash != 0 && engine != 0 &&
                mainType.GetStaticFieldByName("showSplash")!.Read<bool>(domain) == false &&
                mainType.GetStaticFieldByName("IsEngineLoaded")!.Read<bool>(domain);
            if (splash != 0 && engine != 0) startup = new(splash, engine, ready);
            if (startup is { ReadyAtProbe: false })
            {
                // Startup-only result. The controller waits on these two live bools before one full resolution.
                layout = new(version, startTime, core, new(new()), null, null, null, null,
                    new(core.StatusTextStaticFieldAddress, 0, 0, -1, -1, -1, -1, -1, -1, -1, -1), 0, null, startup);
                return core.GameMenuStaticFieldAddress != 0;
            }
        }
        runtimeLayoutStage = "CapabilityLayouts";
        var capabilityErrors = new Dictionary<string, string>(StringComparer.Ordinal);
        T? ResolveOptional<T>(TerrariaFeature feature, Func<T?> resolve) where T : class
        {
            if (!TerrariaFeatureCatalog.Resolve(feature, version).CanAttempt) return null;
            try { return resolve(); }
            catch (InvalidOperationException ex)
            {
                capabilityErrors[feature.ToString()] = ex.Message;
                return null;
            }
        }
        Dictionary<string, long> bossFacts = ResolveOptional(TerrariaFeature.BossAndEventDetection,
            () => ResolveBossFactAddresses(mainType, npcType, domain)) ?? new(StringComparer.OrdinalIgnoreCase);
        PlayerItemLayoutDto? item = ResolveOptional(TerrariaFeature.ItemDetection, () => ResolveItemLayout(runtime, mainType, domain));
        NpcLayoutDto? npc = ResolveOptional(TerrariaFeature.NpcDetection, () => ResolveNpcLayout(runtime, mainType, domain));
        BiomeLayoutDto? biome = ResolveOptional(TerrariaFeature.BiomeDetection, () => ResolveBiomeLayout(runtime, mainType, domain));
        SeedUiLayoutDto? seedUi = ResolveSeedUiLayout(runtime, core.MenuUiStaticFieldAddress);
        WorldGenerationLayoutDto worldGeneration = ResolveWorldGenerationLayout(runtime, core.StatusTextStaticFieldAddress, domain);
        int resolvedFieldCount =
            CountNonZero(core.GameMenuStaticFieldAddress, core.StatusTextStaticFieldAddress, core.MenuUiStaticFieldAddress) +
            bossFacts.Count(pair => pair.Value != 0) +
            CountItemFields(item) +
            CountNpcFields(npc) +
            CountBiomeFields(biome) +
            CountSeedFields(seedUi) +
            CountWorldGenerationFields(worldGeneration);

        MenuAutomationLayoutDto? menu = modernMenu
            ? ResolveOptional(TerrariaFeature.ForegroundWorldCreation, () => ResolveMenuAutomation(runtime, mainType, domain)) : null;
        if (process.HasExited) throw new InvalidOperationException("Terraria exited during layout discovery.");
        layout = new RuntimeLayoutDto(
            version,
            startTime,
            core,
            new BossLayoutDto(bossFacts),
            item,
            npc,
            biome,
            seedUi,
            worldGeneration,
            resolvedFieldCount,
            menu,
            startup,
            capabilityErrors);
        return core.GameMenuStaticFieldAddress != 0 || resolvedFieldCount > 0;
    }

    private static MenuAutomationLayoutDto ResolveMenuAutomation(ClrRuntime runtime, ClrType main, ClrAppDomain domain)
    {
        var statics = new Dictionary<string, long>();
        foreach (string name in new[] { "MenuUI", "gameMenu", "menuMode", "mouseLeft", "mouseLeftRelease", "maxTilesX", "ActiveWorldFileData", "ActivePlayerFileData", "inputText", "_uiScaleUsed" })
            statics[name] = GetStaticFieldAddress(main, domain, name);
        ClrType? inputType = main.Module.GetTypeByName("Terraria.GameInput.PlayerInput");
        foreach ((string key, string name) in new[] { ("ScreenWidth", "_originalScreenWidth"), ("ScreenHeight", "_originalScreenHeight"),
            ("MouseX", "_originalMouseX"), ("MouseY", "_originalMouseY") })
            statics[key] = inputType is null ? 0 : GetStaticFieldAddress(inputType, domain, name);
        ClrType? menuHandler = main.Module.GetTypeByName("Terraria.UI.Gamepad.GamepadMainMenuHandler");
        statics["MainMenuPositions"] = menuHandler is null ? 0 : GetStaticFieldAddress(menuHandler, domain, "MenuItemPositions");
        statics["MainMenuLastDrew"] = menuHandler is null ? 0 : GetStaticFieldAddress(menuHandler, domain, "LastDrew");
        ClrType? worldGen = main.Module.GetTypeByName("Terraria.WorldGen");
        statics["Evil"] = worldGen is null ? 0 : GetStaticFieldAddress(worldGen, domain, "WorldGenParam_Evil");
        statics["generatingWorld"] = worldGen is null ? 0 : GetStaticFieldAddress(worldGen, domain, "generatingWorld");
        var fields = new Dictionary<string, int>();
        var types = new Dictionary<string, long>();
        void Add(string key, string typeName, params string[] names)
        {
            ClrType? type = main.Module.GetTypeByName(typeName);
            if (type is null) return;
            types[key] = unchecked((long)type.MethodTable);
            foreach (string name in names) fields[key + "." + name] = GetOptionalFieldOffset(type, name);
        }
        Add("UI", "Terraria.UI.UserInterface", "_currentState", "_isStateDirty", "_clickDisabledTimeRemaining", "_lastElementHover", "LeftMouse", "MousePosition");
        Add("WorldData", "Terraria.IO.WorldFileData", "GameMode");
        Add("Pointer", "Terraria.UI.UserInterface+InputPointerCache", "WasDown", "LastDown");
        Add("Element", "Terraria.UI.UIElement", "Elements", "_dimensions", "_snapPoint");
        Add("Snap", "Terraria.UI.SnapPoint", "Name", "<Id>k__BackingField");
        Add("PlayerSelect", "Terraria.GameContent.UI.States.UICharacterSelect", "_newPanel");
        Add("WorldSelect", "Terraria.GameContent.UI.States.UIWorldSelect", "_newPanel");
        // Optional post-generation hover fields must not disable ordinary menu automation.
        Add("WorldListItem", "Terraria.GameContent.UI.Elements.UIWorldListItem");
        Add("WorldListItemData", "Terraria.GameContent.UI.Elements.AWorldListItem", "_data");
        Add("Character", "Terraria.GameContent.UI.States.UICharacterCreation", "_player", "_selectedPicker",
            "_charInfoCategoryButton", "_clothingStylesCategoryButton", "_pasteTemplateButton");
        Add("World", "Terraria.GameContent.UI.States.UIWorldCreation", "_optionSeed", "_secretSeedTextsEntered",
            "_sizeButtons", "_difficultyButtons", "_evilButtons", "_seedPlate", "_advancedSeedButton");
        Add("Advanced", "Terraria.GameContent.UI.States.UIWorldCreationAdvanced", "_creationState", "_randomButton", "_seedPlate", "_seedButtons", "_backButton");
        Add("Keyboard", "Terraria.GameContent.UI.States.UIVirtualKeyboard", "_textBox", "_canSubmit", "_submitButton", "_submitButton2", "outerLayer1", "outerLayer2");
        Add("TextBox", "Terraria.GameContent.UI.Elements.UITextBox", "_text", "_maxLength");
        Add("FileData", "Terraria.IO.FileData", "_path");
        Add("Player", "Terraria.Player", "difficulty", "hair", "skinVariant", "voiceVariant", "voicePitchOffset", "hairColor", "skinColor", "shirtColor", "underShirtColor", "pantsColor", "shoeColor", "eyeColor");
        Add("Option", "Terraria.WorldBuilding.AWorldGenerationOption", "_enabled");
        ClrType? optionsType = main.Module.GetTypeByName("Terraria.WorldBuilding.WorldGenerationOptions");
        statics["WorldOptions"] = optionsType is null ? 0 : GetStaticFieldAddress(optionsType, domain, "_options");
        ClrStaticField? optionsField = optionsType?.GetStaticFieldByName("_options");
        ClrObject options = optionsField is null ? default : optionsField.ReadObject(domain);
        // Resolve the actual List<reference> object, not an array field's incomplete ComponentType.
        // List<string> uses the same reference-generic layout for the secret-seed text list.
        fields["ReferenceList._items"] = GetOptionalFieldOffset(options.IsNull ? null : options.Type, "_items");
        fields["ReferenceList._size"] = GetOptionalFieldOffset(options.IsNull ? null : options.Type, "_size");
        string[] seedOptionTypes = ["Normal", "NotTheBees", "Drunk", "Anniversary", "DontStarve", "ForTheWorthy",
            "NoTraps", "Remix", "Everything", "Skyblock"];
        for (int i = 0; i < seedOptionTypes.Length; i++)
            Add("SeedOption." + i, "Terraria.WorldBuilding.WorldSeedOption_" + seedOptionTypes[i]);
        ClrType? keyboardType = main.GetStaticFieldByName("inputText")?.Type;
        if (keyboardType is not null) types["KeyboardState"] = unchecked((long)keyboardType.MethodTable);
        int[] words = keyboardType?.Fields.Where(f => f.Type?.Name == "System.UInt32")
            .OrderBy(f => f.Offset).Select(f => f.Offset).ToArray() ?? [];
        return new MenuAutomationLayoutDto(statics, fields, types, words);
    }

    private static CoreLayoutDto ResolveCoreLayout(ClrType mainType, ClrAppDomain domain)
    {
        return new CoreLayoutDto(
            GetStaticFieldAddress(mainType, domain, "gameMenu"),
            GetStaticFieldAddress(mainType, domain, "statusText"),
            GetStaticFieldAddress(mainType, domain, "MenuUI"));
    }

    private static Dictionary<string, long> ResolveBossFactAddresses(
        ClrType mainType,
        ClrType? npcType,
        ClrAppDomain domain)
    {
        Dictionary<string, long> addresses = new(StringComparer.OrdinalIgnoreCase);
        addresses["boss:wall-of-flesh:defeated"] = GetStaticFieldAddress(mainType, domain, "hardMode");
        if (npcType is null)
        {
            return addresses;
        }

        foreach ((string factKey, string fieldName) in BossNpcFieldByFactKey)
        {
            addresses[factKey] = GetStaticFieldAddress(npcType, domain, fieldName);
        }

        return addresses;
    }

    private static PlayerItemLayoutDto? ResolveItemLayout(ClrRuntime runtime, ClrType mainType, ClrAppDomain domain)
    {
        ClrType? playerType = FindType(runtime, "Terraria.Player");
        ClrType? chestType = FindType(runtime, "Terraria.Chest");
        ClrType? itemType = FindType(runtime, "Terraria.Item");
        if (playerType is null || chestType is null || itemType is null)
        {
            return null;
        }

        long playerStaticAddress = GetStaticFieldAddress(mainType, domain, "player");
        long myPlayerStaticAddress = GetStaticFieldAddress(mainType, domain, "myPlayer");
        long mouseItemStaticAddress = GetStaticFieldAddress(mainType, domain, "mouseItem");
        if (playerStaticAddress == 0 || myPlayerStaticAddress == 0 || mouseItemStaticAddress == 0)
        {
            return null;
        }

        int arrayFirstElementOffset = TryGetArrayFirstElementOffset(mainType, domain, "player") ??
            X86ArrayFirstElementFallbackOffset;
        return new PlayerItemLayoutDto(
            playerStaticAddress,
            myPlayerStaticAddress,
            mouseItemStaticAddress,
            GetRequiredFieldOffset(playerType, "armor"),
            GetRequiredFieldOffset(playerType, "dye"),
            GetRequiredFieldOffset(playerType, "miscEquips"),
            GetRequiredFieldOffset(playerType, "miscDyes"),
            GetRequiredFieldOffset(playerType, "trashItem"),
            GetRequiredFieldOffset(playerType, "inventory"),
            GetRequiredFieldOffset(playerType, "bank"),
            GetRequiredFieldOffset(playerType, "bank2"),
            GetRequiredFieldOffset(playerType, "bank3"),
            GetRequiredFieldOffset(playerType, "bank4"),
            GetRequiredFieldOffset(chestType, "item"),
            GetRequiredFieldOffset(itemType, "type"),
            GetRequiredFieldOffset(itemType, "stack"),
            X86ArrayLengthOffset,
            arrayFirstElementOffset,
            X86ObjectReferenceSize);
    }

    private static NpcLayoutDto? ResolveNpcLayout(ClrRuntime runtime, ClrType mainType, ClrAppDomain domain)
    {
        ClrType? npcType = FindType(runtime, "Terraria.NPC");
        if (npcType is null)
        {
            return null;
        }

        long npcStaticAddress = GetStaticFieldAddress(mainType, domain, "npc");
        if (npcStaticAddress == 0)
        {
            return null;
        }

        int arrayFirstElementOffset = TryGetArrayFirstElementOffset(mainType, domain, "npc") ??
            X86ArrayFirstElementFallbackOffset;
        return new NpcLayoutDto(
            npcStaticAddress,
            GetRequiredFieldOffset(npcType, "type"),
            GetRequiredFieldOffset(npcType, "active"),
            GetRequiredFieldOffset(npcType, "townNPC"),
            GetRequiredFieldOffset(npcType, "homeless"),
            GetRequiredFieldOffset(npcType, "homeTileX"),
            GetRequiredFieldOffset(npcType, "homeTileY"),
            X86ArrayLengthOffset,
            arrayFirstElementOffset,
            X86ObjectReferenceSize);
    }

    private static BiomeLayoutDto? ResolveBiomeLayout(ClrRuntime runtime, ClrType mainType, ClrAppDomain domain)
    {
        ClrType? playerType = FindType(runtime, "Terraria.Player");
        if (playerType is null)
        {
            return null;
        }

        long playerStaticAddress = GetStaticFieldAddress(mainType, domain, "player");
        long myPlayerStaticAddress = GetStaticFieldAddress(mainType, domain, "myPlayer");
        if (playerStaticAddress == 0 || myPlayerStaticAddress == 0)
        {
            return null;
        }

        Dictionary<string, int> zoneBitsByteFieldOffsets = ResolveZoneBitsByteFieldOffsets(playerType);
        if (zoneBitsByteFieldOffsets.Count == 0)
        {
            return null;
        }

        int arrayFirstElementOffset = TryGetArrayFirstElementOffset(mainType, domain, "player") ??
            X86ArrayFirstElementFallbackOffset;
        return new BiomeLayoutDto(
            playerStaticAddress,
            myPlayerStaticAddress,
            zoneBitsByteFieldOffsets,
            X86ArrayLengthOffset,
            arrayFirstElementOffset,
            X86ObjectReferenceSize);
    }

    private static SeedUiLayoutDto? ResolveSeedUiLayout(ClrRuntime runtime, long menuUiStaticFieldAddress)
    {
        ClrType? userInterfaceType = FindType(runtime, "Terraria.UI.UserInterface");
        ClrType? worldCreationType = FindType(runtime, "Terraria.GameContent.UI.States.UIWorldCreation");
        ClrType? worldCreationAdvancedType = FindType(runtime, "Terraria.GameContent.UI.States.UIWorldCreationAdvanced");
        ClrType? characterNameButtonType = FindType(runtime, "Terraria.GameContent.UI.Elements.UICharacterNameButton");
        if (menuUiStaticFieldAddress == 0 ||
            userInterfaceType is null ||
            worldCreationType is null ||
            characterNameButtonType is null ||
            !TryGetFieldOffset(userInterfaceType, "_currentState", out int currentStateOffset) ||
            !TryGetFieldOffset(worldCreationType, "_optionwWorldName", out int worldNameOffset) ||
            !TryGetFieldOffset(worldCreationType, "_optionSeed", out int seedOffset) ||
            !TryGetFieldOffset(worldCreationType, "_namePlate", out int namePlateOffset) ||
            !TryGetFieldOffset(worldCreationType, "_seedPlate", out int seedPlateOffset) ||
            !TryGetFieldOffset(characterNameButtonType, "actualContents", out int actualContentsOffset))
        {
            return null;
        }

        int advancedCreationStateOffset = -1;
        int advancedSeedPlateOffset = -1;
        if (worldCreationAdvancedType is not null)
        {
            _ = TryGetFieldOffset(worldCreationAdvancedType, "_creationState", out advancedCreationStateOffset);
            _ = TryGetFieldOffset(worldCreationAdvancedType, "_seedPlate", out advancedSeedPlateOffset);
        }

        return new SeedUiLayoutDto(
            menuUiStaticFieldAddress,
            currentStateOffset,
            UiStateNestedReferenceScanStart,
            UiStateNestedReferenceScanEnd,
            advancedCreationStateOffset,
            advancedSeedPlateOffset,
            worldNameOffset,
            seedOffset,
            namePlateOffset,
            seedPlateOffset,
            actualContentsOffset,
            X86ObjectReferenceSize);
    }

    private static WorldGenerationLayoutDto ResolveWorldGenerationLayout(
        ClrRuntime runtime,
        long statusTextStaticFieldAddress,
        ClrAppDomain domain)
    {
        ClrType? worldGeneratorType = FindType(runtime, "Terraria.WorldBuilding.WorldGenerator");
        ClrType? generationProgressType = FindType(runtime, "Terraria.WorldBuilding.GenerationProgress");
        ClrType? controllerType = FindType(runtime, "Terraria.WorldBuilding.WorldGenerator+Controller");
        ClrType? genPassType = FindType(runtime, "Terraria.WorldBuilding.GenPass");

        long currentGenerationProgressAddress = worldGeneratorType is null
            ? 0
            : GetStaticFieldAddress(worldGeneratorType, domain, "CurrentGenerationProgress");
        long currentControllerAddress = worldGeneratorType is null
            ? 0
            : GetStaticFieldAddress(worldGeneratorType, domain, "CurrentController");

        return new WorldGenerationLayoutDto(
            statusTextStaticFieldAddress,
            currentGenerationProgressAddress,
            currentControllerAddress,
            GetOptionalFieldOffset(generationProgressType, "_message"),
            GetOptionalFieldOffset(generationProgressType, "_value"),
            GetOptionalFieldOffset(generationProgressType, "_totalWeightedProgress"),
            GetOptionalFieldOffset(generationProgressType, "TotalWeight"),
            GetOptionalFieldOffset(generationProgressType, "CurrentPassWeight"),
            GetOptionalFieldOffset(controllerType, "_generator"),
            GetOptionalFieldOffset(worldGeneratorType, "_currentPass"),
            GetOptionalFieldOffset(genPassType, "Name"));
    }

    private static ClrAppDomain? FindDomain(ClrRuntime runtime, ClrType? mainType)
    {
        if (mainType is null)
        {
            return null;
        }

        ClrStaticField? gameMenuStatic = mainType.GetStaticFieldByName("gameMenu");
        return runtime.AppDomains.FirstOrDefault(appDomain =>
                gameMenuStatic?.IsInitialized(appDomain) == true) ??
            runtime.AppDomains.FirstOrDefault();
    }

    private static ClrType? FindType(ClrRuntime runtime, string typeName)
    {
        foreach (ClrModule module in runtime.EnumerateModules())
        {
            ClrType? type = module.GetTypeByName(typeName);
            if (type is not null)
            {
                return type;
            }
        }

        return null;
    }

    private static long GetStaticFieldAddress(ClrType type, ClrAppDomain domain, string fieldName)
    {
        ClrStaticField? field = type.GetStaticFieldByName(fieldName);
        if (field is null || !field.IsInitialized(domain))
        {
            return 0;
        }

        return unchecked((long)field.GetAddress(domain));
    }

    private static int GetRequiredFieldOffset(ClrType type, string fieldName)
    {
        if (!TryGetFieldOffset(type, fieldName, out int offset))
        {
            throw new InvalidOperationException($"Missing CLR field {type.Name}.{fieldName}.");
        }

        return offset;
    }

    private static int GetOptionalFieldOffset(ClrType? type, string fieldName)
    {
        return type is not null && TryGetFieldOffset(type, fieldName, out int offset)
            ? offset
            : -1;
    }

    private static bool TryGetFieldOffset(ClrType type, string fieldName, out int offset)
    {
        ClrInstanceField? field = type.GetFieldByName(fieldName);
        for (ClrType? parent = type.BaseType; field is null && parent is not null; parent = parent.BaseType)
            field = parent.GetFieldByName(fieldName);
        if (field is null)
        {
            offset = -1;
            return false;
        }

        offset = field.Offset + X86InstanceFieldOffsetBias;
        return true;
    }

    private static Dictionary<string, int> ResolveZoneBitsByteFieldOffsets(ClrType playerType)
    {
        Dictionary<string, int> offsets = new(StringComparer.OrdinalIgnoreCase);
        foreach (string zoneFieldName in ZoneBitsByteFieldNames)
        {
            if (TryGetFieldOffset(playerType, zoneFieldName, out int offset))
            {
                offsets[zoneFieldName] = offset;
            }
        }

        return offsets;
    }

    private static int? TryGetArrayFirstElementOffset(ClrType mainType, ClrAppDomain domain, string staticFieldName)
    {
        ClrStaticField? staticField = mainType.GetStaticFieldByName(staticFieldName);
        if (staticField is null || !staticField.IsInitialized(domain))
        {
            return null;
        }

        ClrObject arrayObject = staticField.ReadObject(domain);
        if (arrayObject.IsNull)
        {
            return null;
        }

        ClrArray array = arrayObject.AsArray();
        if (array.Length <= 0)
        {
            return X86ArrayFirstElementFallbackOffset;
        }

        ulong elementAddress = array.Type.GetArrayElementAddress(array.Address, 0);
        return elementAddress >= array.Address
            ? checked((int)(elementAddress - array.Address))
            : null;
    }

    private static int CountNonZero(params long[] addresses)
    {
        return addresses.Count(address => address != 0);
    }

    private static int CountItemFields(PlayerItemLayoutDto? item)
    {
        return item is null
            ? 0
            : CountNonZero(
                item.PlayerArrayStaticFieldAddress,
                item.MyPlayerStaticFieldAddress,
                item.MouseItemStaticFieldAddress) + 16;
    }

    private static int CountNpcFields(NpcLayoutDto? npc)
    {
        return npc is null
            ? 0
            : CountNonZero(npc.NpcArrayStaticFieldAddress) + 9;
    }

    private static int CountBiomeFields(BiomeLayoutDto? biome)
    {
        return biome is null
            ? 0
            : CountNonZero(biome.PlayerArrayStaticFieldAddress, biome.MyPlayerStaticFieldAddress) +
                (biome.ZoneBitsByteFieldOffsets?.Count ?? 0) + 3;
    }

    private static int CountSeedFields(SeedUiLayoutDto? seedUi)
    {
        return seedUi is null
            ? 0
            : CountNonZero(seedUi.MenuUiStaticFieldAddress) + 11;
    }

    private static int CountWorldGenerationFields(WorldGenerationLayoutDto worldGeneration)
    {
        return CountNonZero(
                worldGeneration.StatusTextStaticFieldAddress,
                worldGeneration.CurrentGenerationProgressStaticFieldAddress,
                worldGeneration.CurrentControllerStaticFieldAddress) +
            CountPresentOffsets(
                worldGeneration.GenerationProgressMessageFieldOffset,
                worldGeneration.GenerationProgressValueFieldOffset,
                worldGeneration.GenerationProgressTotalWeightedProgressFieldOffset,
                worldGeneration.GenerationProgressTotalWeightFieldOffset,
                worldGeneration.GenerationProgressCurrentPassWeightFieldOffset,
                worldGeneration.ControllerGeneratorFieldOffset,
                worldGeneration.WorldGeneratorCurrentPassFieldOffset,
                worldGeneration.GenPassNameFieldOffset);
    }

    private static int CountPresentOffsets(params int[] offsets)
    {
        return offsets.Count(offset => offset >= 0);
    }

    private static string ReadAssemblyVersion(DataTarget target, ClrModule module)
    {
        const ulong maximumMetadataLength = 64 * 1024 * 1024;
        if (module.MetadataAddress == 0 || module.MetadataLength == 0 || module.MetadataLength > maximumMetadataLength)
            throw new InvalidOperationException("The Terraria CLR assembly metadata is unavailable or invalid.");
        byte[] metadata = new byte[checked((int)module.MetadataLength)];
        if (target.DataReader.Read(module.MetadataAddress, metadata) != metadata.Length)
            throw new InvalidOperationException("The Terraria CLR assembly metadata could not be read completely.");
        using MetadataReaderProvider provider = MetadataReaderProvider.FromMetadataImage(ImmutableArray.CreateRange(metadata));
        return provider.GetMetadataReader().GetAssemblyDefinition().Version.ToString();
    }

    private static void WriteResponse(RuntimeLayoutResponse response)
    {
        WriteResponse<RuntimeLayoutResponse>(response with
        {
            ProtocolVersion = MemoryBridgeProtocol.Version,
            TargetProcessId = runtimeLayoutProcessId,
            ErrorStage = response.Success ? null : runtimeLayoutStage,
            BridgeVersion = typeof(Program).Assembly.GetName().Version?.ToString()
        });
    }

    private static void WriteResponse<T>(T response)
    {
        Console.WriteLine(JsonSerializer.Serialize(response));
    }
}

internal sealed record RandomSeedBatchDto(
    IReadOnlyList<string> Seeds,
    uint OsThreadId);

internal sealed record RandomStateCandidate(
    uint OsThreadId,
    int Score,
    UnifiedRandomState State);

internal sealed class UnifiedRandomState(uint inext, int[] seedArray)
{
    public uint Inext { get; set; } = inext;

    public int[] SeedArray { get; } = seedArray;
}
