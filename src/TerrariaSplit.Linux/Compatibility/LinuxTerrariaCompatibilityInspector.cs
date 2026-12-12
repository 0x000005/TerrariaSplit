using System.Collections.Immutable;
using System.Reflection.Emit;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using TerrariaSplit.Compatibility;
using TerrariaSplit.MemoryBridge.Payload;

namespace TerrariaSplit.Linux.Compatibility;

public static class LinuxTerrariaCompatibilityInspector
{
    public static LinuxTerrariaCompatibilityReport Inspect(string assemblyPath) =>
        Inspect(File.ReadAllBytes(assemblyPath));

    public static LinuxTerrariaCompatibilityReport Inspect(byte[] assemblyImage)
    {
        ArgumentNullException.ThrowIfNull(assemblyImage);
        using var image = new ManagedTerrariaImage(assemblyImage);
        if (image.AssemblyName != "Terraria") throw new BadImageFormatException("The assembly must be named Terraria.");
        HashSet<string> managedMethods = image.Methods.GroupBy(method => method.Identity, StringComparer.Ordinal)
            .Where(group => group.Count() == 1 && group.Single().HasManagedBody)
            .Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        ImmutableArray<string> missingHooks = TerrariaRaceHookContract.RequiredMethods
            .Where(method => !managedMethods.Contains(method)).ToImmutableArray();
        var luckCalls = new List<string>();
        int rain = 0, slime = 0, boss = 0, ingredientStores = 0, alchemyRolls = 0;
        foreach (ManagedTerrariaImage.ManagedMethod method in image.Methods)
        {
            ImmutableArray<ManagedTerrariaImage.IlInstruction> instructions = ManagedTerrariaImage.Decode(method.Body);
            for (int index = 0; index < instructions.Length; index++)
            {
                ManagedTerrariaImage.IlInstruction instruction = instructions[index];
                string? called = image.CalledMethod(instruction);
                if (called?.StartsWith("Terraria.GameContent.Luck.Roll", StringComparison.Ordinal) == true)
                    luckCalls.Add(method.Identity + "->" + called);
                if (method.Identity == "Terraria.Main.UpdateTime()")
                {
                    if (called == "Terraria.Main.StartRain(System.Boolean,System.Nullable{System.Single},System.Boolean)") rain++;
                    if (called == "Terraria.Main.StartSlimeRain(System.Boolean)") slime++;
                    if (called == "Terraria.NPC.SpawnOnPlayer(System.Int32,System.Int32,System.Single,System.Single,System.Single,System.Single)") boss++;
                }
                if (method.Identity != "Terraria.WorldItem.GetShimmered()") continue;
                if (called?.Contains("Terraria.Recipe+RequiredItemEntry", StringComparison.Ordinal) == true &&
                    called.EndsWith(".get_Current()", StringComparison.Ordinal) && index + 1 < instructions.Length &&
                    IsLocalStore(instructions[index + 1].Opcode)) ingredientStores++;
                if (instruction.Opcode == OpCodes.Ldsfld && image.ReferencedField(instruction) == "Terraria.Main.rand" &&
                    index + 2 < instructions.Length && instructions[index + 1].Opcode == OpCodes.Ldc_I4_3 &&
                    instructions[index + 2].Opcode == OpCodes.Callvirt && image.CalledMethod(instructions[index + 2]) ==
                    "Terraria.Utilities.UnifiedRandom.Next(System.Int32)") alchemyRolls++;
            }
        }
        ImmutableArray<string> sortedLuckCalls = luckCalls.Order(StringComparer.Ordinal).ToImmutableArray();
        var race = new LinuxRaceCompatibilityReport(TerrariaBuilds.IsRaceVersion(image.Version),
            TerrariaRaceHookContract.RequiredMethods.Count, TerrariaRaceHookContract.RequiredMethods.Count - missingHooks.Length,
            missingHooks, MissingSupplementalMembers(image, managedMethods), sortedLuckCalls,
            TerrariaRaceHookContract.LuckCallSites.SequenceEqual(sortedLuckCalls, StringComparer.Ordinal),
            rain, slime, boss, ingredientStores, alchemyRolls);
        return new LinuxTerrariaCompatibilityReport(image.AssemblyName, image.Version.ToString(), image.ModuleVersionId,
            Convert.ToHexStringLower(SHA256.HashData(assemblyImage)), image.Machine.ToString(), image.CorFlags.ToString(),
            (image.CorFlags & CorFlags.Requires32Bit) != 0, image.AssemblyReferences, race);
    }

    private static bool IsLocalStore(OpCode opcode) => opcode == OpCodes.Stloc || opcode == OpCodes.Stloc_S ||
        opcode == OpCodes.Stloc_0 || opcode == OpCodes.Stloc_1 || opcode == OpCodes.Stloc_2 || opcode == OpCodes.Stloc_3;

    private static ImmutableArray<string> MissingSupplementalMembers(ManagedTerrariaImage image, HashSet<string> managedMethods)
    {
        var missing = ImmutableArray.CreateBuilder<string>();
        foreach (string method in new[]
        {
            "Terraria.Main.ClearPendingPlayerSelectCallbacks()",
            "Terraria.Main.QueueMainThreadAction(System.Action)", "Terraria.Main.get_SavePath()",
            "Terraria.Main.GetPlayerPathFromName(System.String,System.Boolean)", "Terraria.Main.LoadPlayers()", "Terraria.Main.LoadWorlds()",
            "Terraria.Player.SavePlayer(Terraria.IO.PlayerFileData,System.Boolean,System.Boolean)",
            "Terraria.GameContent.UI.States.UICharacterCreation.Click_PastePlayerTemplate(Terraria.UI.UIMouseEvent,Terraria.UI.UIElement)",
            "Terraria.NPC.CheckActive()", "Terraria.NPC.EncourageDespawn(System.Int32)", "Terraria.NPC.checkDead()",
            "Terraria.NPC.AI()", "Terraria.Main.DrawInterface_35_YouDied()", "Terraria.Player.Spawn(Terraria.PlayerSpawnContext)",
            "Terraria.Item.NewItem(Terraria.DataStructures.IEntitySource,System.Int32,System.Int32,System.Int32,System.Int32,System.Int32,System.Int32,System.Boolean,System.Int32,Terraria.NewItemOwnership,System.Nullable{Microsoft.Xna.Framework.Vector2},Terraria.Item+NewItemModifier)"
        })
            if (!managedMethods.Contains(method)) missing.Add(method);
        // The same game fields used by the existing native compatibility journey.
        RequireFields("Terraria.Main", "gameMenu", "MenuUI", "player", "myPlayer", "npc", "mouseItem", "showSplash", "IsEngineLoaded",
            "PlayerPath", "WorldPath", "spriteBatch");
        RequireFields("Terraria.Player", "inventory", "armor", "dye", "miscEquips", "miscDyes", "bank", "bank2", "bank3", "bank4",
            "zone1", "zone2", "zone3", "zone4", "zone5", "dead", "lastDeathPostion");
        RequireFields("Terraria.Item", "type", "stack");
        RequireFields("Terraria.NPC", "type", "active", "townNPC", "homeless", "homeTileX", "homeTileY", "activeTime", "lifeMax", "timeLeft");
        RequireFields("Terraria.Entity", "position", "width", "height");
        RequireFields("Terraria.GameContent.UI.States.UICharacterCreation", "_player", "_pasteTemplateButton");
        RequireFields("Terraria.GameContent.UI.States.UIWorldCreation", "_seedPlate", "_sizeButtons", "_difficultyButtons", "_evilButtons");
        RequireFields("Terraria.GameContent.UI.States.UIWorldCreationAdvanced", "_randomButton", "_seedPlate", "_seedButtons", "_backButton");
        RequireFields("Terraria.GameContent.UI.States.UIVirtualKeyboard", "_textBox", "_submitButton", "_submitButton2", "outerLayer1", "outerLayer2");
        if (image.AssemblyReferences.Any(reference => reference.StartsWith("FNA, ", StringComparison.Ordinal)))
        {
            RequireFields("Terraria.Social.SocialAPI", "Cloud");
            if (!managedMethods.Contains("Terraria.Social.SocialAPI.Initialize(System.Nullable{Terraria.Social.SocialMode})"))
                missing.Add("Terraria.Social.SocialAPI.Initialize(System.Nullable{Terraria.Social.SocialMode})");
            foreach (string lifecycle in new[] { "Initialize", "Shutdown" })
            {
                ManagedTerrariaImage.ManagedMethod? cloudMethod = image.Methods.SingleOrDefault(method =>
                    method.Identity == "Terraria.Social.Steam.CloudSocialModule." + lifecycle + "()");
                if (cloudMethod == null || !cloudMethod.HasManagedBody || ManagedTerrariaImage.Decode(cloudMethod.Body)
                    .Any(instruction => instruction.Opcode != OpCodes.Nop && instruction.Opcode != OpCodes.Ret))
                    missing.Add("Terraria.Social.Steam.CloudSocialModule." + lifecycle + "(): expected no cloud operations outside isolation");
            }
            byte[]? relogic = image.ReadEmbeddedAssembly("ReLogic");
            if (relogic == null) missing.Add("Embedded ReLogic platform assembly");
            else
            {
                using var platform = new ManagedTerrariaImage(relogic);
                if (!platform.Methods.Any(method => method.Identity == "ReLogic.OS.Platform.Get()" && method.IsStatic &&
                    method.GenericParameterCount == 1 && method.ReturnType == "!!0"))
                    missing.Add("ReLogic.OS.Platform.Get<IClipboard>()");
                if (!platform.Methods.Any(method => method.Identity == "ReLogic.OS.IClipboard.get_Value()" &&
                    !method.IsStatic && method.ReturnType == "System.String")) missing.Add("ReLogic.OS.IClipboard.Value getter");
                if (!platform.Methods.Any(method => method.Identity == "ReLogic.OS.IClipboard.set_Value(System.String)" &&
                    !method.IsStatic && method.ReturnType == "System.Void")) missing.Add("ReLogic.OS.IClipboard.Value setter");
                foreach ((string member, string target) in new[]
                {
                    ("ReLogic.OS.Linux.Clipboard.GetClipboard()", "SDL3.SDL.SDL_GetClipboardText()"),
                    ("ReLogic.OS.Linux.Clipboard.SetClipboard(System.String)", "SDL3.SDL.SDL_SetClipboardText(System.String)")
                })
                {
                    ManagedTerrariaImage.ManagedMethod? implementation = platform.Methods.SingleOrDefault(method => method.Identity == member);
                    if (implementation == null || !ManagedTerrariaImage.Decode(implementation.Body).Any(instruction => platform.CalledMethod(instruction) == target))
                        missing.Add(member + ": expected native FNA SDL3 clipboard routing");
                }
            }
        }
        return missing.ToImmutable();

        void RequireFields(string owner, params string[] fields)
        {
            foreach (string field in fields)
                if (!image.Fields.Contains(owner + "." + field)) missing.Add(owner + "." + field);
        }
    }
}
