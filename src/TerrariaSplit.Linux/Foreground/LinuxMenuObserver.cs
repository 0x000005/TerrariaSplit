using System.Buffers.Binary;
using System.Drawing;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Text;
using TerrariaSplit.Linux.Compatibility;
using TerrariaSplit.Linux.Observation;
using TerrariaSplit.Terraria.Automation;

namespace TerrariaSplit.Linux.Foreground;

internal sealed record LinuxMenuSnapshot(TerrariaMenuPage Page, ulong State, ulong Ui, bool Ready,
    bool MouseDown, ulong Hover, PointF Cursor, float Scale, Size Screen, int Width, int Mode, int Evil,
    int? PlayerDifficulty, int? CharacterCategory, string? Text, int? TextLimit, bool CanSubmit, string? Seed,
    string? ActiveWorldPath, string Detail) : ICreationSnapshot
{
    public string? ActivePlayerPath { get; init; }
    public bool SeedTextIsSpecial { get; init; }
    public bool UiMouseDown { get; init; }
    public ulong LastMouseDown { get; init; }
    public MenuPointer<ulong> Pointer => new(Cursor, Scale, Page != TerrariaMenuPage.Main, Hover);
    public bool SameLayoutAs(LinuxMenuSnapshot other) => Page == other.Page && Ui == other.Ui &&
        State == other.State && Scale == other.Scale && Screen == other.Screen;

    public string DescribeLayoutChange(LinuxMenuSnapshot after) =>
        $"page={Page}->{after.Page}; uiChanged={Ui != after.Ui}; stateChanged={State != after.State}; " +
        $"screen={Screen}->{after.Screen}; uiScale={Scale}->{after.Scale}";
}

internal readonly record struct LinuxMenuButton(Point Point, ulong Element, string Source);
internal sealed class LinuxMenuScrollRequiredException(SaveListScroll scroll) : IOException("The exact save entry is outside its live list viewport.")
{
    public SaveListScroll Scroll { get; } = scroll;
}

internal interface ILinuxMenuReader
{
    LinuxMenuSnapshot Read();
    LinuxMenuButton Locate(LinuxMenuSnapshot menu, string target, int index = 0, string? filePath = null);
    bool HoverMatches(LinuxMenuSnapshot menu, ulong element);
}

/// <summary>Reads the game's actual completed UI tree and frame-published main-menu positions.</summary>
internal sealed class LinuxMenuObserver(LinuxTerrariaProcessInfo process) : ILinuxMenuReader
{
    private const string States = "Terraria.GameContent.UI.States.";
    private static readonly string[] Types =
    [
        "Terraria.Main", "Terraria.Program", "Terraria.WorldGen", "Terraria.GameInput.PlayerInput", "Terraria.UI.Gamepad.GamepadMainMenuHandler",
        "Terraria.UI.UserInterface", ".InputPointerCache", "Terraria.UI.UIElement", "Terraria.UI.SnapPoint",
        States + "UICharacterSelect", States + "UICharacterCreation", States + "UIVirtualKeyboard",
        States + "UIWorldSelect", States + "UIWorldCreation", States + "UIWorldCreationAdvanced",
        "Terraria.GameContent.UI.Elements.UIList", "Terraria.GameContent.UI.Elements.UITextBox", "Terraria.GameContent.UI.Elements.UICharacterListItem",
        "Terraria.GameContent.UI.Elements.UIWorldListItem", "Terraria.GameContent.UI.Elements.AWorldListItem",
        "Terraria.IO.FileData", "Terraria.IO.PlayerFileData", "Terraria.IO.WorldFileData",
        "Terraria.WorldBuilding.WorldGenerationOptions", "Terraria.WorldBuilding.AWorldGenerationOption",
        "Terraria.WorldBuilding.WorldSeedOption_Normal", "Terraria.WorldBuilding.WorldSeedOption_NotTheBees",
        "Terraria.WorldBuilding.WorldSeedOption_Drunk", "Terraria.WorldBuilding.WorldSeedOption_Anniversary",
        "Terraria.WorldBuilding.WorldSeedOption_DontStarve", "Terraria.WorldBuilding.WorldSeedOption_ForTheWorthy",
        "Terraria.WorldBuilding.WorldSeedOption_NoTraps", "Terraria.WorldBuilding.WorldSeedOption_Remix",
        "Terraria.WorldBuilding.WorldSeedOption_Everything", "Terraria.WorldBuilding.WorldSeedOption_Skyblock"
    ];
    private readonly LinuxProcessMemoryReader memory = new(process);
    private MonoRuntimeLayout? layout;
    private bool savePathGetterVerified;

    public LinuxMenuSnapshot Read()
    {
        if (!LinuxTerrariaProcessDiscovery.IsCurrent(process)) throw new InvalidOperationException("The bound Terraria process ended.");
        using IDisposable batch = memory.BeginReadBatch();
        EnsureLayout();
        bool gameMenu = StaticBool("Terraria.Main", "gameMenu");
        if (!gameMenu)
        {
            if (!LinuxTerrariaProcessDiscovery.IsCurrent(process)) throw new InvalidDataException("The game process changed while reading world entry.");
            return new(TerrariaMenuPage.InWorld, 0, 0, true, false, 0, default, 1, default, 0, 0, 0, null, null, null, null, false, null,
                OptionalText(Pointer(StaticPointer("Terraria.Main", "ActiveWorldFileData"), "_path")), "Main.gameMenu=false")
            { ActivePlayerPath = OptionalText(Pointer(StaticPointer("Terraria.Main", "ActivePlayerFileData"), "_path")) };
        }
        int menuMode = StaticInt("Terraria.Main", "menuMode");
        bool generating = StaticBool("Terraria.WorldGen", "generatingWorld");
        ulong ui = StaticPointer("Terraria.Main", "MenuUI");
        ulong state = Pointer(ui, "_currentState");
        string? type = layout!.ObjectType(memory, state);
        TerrariaMenuPage page = generating ? TerrariaMenuPage.Generating : menuMode == 0 ? TerrariaMenuPage.Main : menuMode != 888 ? TerrariaMenuPage.Unknown : type switch
        {
            States + "UICharacterSelect" => TerrariaMenuPage.PlayerSelect,
            States + "UICharacterCreation" => TerrariaMenuPage.Character,
            States + "UIVirtualKeyboard" => TerrariaMenuPage.Keyboard,
            States + "UIWorldSelect" => TerrariaMenuPage.WorldSelect,
            States + "UIWorldCreation" => TerrariaMenuPage.World,
            States + "UIWorldCreationAdvanced" => TerrariaMenuPage.Advanced,
            _ => TerrariaMenuPage.Unknown
        };
        if (type is not null && page is not (TerrariaMenuPage.Main or TerrariaMenuPage.Generating or TerrariaMenuPage.Unknown) &&
            layout.Field(type, "Elements") is null) RefreshLayout();
        bool down = StaticBool("Terraria.Main", "mouseLeft");
        Size screen = new(StaticInt("Terraria.GameInput.PlayerInput", "_originalScreenWidth"), StaticInt("Terraria.GameInput.PlayerInput", "_originalScreenHeight"));
        float scale = StaticFloat("Terraria.Main", "_uiScaleUsed");
        if (!float.IsFinite(scale) || scale <= 0 || screen.Width <= 0 || screen.Height <= 0)
            throw new InvalidDataException("Live game screen dimensions or UI scale are unavailable.");
        ulong hover = 0, lastDown = 0;
        bool dirty = false, uiDown = false;
        double disabled = 0;
        PointF cursor = default;
        if (page == TerrariaMenuPage.Main)
            cursor = new(StaticInt("Terraria.GameInput.PlayerInput", "_originalMouseX") / scale,
                StaticInt("Terraria.GameInput.PlayerInput", "_originalMouseY") / scale);
        else if (page is not (TerrariaMenuPage.Unknown or TerrariaMenuPage.Generating))
        {
            dirty = Bool(ui, "_isStateDirty");
            disabled = Double(ui, "_clickDisabledTimeRemaining");
            hover = Pointer(ui, "_lastElementHover");
            ulong leftMouse = Pointer(ui, "LeftMouse");
            uiDown = Bool(leftMouse, "WasDown");
            lastDown = Pointer(leftMouse, "LastDown");
            byte[] vector = Bytes(Address(ui, "MousePosition"), 8);
            cursor = new(BitConverter.ToSingle(vector, 0), BitConverter.ToSingle(vector, 4));
            if (!double.IsFinite(disabled) || !float.IsFinite(cursor.X) || !float.IsFinite(cursor.Y))
                throw new InvalidDataException("Live menu input state is invalid.");
        }
        string? text = null, seed = null, activeWorld = null;
        int? limit = null, difficulty = null, category = null;
        bool canSubmit = false;
        if (page == TerrariaMenuPage.Keyboard)
        {
            ulong box = Pointer(state, "_textBox");
            text = Text(Pointer(box, "_text")); limit = Int(box, "_maxLength"); canSubmit = Bool(state, "_canSubmit");
        }
        if (page == TerrariaMenuPage.Character)
        {
            ulong player = Pointer(state, "_player");
            difficulty = Byte(player, "difficulty"); category = Int(state, "_selectedPicker");
        }
        ulong creation = page == TerrariaMenuPage.World ? state : page == TerrariaMenuPage.Advanced ? Pointer(state, "_creationState") : 0;
        if (creation != 0) seed = Text(Pointer(creation, "_optionSeed"));
        ulong worldData = StaticPointer("Terraria.Main", "ActiveWorldFileData");
        int mode = Int(worldData, "GameMode");
        if (page is TerrariaMenuPage.Generating or TerrariaMenuPage.WorldSelect) activeWorld = OptionalText(Pointer(worldData, "_path"));
        bool ready = page is not (TerrariaMenuPage.Unknown or TerrariaMenuPage.Generating) && !dirty && disabled <= 0 && !down && !uiDown &&
            (page != TerrariaMenuPage.Main || StaticBool("Terraria.Main", "mouseLeftRelease"));
        if (StaticInt("Terraria.Main", "menuMode") != menuMode || StaticPointer("Terraria.Main", "MenuUI") != ui ||
            Pointer(ui, "_currentState") != state || !LinuxTerrariaProcessDiscovery.IsCurrent(process))
            throw new InvalidDataException("The live menu changed while it was being read.");
        return new(page, state, ui, ready, down, hover, cursor, scale, screen,
            StaticInt("Terraria.Main", "maxTilesX"), mode, StaticInt("Terraria.WorldGen", "WorldGenParam_Evil"),
            difficulty, category, text, limit, canSubmit, seed, activeWorld,
            $"menuMode={menuMode}; page={page}; state=0x{state:X}; source={type}; screen={screen}; uiScale={scale}")
        {
            ActivePlayerPath = OptionalText(Pointer(StaticPointer("Terraria.Main", "ActivePlayerFileData"), "_path")),
            SeedTextIsSpecial = creation != 0 && Bool(creation, "_isSpecialSeedText"),
            UiMouseDown = uiDown,
            LastMouseDown = lastDown
        };
    }

    public GameSavePaths ReadSavePaths()
    {
        if (!LinuxTerrariaProcessDiscovery.IsCurrent(process))
            throw new InvalidOperationException("The bound Terraria process ended before reading save paths.");
        using IDisposable batch = memory.BeginReadBatch();
        EnsureLayout();
        if (!savePathGetterVerified)
        {
            VerifySavePathGetter(process.ManagedAssemblyPath);
            savePathGetterVerified = true;
        }
        ulong save = SavePathPointer("Terraria.Program", "SavePath");
        ulong players = SavePathPointer("Terraria.Main", "PlayerPath");
        ulong worlds = SavePathPointer("Terraria.Main", "WorldPath");
        var paths = new GameSavePaths(Text(save), Text(players), Text(worlds));
        if (SavePathPointer("Terraria.Program", "SavePath") != save ||
            SavePathPointer("Terraria.Main", "PlayerPath") != players ||
            SavePathPointer("Terraria.Main", "WorldPath") != worlds ||
            !LinuxTerrariaProcessDiscovery.IsCurrent(process))
            throw new InvalidDataException("The live Terraria save paths changed during observation.");
        return paths.Normalize();
    }

    internal static void VerifySavePathGetter(string assemblyPath)
    {
        using var image = new ManagedTerrariaImage(File.ReadAllBytes(assemblyPath));
        ManagedTerrariaImage.ManagedMethod[] methods = image.Methods
            .Where(method => method.Identity == "Terraria.Main.get_SavePath()").ToArray();
        if (methods.Length != 1 || !methods[0].HasManagedBody || !methods[0].IsStatic ||
            methods[0].ReturnType != "System.String")
            throw new InvalidDataException("Main.SavePath has no verified read-only static string accessor.");
        ManagedTerrariaImage.IlInstruction[] instructions = ManagedTerrariaImage.Decode(methods[0].Body)
            .Where(instruction => instruction.Opcode != OpCodes.Nop).ToArray();
        if (instructions.Length != 2 || instructions[0].Opcode != OpCodes.Ldsfld ||
            image.ReferencedField(instructions[0]) != "Terraria.Program.SavePath" || instructions[1].Opcode != OpCodes.Ret)
            throw new InvalidDataException("Main.SavePath does not directly expose the verified Program.SavePath field.");
    }

    private ulong SavePathPointer(string type, string name)
    {
        ulong address = StaticAddress(type, name);
        return layout!.Field(type, name)?.Type == SignatureTypeCode.String
            ? PointerAt(address)
            : throw new InvalidDataException($"A verified live save-path string is unavailable: {type}.{name}.");
    }

    public LinuxMenuButton Locate(LinuxMenuSnapshot menu, string target, int index = 0, string? filePath = null)
    {
        using IDisposable batch = memory.BeginReadBatch();
        EnsureLayout();
        if (!menu.Ready) throw new InvalidDataException("The observed menu is not ready for input.");
        ulong element = 0;
        PointF point;
        string source;
        if (target == "SinglePlayer" && menu.Page == TerrariaMenuPage.Main)
        {
            if (StaticInt("Terraria.UI.Gamepad.GamepadMainMenuHandler", "LastDrew") != 0)
                throw new InvalidDataException("The game has not published a completed main-menu layout.");
            ulong list = StaticPointer("Terraria.UI.Gamepad.GamepadMainMenuHandler", "MenuItemPositions");
            (ulong array, int count) = ListStorage(list);
            if (count < 1) throw new InvalidDataException("The main-menu position list is empty.");
            byte[] bytes = Bytes(array + 32, 8);
            point = new(BitConverter.ToSingle(bytes, 0), BitConverter.ToSingle(bytes, 4));
            source = "GamepadMainMenuHandler.MenuItemPositions[0]";
        }
        else
        {
            element = target switch
            {
                "NewPlayer" or "NewWorld" => Pointer(menu.State, "_newPanel"),
                "CharacterInfo" => Pointer(menu.State, "_charInfoCategoryButton"),
                "CharacterClothing" => Pointer(menu.State, "_clothingStylesCategoryButton"),
                "PasteTemplate" => Pointer(menu.State, "_pasteTemplateButton"),
                "PlayerDifficulty" => FindSnap(menu.State, "Middle", index == 3 ? 1 : index + 2),
                "CreatePlayer" or "CreateWorld" => FindSnap(menu.State, "Create", 0),
                "Submit" => KeyboardSubmit(menu.State),
                "PlayPlayer" or "PlayWorld" => FindFileButton(menu.State, target == "PlayPlayer", filePath!),
                "DisplayWorldSeed" => FindFileButton(menu.State, false, filePath!, "Seed"),
                "SaveList" => Pointer(menu.State, menu.Page == TerrariaMenuPage.PlayerSelect ? "_playerList" : "_worldList"),
                "WorldSize" => ArrayItem(Pointer(menu.State, "_sizeButtons"), index - 1),
                "WorldDifficulty" => ArrayItem(Pointer(menu.State, "_difficultyButtons"), index == 3 ? 0 : index + 1),
                "WorldEvil" => ArrayItem(Pointer(menu.State, "_evilButtons"), index + 1),
                "WorldSeed" => Pointer(menu.State, "_seedPlate"),
                "AdvancedSeed" => Pointer(menu.State, "_seedPlate"),
                "SpecialSeed" => ArrayItem(Pointer(menu.State, "_seedButtons"), index),
                "AdvancedMenu" => Pointer(menu.State, "_advancedSeedButton"),
                "RandomSeed" when menu.Page == TerrariaMenuPage.Advanced => Pointer(menu.State, "_randomButton"),
                "ApplySeed" => Pointer(menu.State, "_backButton"),
                _ => throw new InvalidDataException("No verified native menu target is registered: " + target)
            };
            if (element == 0) throw new InvalidDataException("The requested button is absent from the current live UI tree: " + target);
            ulong at = BaseAddress(element, "Terraria.UI.UIElement", "_dimensions");
            byte[] bounds = Bytes(at, 16);
            float x = BitConverter.ToSingle(bounds, 0), y = BitConverter.ToSingle(bounds, 4);
            float width = BitConverter.ToSingle(bounds, 8), height = BitConverter.ToSingle(bounds, 12);
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(width) || !float.IsFinite(height) || width <= 0 || height <= 0)
                throw new InvalidDataException("The requested button has no completed UIElement._dimensions.");
            if (!bounds.SequenceEqual(Bytes(at, 16))) throw new InvalidDataException("The button layout changed during observation.");
            point = new(x + width / 2, y + height / 2);
            source = $"UIElement._dimensions@0x{element:X}; bounds={x},{y},{width},{height}";
            if (filePath is not null)
            {
                ulong list = Pointer(menu.State, menu.Page == TerrariaMenuPage.PlayerSelect ? "_playerList" : "_worldList");
                byte[] viewport = Bytes(BaseAddress(list, "Terraria.UI.UIElement", "_innerDimensions"), 16);
                var scroll = SaveListViewport.Locate(viewport, point, out _)
                    ?? throw new InvalidDataException("The exact save entry is outside the live list's horizontal viewport.");
                if (scroll.Direction != 0) throw new LinuxMenuScrollRequiredException(scroll);
            }
        }
        double px = point.X * menu.Scale, py = point.Y * menu.Scale;
        if (!double.IsFinite(px) || !double.IsFinite(py) || px < 0 || py < 0 || px >= menu.Screen.Width || py >= menu.Screen.Height)
            throw new InvalidDataException("The live button is outside the observed game screen.");
        Point result = new((int)Math.Round(px), (int)Math.Round(py));
        if (result.X >= menu.Screen.Width || result.Y >= menu.Screen.Height)
            throw new InvalidDataException($"{target}: rounded button center {result} is outside screen {menu.Screen}.");
        LinuxMenuSnapshot after = Read();
        if (!LinuxTerrariaProcessDiscovery.IsCurrent(process))
            throw new InvalidOperationException($"{target}: the bound Terraria process changed during button observation.");
        if (!menu.SameLayoutAs(after))
            throw new InvalidDataException($"{target}: layout changed during button observation. {menu.DescribeLayoutChange(after)}");
        if (!after.Ready || target == "RandomSeed" && after.Seed != menu.Seed)
            throw new InvalidDataException($"{target}: menu readiness or seed changed during button observation.");
        return new(result, element, source);
    }

    public IReadOnlyList<string> ReadFilePaths(LinuxMenuSnapshot menu, bool players)
    {
        using IDisposable batch = memory.BeginReadBatch();
        EnsureLayout();
        var result = ReadSaveEntries(menu.State, players).Select(item => item.Path)
            .Where(path => !string.IsNullOrWhiteSpace(path)).ToArray();
        if (Pointer(menu.Ui, "_currentState") != menu.State || !LinuxTerrariaProcessDiscovery.IsCurrent(process))
            throw new InvalidDataException("The game or menu changed while reading save entries.");
        return result;
    }

    public bool HoverMatches(LinuxMenuSnapshot menu, ulong element)
    {
        if (element == 0 || menu.Hover == 0) return false;
        using IDisposable batch = memory.BeginReadBatch();
        EnsureLayout();
        return Walk(element).Contains(menu.Hover);
    }

    public (bool[] Options, string[] Secrets) ReadSeedOptions(LinuxMenuSnapshot menu)
    {
        using IDisposable batch = memory.BeginReadBatch();
        EnsureLayout();
        if (layout!.Field("Terraria.WorldBuilding.WorldGenerationOptions", "_options") is not { StaticAddress: > 0 }) RefreshLayout();
        string[] names = ["Normal", "NotTheBees", "Drunk", "Anniversary", "DontStarve", "ForTheWorthy", "NoTraps", "Remix", "Everything", "Skyblock"];
        ulong optionsRoot = StaticPointer("Terraria.WorldBuilding.WorldGenerationOptions", "_options");
        ulong[] options = References(optionsRoot);
        if (options.Length != names.Length) throw new InvalidDataException("The live special-seed option list does not match its verified version contract.");
        var enabled = new bool[options.Length];
        for (int index = 0; index < options.Length; index++)
        {
            if (layout.ObjectType(memory, options[index]) != "Terraria.WorldBuilding.WorldSeedOption_" + names[index])
                throw new InvalidDataException("The live special-seed option identity is unavailable.");
            enabled[index] = Bool(options[index], "_enabled");
        }
        ulong creation = menu.Page == TerrariaMenuPage.World ? menu.State : menu.Page == TerrariaMenuPage.Advanced ? Pointer(menu.State, "_creationState") : 0;
        if (creation == 0) throw new InvalidDataException("The live seed options have no world creation state.");
        string[] secrets = References(Pointer(creation, "_secretSeedTextsEntered")).Select(Text).ToArray();
        if (References(Pointer(creation, "_disabledSecretSeedTextsEntered")).Length != 0)
            throw new InvalidDataException("Disabled secret seeds are present in the live creation state.");
        if (StaticPointer("Terraria.WorldBuilding.WorldGenerationOptions", "_options") != optionsRoot ||
            Pointer(menu.Ui, "_currentState") != menu.State || !LinuxTerrariaProcessDiscovery.IsCurrent(process))
            throw new InvalidDataException("The seed options changed during verification.");
        return (enabled, secrets);
    }

    public IReadOnlyDictionary<string, int> ReadPlayerValues(LinuxMenuSnapshot menu)
    {
        using IDisposable batch = memory.BeginReadBatch();
        EnsureLayout();
        if (menu.Page != TerrariaMenuPage.Character) throw new InvalidDataException("The character creation state is not active.");
        ulong player = Pointer(menu.State, "_player");
        var values = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string name in new[] { "hair", "skinVariant", "voiceVariant", "hairColor", "eyeColor", "skinColor", "shirtColor", "underShirtColor", "pantsColor", "shoeColor", "voicePitchOffset" })
        {
            if (layout!.ObjectField(memory, player, name) is not { } field) continue;
            values[name] = field.Type == SignatureTypeCode.Byte ? Byte(player, name) : Int(player, name);
        }
        return values;
    }

    private IEnumerable<(ulong Element, string Path)> ReadSaveEntries(ulong root, bool players)
    {
        // Only enumerate actual list items. Walking every icon, label and badge
        // in every row made large lists vulnerable to unrelated UI refreshes.
        string expected = "Terraria.GameContent.UI.Elements." + (players ? "UICharacterListItem" : "UIWorldListItem");
        if (layout!.Field(expected, "_data") is null || layout.Field("Terraria.GameContent.UI.Elements.UIList", "_items") is null)
            RefreshLayout();
        ulong list = Pointer(root, players ? "_playerList" : "_worldList");
        ulong items = Pointer(list, "_items");
        ulong[] entries = References(items);
        foreach (ulong element in entries)
        {
            string? type = layout!.ObjectType(memory, element);
            if (type is null) throw new InvalidDataException("The live save entry changed during observation.");
            if (type == expected) yield return (element, Text(Pointer(Pointer(element, "_data"), "_path")));
        }
        if (Pointer(list, "_items") != items || !entries.SequenceEqual(References(items)))
            throw new InvalidDataException("The save list changed during observation.");
    }

    private ulong FindFileButton(ulong root, bool players, string path, string snapName = "Play")
    {
        ulong[] matches = ReadSaveEntries(root, players).Where(item => item.Path == path).Select(item => item.Element).ToArray();
        if (matches.Length != 1) throw new InvalidDataException("A unique live save-list entry could not be matched to its exact path.");
        return FindSnap(matches[0], snapName, null);
    }

    private ulong KeyboardSubmit(ulong state)
    {
        ulong[] layers = References(Pointer(state, "Elements"));
        ulong full = Pointer(state, "outerLayer1"), compact = Pointer(state, "outerLayer2");
        bool isFull = layers.Contains(full), isCompact = layers.Contains(compact);
        if (isFull == isCompact) throw new InvalidDataException("The displayed virtual-keyboard layout is ambiguous.");
        ulong button = Pointer(state, isFull ? "_submitButton" : "_submitButton2");
        if (!References(Pointer(isFull ? full : compact, "Elements")).Contains(button))
            throw new InvalidDataException("The virtual-keyboard submit button is not attached to its displayed layer.");
        return button;
    }

    private ulong FindSnap(ulong root, string name, int? index)
    {
        var matches = new List<ulong>();
        foreach (ulong element in Walk(root))
        {
            ulong snap = PointerAt(BaseAddress(element, "Terraria.UI.UIElement", "_snapPoint"));
            if (snap != 0 && Text(Pointer(snap, "Name")) == name && (index is null || Int(snap, "<Id>k__BackingField") == index)) matches.Add(element);
        }
        return matches.Count == 1 ? matches[0] : 0;
    }

    private IEnumerable<ulong> Walk(ulong root)
    {
        var pending = new Queue<ulong>();
        var seen = new HashSet<ulong>();
        pending.Enqueue(root);
        while (pending.Count > 0)
        {
            ulong element = pending.Dequeue();
            if (element == 0 || !seen.Add(element) || seen.Count > 2048)
                throw new InvalidDataException("The live UI tree is invalid or exceeds its read bound.");
            yield return element;
            ulong children = PointerAt(BaseAddress(element, "Terraria.UI.UIElement", "Elements"));
            foreach (ulong child in References(children)) pending.Enqueue(child);
        }
    }

    private ulong[] References(ulong list)
    {
        (ulong array, int count) = ListStorage(list);
        byte[] bytes = Bytes(array + 32, count * 8);
        ulong[] values = Enumerable.Range(0, count).Select(i => BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(i * 8))).ToArray();
        if (values.Any(value => value == 0) || ListStorage(list) != (array, count)) throw new InvalidDataException("The UI child list changed during observation.");
        return values;
    }

    private (ulong Array, int Count) ListStorage(ulong list)
    {
        int count = Int(list, "_size");
        ulong array = Pointer(list, "_items");
        if (count is < 0 or > 2048 || !memory.TryReadPointer(array + 16, out ulong bounds) || bounds != 0 ||
            !memory.TryReadPointer(array + 24, out ulong capacity) || capacity < (ulong)count || capacity > 65536)
            throw new InvalidDataException("The live managed list storage is invalid.");
        return (array, count);
    }

    private ulong ArrayItem(ulong array, int index)
    {
        if (index < 0 || !memory.TryReadPointer(array + 16, out ulong bounds) || bounds != 0 ||
            !memory.TryReadPointer(array + 24, out ulong count) || count > 2048 || (ulong)index >= count)
            throw new InvalidDataException("The live button array is invalid.");
        return PointerAt(array + 32 + (ulong)index * 8);
    }

    private void EnsureLayout()
    {
        if (layout?.Latest(memory) is { } current)
        {
            layout = current;
            return;
        }
        savePathGetterVerified = false;
        RefreshLayout();
    }

    private void RefreshLayout() => layout = MonoRuntimeLayout.Resolve(process, memory, Types);

    private ulong StaticAddress(string type, string name)
    {
        if (layout!.Field(type, name) is not { IsStatic: true, StaticAddress: > 0 })
            layout = MonoRuntimeLayout.Resolve(process, memory, [type]);
        return layout.Field(type, name) is { IsStatic: true, StaticAddress: > 0 } field
            ? field.StaticAddress : throw new InvalidDataException($"Verified live static field is unavailable: {type}.{name}.");
    }

    private ulong Address(ulong obj, string name)
    {
        if (obj != 0 && layout!.ObjectField(memory, obj, name) is { IsStatic: false, Offset: >= 16 } field)
            return obj + (ulong)field.Offset;
        if (obj != 0 && layout!.ObjectType(memory, obj) is { } type && (type == "Terraria.Player" || Types.Contains(type)))
        {
            layout = MonoRuntimeLayout.Resolve(process, memory, [type]);
            if (layout.ObjectField(memory, obj, name) is { IsStatic: false, Offset: >= 16 } resolved)
                return obj + (ulong)resolved.Offset;
        }
        throw new InvalidDataException($"Verified live instance field is unavailable: {name}.");
    }
    private ulong BaseAddress(ulong obj, string type, string name) => obj != 0 && layout!.ObjectType(memory, obj) is not null &&
        layout.Field(type, name) is { IsStatic: false, Offset: >= 16 } field ? obj + (ulong)field.Offset :
        throw new InvalidDataException($"Verified UI base field is unavailable: {type}.{name}.");
    private ulong PointerAt(ulong address) => memory.TryReadPointer(address, out ulong value) ? value : throw new InvalidDataException("A live menu pointer is unreadable.");
    private ulong Pointer(ulong obj, string name) => PointerAt(Address(obj, name));
    private ulong StaticPointer(string type, string name) => PointerAt(StaticAddress(type, name));
    private int IntAt(ulong address) => memory.TryReadInt32(address, out int value) ? value : throw new InvalidDataException("A live menu integer is unreadable.");
    private int StaticInt(string type, string name) => IntAt(StaticAddress(type, name));
    private int Int(ulong obj, string name) => IntAt(Address(obj, name));
    private byte Byte(ulong obj, string name) => memory.TryReadByte(Address(obj, name), out byte value) ? value : throw new InvalidDataException("A live menu byte is unreadable.");
    private bool Bool(ulong obj, string name) => memory.ReadBoolean(Address(obj, name)) ?? throw new InvalidDataException("A live menu boolean is unreadable.");
    private bool StaticBool(string type, string name) => memory.ReadBoolean(StaticAddress(type, name)) ?? throw new InvalidDataException("A live menu static boolean is unreadable.");
    private float StaticFloat(string type, string name) => BitConverter.Int32BitsToSingle(StaticInt(type, name));
    private double Double(ulong obj, string name) => BitConverter.ToDouble(Bytes(Address(obj, name), 8));
    private byte[] Bytes(ulong address, int count) { byte[] bytes = new byte[count]; return count == 0 || memory.TryRead(address, bytes) ? bytes : throw new InvalidDataException("Live menu bytes are unreadable."); }
    private string Text(ulong address)
    {
        if (address == 0 || !memory.TryReadInt32(address + 16, out int length) || length is < 0 or > 16384)
            throw new InvalidDataException("A live Mono menu string is unavailable or exceeds its read bound.");
        string value = Encoding.Unicode.GetString(Bytes(address + 20, length * 2));
        if (!memory.TryReadInt32(address + 16, out int after) || after != length) throw new InvalidDataException("The live menu string changed while reading.");
        return value;
    }
    private string? OptionalText(ulong address) => address == 0 ? null : Text(address);
}
