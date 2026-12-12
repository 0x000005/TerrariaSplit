using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using TerrariaSplit.MemoryBridge.Payload;

namespace TerrariaSplit.Linux.RaceHost
{
    // Run only in the private native MonoKickstart directory. The original
    // game assembly, its Steam initialization and its main thread stay intact.
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                string root = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "saves"));
                if (args.Length != 2 || args[0] != "-savedirectory" || args[1] != root ||
                    !Directory.Exists(root) || Environment.OSVersion.Platform != PlatformID.Unix)
                    throw new InvalidOperationException("The private Race save directory was not provided.");
                var game = Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Terraria.exe"));
                // SocialAPI can reference assemblies that the game embeds and
                // normally resolves only after entering its own Main method.
                AppDomain.CurrentDomain.AssemblyResolve += (sender, request) =>
                {
                    string file = new AssemblyName(request.Name).Name + ".dll";
                    string name = Array.Find(game.GetManifestResourceNames(), resource =>
                        resource == file || resource.EndsWith("." + file, StringComparison.Ordinal));
                    if (name == null) return null;
                    using (var input = game.GetManifestResourceStream(name))
                    using (var data = new MemoryStream())
                    {
                        input.CopyTo(data);
                        return Assembly.Load(data.ToArray());
                    }
                };
                // Mono can initialize Main while preparing SocialAPI. Supply
                // exactly the directory LaunchGame will read from its arguments.
                var program = game.GetType("Terraria.Program", true);
                var savePath = program.GetField("SavePath", BindingFlags.Public | BindingFlags.Static);
                if (savePath == null || savePath.FieldType != typeof(string))
                    throw new MissingFieldException("Terraria.Program.SavePath");
                savePath.SetValue(null, root);
                EntryPoint.PrepareLinuxSaveIsolation(game);
                var receiver = new Thread(ReceiveStartRequests) { IsBackground = true, Name = "TerrariaSplit Race launch" };
                receiver.Start();
                MethodInfo main = game.EntryPoint;
                if (main == null) throw new MissingMethodException("Terraria entry point was not found.");
                object result = main.Invoke(null, main.GetParameters().Length == 0 ? null : new object[] { args });
                return result is int ? (int)result : 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("TerrariaSplit Race startup: " + ex);
                return 1;
            }
        }

        private static void ReceiveStartRequests()
        {
            try
            {
                // Only the owning timer has the parent's redirected stdin.
                // Each request starts a fresh lease after the previous room closed.
                string line;
                while ((line = Console.ReadLine()) != null)
                {
                    if (line.Length == 0 || line.Length > 8192) return;
                    string command = Encoding.UTF8.GetString(Convert.FromBase64String(line));
                    if (!command.StartsWith("start-linux\n", StringComparison.Ordinal)) return;
                    DateTime deadline = DateTime.UtcNow.AddMinutes(2);
                    while (!EntryPoint.IsLinuxGameReady() && DateTime.UtcNow < deadline) Thread.Sleep(100);
                    int result = EntryPoint.Initialize(command);
                    Console.WriteLine("TerrariaSplit.Race.Ready=" + result);
                }
                ExitAtMenu();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("TerrariaSplit Race initialization: " + ex);
            }
        }

        // The user's regular game is never hosted here. On leaving Race, let
        // this copy close via its normal game loop, never during active play.
        private static void ExitAtMenu()
        {
            var game = Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Terraria.exe"));
            Type main = game.GetType("Terraria.Main", true);
            const BindingFlags fields = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            var menu = main.GetField("gameMenu", fields);
            var instance = main.GetField("instance", fields);
            var queue = main.GetMethod("QueueMainThreadAction", fields, null, new[] { typeof(Action) }, null);
            var exit = main.GetMethod("Exit", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
            if (menu == null || instance == null || queue == null || exit == null) return;
            while (!EntryPoint.IsLinuxGameReady() || !(bool)menu.GetValue(null)) Thread.Sleep(250);
            queue.Invoke(null, new object[] { new Action(() =>
            {
                var client = instance.GetValue(null);
                if (client != null && (bool)menu.GetValue(null)) exit.Invoke(client, null);
            }) });
        }
    }
}
