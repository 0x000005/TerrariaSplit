using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reflection;

namespace TerrariaSplit.MemoryBridge.Payload
{
    internal static class TerrariaRaceHookContract
    {
        internal static ReadOnlyCollection<string> RequiredMethods { get; } = Array.AsReadOnly(new[]
        {
            "Terraria.GameContent.UI.Elements.UIWorldListItem.TryMovingToRejectionMenuIfNeeded(System.Int32)",
            "Terraria.Main.SelectPlayer(Terraria.IO.PlayerFileData)",
            "Terraria.GameContent.UI.Elements.UICharacterListItem.CompareTo(System.Object)",
            "Terraria.GameContent.UI.Elements.UIWorldListItem.CompareTo(System.Object)",
            "Terraria.GameContent.UI.Elements.UICharacterListItem.DrawSelf(Microsoft.Xna.Framework.Graphics.SpriteBatch)",
            "Terraria.GameContent.UI.Elements.UIWorldListItem.DrawSelf(Microsoft.Xna.Framework.Graphics.SpriteBatch)",
            "Terraria.NPC.NPCLoot_DropItems(Terraria.Player)",
            "Terraria.NPC.DoDeathEvents_DropBossPotionsAndHearts()",
            "Terraria.NPC.NPCLoot_DropMoney(Terraria.Player)",
            "Terraria.NPC.NPCLoot_DropHeals(Terraria.Player)",
            "Terraria.GameContent.ItemDropRules.ItemDropResolver.ResolveRule(Terraria.GameContent.ItemDropRules.IItemDropRule,Terraria.GameContent.ItemDropRules.DropAttemptInfo)",
            "Terraria.WorldGen.ShakeTree(System.Int32,System.Int32)",
            "Terraria.WorldGen.SpawnThingsFromPot(System.Int32,System.Int32,System.Int32,System.Int32,System.Int32)",
            "Terraria.WorldGen.GetFruitForPot(System.Int32,System.Int32,System.Int32)",
            "Terraria.WorldGen.KillTile_DropItems(System.Int32,System.Int32,Terraria.Tile,System.Boolean)",
            "Terraria.WorldGen.KillTile_GetItemDrops(System.Int32,System.Int32,Terraria.Tile,System.Int32&,System.Int32&,System.Int32&,System.Int32&,System.Boolean&,System.Boolean)",
            "Terraria.WorldGen.KillTile_GetTreeDrops(System.Int32,System.Int32,Terraria.Tile,System.Boolean&,System.Boolean&,System.Int32&,System.Int32&)",
            "Terraria.WorldGen.KillTile_DropBait(System.Int32,System.Int32,Terraria.Tile)",
            "Terraria.WorldGen.Check2x1(System.Int32,System.Int32,System.UInt16)",
            "Terraria.WorldGen.CheckOrb(System.Int32,System.Int32,System.Int32)",
            "Terraria.Player.OpenBossBag(System.Int32)",
            "Terraria.Player.OpenFishingCrate(System.Int32)",
            "Terraria.Player.OpenHerbBag(System.Int32)",
            "Terraria.Player.OpenCanofWorms(System.Int32)",
            "Terraria.Player.TeleportationPotion()",
            "Terraria.Item.Prefix(System.Int32,System.Boolean&)",
            "Terraria.Recipe.GetIngredientCraftingDiscount(Terraria.Player,Terraria.Recipe+RequiredItemEntry)",
            "Terraria.WorldItem.GetShimmered()",
            "Terraria.GameContent.Luck.RollLuck(System.Single,System.Int32)",
            "Terraria.GameContent.Luck.RollBadLuck(System.Single,System.Int32)",
            "Terraria.GameContent.Luck.RollOnlyBadLuck(System.Single,System.Int32)",
            "Terraria.GameContent.Luck.RollBadLuckExtreme(System.Single,System.Int32)",
            "Terraria.GameContent.Luck.RollOnlyBadLuckExtreme(System.Single,System.Int32)",
            "Terraria.WorldGen.initializeHardMode()",
            "Terraria.WorldGen.SmashAltar(System.Int32,System.Int32)",
            "Terraria.WorldGen.OreRunner(System.Int32,System.Int32,System.Double,System.Int32,System.Int32,System.Int32,System.Nullable{Microsoft.Xna.Framework.Rectangle},System.Int32,System.Int32)",
            "Terraria.WorldGen.GERunner(System.Int32,System.Int32,System.Double,System.Double,System.Boolean)",
            "Terraria.WorldGen.RandomWorldPoint(System.Int32)",
            "Terraria.WorldGen.RandomWorldPoint(System.Int32,System.Int32,System.Int32,System.Int32)",
            "Terraria.WorldGen.TriggerLunarApocalypse()",
            "Terraria.WorldGen.GeneratePlanteraBulbOnAllMechsDefeated()",
            "Terraria.Main.UpdateTime()",
            "Terraria.Main.UpdateTime_StartNight(System.Boolean&)",
            "Terraria.Main.UpdateTime_StartDay(System.Boolean&)",
            "Terraria.Main.UpdateTime_SpawnTownNPCs()",
            "Terraria.WorldGen.playWorldCallBack(System.Object)",
            "Terraria.NPC+Spawner.SpawnAnNPC(System.Int32,System.Int32,System.Int32,System.Int32,System.Boolean,System.Int32)",
            "Terraria.NPC.SpawnStardustMark_StardustTower()",
            "Terraria.NPC.SpawnStardustMark_StardustWorm()",
            "Terraria.GameContent.Events.BirthdayParty.NaturalAttempt()",
        });

        private static readonly HashSet<string> RequiredMethodSet = new HashSet<string>(RequiredMethods, StringComparer.Ordinal);

        internal static ReadOnlyCollection<string> LuckCallSites { get; } = Array.AsReadOnly(
            new[] { "Terraria.Player", "Terraria.NPC+Spawner" }.SelectMany(owner =>
                new[] { "RollLuck", "RollBadLuck", "RollOnlyBadLuck", "RollBadLuckExtreme", "RollOnlyBadLuckExtreme" }
                    .Select(name => owner + "." + name + "(System.Int32)->Terraria.GameContent.Luck." + name + "(System.Single,System.Int32)"))
                .OrderBy(value => value, StringComparer.Ordinal).ToArray());

        // The caller resolves the exact owner, name, binding flags and parameter signature.
        // Prefix/finalizer hooks do not depend on an otherwise unchanged method's raw IL.
        internal static bool HasManagedBody(MethodInfo method)
        {
            if (method == null || method.IsAbstract || method.ContainsGenericParameters ||
                method.DeclaringType == null || method.DeclaringType.Assembly.GetName().Name != "Terraria" ||
                !RequiredMethodSet.Contains(MethodIdentity(method)))
                return false;
            var body = method.GetMethodBody();
            var il = body == null ? null : body.GetILAsByteArray();
            return il != null && il.Length > 0;
        }

        internal static string MethodIdentity(MethodBase method)
        {
            Type owner = method.DeclaringType ?? throw new ArgumentException("A declaring type is required.", nameof(method));
            return owner.FullName + "." + method.Name + "(" +
                string.Join(",", method.GetParameters().Select(parameter => TypeName(parameter.ParameterType)).ToArray()) + ")";
        }

        private static string TypeName(Type type)
        {
            if (type.IsByRef) return TypeName(type.GetElementType() ?? throw new ArgumentException("A byref element type is required.", nameof(type))) + "&";
            if (!type.IsGenericType) return type.FullName ?? type.Name;
            string definition = type.GetGenericTypeDefinition().FullName ?? type.Name;
            int arity = definition.IndexOf('`');
            return (arity < 0 ? definition : definition.Substring(0, arity)) + "{" +
                string.Join(",", type.GetGenericArguments().Select(TypeName).ToArray()) + "}";
        }
    }
}
