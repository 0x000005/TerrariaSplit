using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace TerrariaSplit.MemoryBridge.Payload
{
    public static partial class EntryPoint
    {
        private static volatile LinuxRaceSessionContext linuxRaceSession;
        private const string LinuxSaveIsolationHarmonyId = "TerrariaSplit.Linux.PrivateSaveIsolation";
        private static Assembly linuxSaveIsolationAssembly;
        private static FieldInfo linuxCloudModuleField;
        private static volatile bool linuxCloudIsolated;

        // Called by the private-copy launcher before entering Terraria.Program.LaunchGame.
        // Keep this owner separate: leaving a room removes Race hooks, not save isolation.
        public static void PrepareLinuxSaveIsolation(Assembly game)
        {
            if (!IsLinuxMonoRuntime() || game == null || game.GetName().Name != "Terraria" ||
                !TerrariaSplit.Compatibility.TerrariaBuilds.IsRaceVersion(game.GetName().Version) ||
                !game.GetReferencedAssemblies().Any(reference => reference.Name == "FNA"))
                throw new InvalidOperationException("Private Race save isolation requires native Linux x64 Mono/FNA Terraria 1.4.6.x.");
            lock (PatchSync)
            {
                if (linuxSaveIsolationAssembly != null && !ReferenceEquals(linuxSaveIsolationAssembly, game))
                    throw new InvalidOperationException("Private Race save isolation is already bound to another game assembly.");
                Type social = game.GetType("Terraria.Social.SocialAPI", false);
                Type mode = game.GetType("Terraria.Social.SocialMode", false);
                FieldInfo cloud = social == null ? null : social.GetField("Cloud", BindingFlags.Static | BindingFlags.Public);
                MethodInfo initialize = social == null || mode == null ? null : social.GetMethod("Initialize",
                    BindingFlags.Static | BindingFlags.Public, null, new[] { typeof(Nullable<>).MakeGenericType(mode) }, null);
                if (cloud == null || cloud.IsInitOnly || cloud.IsLiteral || initialize == null || initialize.ReturnType != typeof(void))
                    throw new MissingMemberException("The Terraria social initialization contract does not support private cloud isolation.");
                Type steamCloud = game.GetType("Terraria.Social.Steam.CloudSocialModule", false);
                if (!IsEmptyCloudLifecycleMethod(steamCloud, "Initialize") || !IsEmptyCloudLifecycleMethod(steamCloud, "Shutdown"))
                    throw new InvalidOperationException("The Steam cloud module performs lifecycle operations before/after private isolation; this build requires adaptation.");
                Patches existing = Harmony.GetPatchInfo(initialize);
                if (existing != null && existing.Postfixes.Any(patch => patch.owner == LinuxSaveIsolationHarmonyId))
                {
                    linuxSaveIsolationAssembly = game;
                    linuxCloudModuleField = cloud;
                    return;
                }
                linuxCloudModuleField = cloud;
                var harmony = new Harmony(LinuxSaveIsolationHarmonyId);
                try
                {
                    harmony.Patch(initialize, postfix: new HarmonyMethod(typeof(EntryPoint).GetMethod(
                        "IsolateLinuxCloudAfterSocialInitialize", BindingFlags.Static | BindingFlags.NonPublic)));
                    Patches installed = Harmony.GetPatchInfo(initialize);
                    if (installed == null || !installed.Postfixes.Any(patch => patch.owner == LinuxSaveIsolationHarmonyId))
                        throw new InvalidOperationException("The private Race cloud isolation hook could not be verified.");
                    linuxSaveIsolationAssembly = game;
                }
                catch
                {
                    harmony.Unpatch(initialize, HarmonyPatchType.All, LinuxSaveIsolationHarmonyId);
                    linuxCloudModuleField = null;
                    throw;
                }
            }
        }

        private static bool IsEmptyCloudLifecycleMethod(Type type, string name)
        {
            MethodInfo method = type == null ? null : type.GetMethod(name,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
            if (method == null || method.ReturnType != typeof(void)) return false;
            MethodBody body = method.GetMethodBody();
            byte[] il = body == null ? null : body.GetILAsByteArray();
            return il != null && il.Length > 0 && il.All(instruction => instruction == 0x00 || instruction == 0x2a);
        }

        private static void IsolateLinuxCloudAfterSocialInitialize()
        {
            FieldInfo cloud = linuxCloudModuleField;
            if (cloud == null) throw new InvalidOperationException("The private Race cloud isolation target is unavailable.");
            cloud.SetValue(null, null);
            if (cloud.GetValue(null) != null)
                throw new InvalidOperationException("Terraria did not accept private Race cloud isolation.");
            linuxCloudIsolated = true;
        }

        // Poll from the launcher's background thread; this method installs no hooks.
        public static bool IsLinuxGameReady()
        {
            try
            {
                if (!IsLinuxMonoRuntime() || !linuxCloudIsolated || linuxCloudModuleField == null ||
                    linuxCloudModuleField.GetValue(null) != null) return false;
                Assembly terraria = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(candidate =>
                    candidate.GetName().Name == "Terraria");
                if (terraria == null || !ReferenceEquals(terraria, linuxSaveIsolationAssembly) ||
                    !TerrariaSplit.Compatibility.TerrariaBuilds.IsRaceVersion(terraria.GetName().Version))
                    return false;
                Type main = terraria.GetType("Terraria.Main", false);
                if (main == null) return false;
                const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
                FieldInfo splash = main.GetField("showSplash", flags);
                FieldInfo loaded = main.GetField("IsEngineLoaded", flags);
                FieldInfo menu = main.GetField("MenuUI", flags);
                FieldInfo batch = main.GetField("spriteBatch", flags);
                MethodInfo queue = main.GetMethod("QueueMainThreadAction", BindingFlags.Static | BindingFlags.Public,
                    null, new[] { typeof(Action) }, null);
                return splash != null && splash.FieldType == typeof(bool) && !(bool)splash.GetValue(null) &&
                    loaded != null && loaded.FieldType == typeof(bool) && (bool)loaded.GetValue(null) &&
                    menu != null && menu.GetValue(null) != null && batch != null && batch.GetValue(null) != null &&
                    batch.FieldType.Assembly.GetName().Name == "FNA" && queue != null;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsLinuxMonoRuntime()
        {
            return LinuxRaceSessionContext.IsLinuxX64Process() &&
                Type.GetType("Mono.Runtime") != null && System.IO.File.Exists("/proc/self/stat");
        }

        private static LinuxRaceSessionContext RequireLinuxRaceSession()
        {
            LinuxRaceSessionContext session = linuxRaceSession;
            if (session == null || !session.IsHostAlive() || !LinuxSavePathsMatch(session))
                throw new InvalidOperationException("The private Linux Race session is unavailable or its host identity/save paths changed.");
            return session;
        }

        private static bool LinuxSavePathsMatch(LinuxRaceSessionContext session)
        {
            Assembly terraria = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(candidate => candidate.GetName().Name == "Terraria");
            Type main = terraria == null ? null : terraria.GetType("Terraria.Main", false);
            if (main == null) return false;
            PropertyInfo save = main.GetProperty("SavePath", BindingFlags.Static | BindingFlags.Public);
            FieldInfo players = main.GetField("PlayerPath", BindingFlags.Static | BindingFlags.Public);
            FieldInfo worlds = main.GetField("WorldPath", BindingFlags.Static | BindingFlags.Public);
            Type social = terraria.GetType("Terraria.Social.SocialAPI", false);
            FieldInfo cloud = social == null ? null : social.GetField("Cloud", BindingFlags.Static | BindingFlags.Public);
            return save != null && players != null && worlds != null && cloud != null && cloud.GetValue(null) == null && session.MatchesSavePaths(
                save.GetValue(null, null) as string, players.GetValue(null) as string, worlds.GetValue(null) as string);
        }
    }
}
