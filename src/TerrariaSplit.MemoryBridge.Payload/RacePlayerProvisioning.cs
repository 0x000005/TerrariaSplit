using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using TerrariaSplit.Infrastructure.Windows;

namespace TerrariaSplit.MemoryBridge.Payload
{
    public static partial class EntryPoint
    {
        private static bool TryHandleCreatePlayer(string command, out PayloadCommandResult result)
        {
            string[] parts = (command ?? string.Empty).Split(new[] { '\n' }, StringSplitOptions.None);
            if (parts.Length == 0 || !string.Equals(parts[0], "create-player", StringComparison.Ordinal))
            {
                result = null;
                return false;
            }

            if (parts.Length != 4)
            {
                result = new PayloadCommandResult(40, "The Race player configuration is invalid.", false);
                return true;
            }

            string name;
            string template;
            byte difficulty;
            try
            {
                name = Encoding.UTF8.GetString(Convert.FromBase64String(parts[1])).Trim();
                template = Encoding.UTF8.GetString(Convert.FromBase64String(parts[2])).Trim();
                difficulty = ParsePlayerDifficulty(parts[3]);
            }
            catch (Exception ex)
            {
                result = new PayloadCommandResult(40, "The Race player configuration is invalid: " + ex.Message, false);
                return true;
            }

            if (name.Length == 0 || name.Length > 20 || difficulty > 3 ||
                (template.Length > 0 && (template.IndexOf('{') < 0 || template.LastIndexOf('}') < 0)))
            {
                result = new PayloadCommandResult(40, "The Race player configuration is invalid.", false);
                return true;
            }

            result = CreatePlayerOnMainThread(name, template, difficulty);
            return true;
        }

        private static PayloadCommandResult CreatePlayerOnMainThread(string name, string template, byte difficulty)
        {
            Assembly terraria = null;
            foreach (Assembly candidate in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (string.Equals(candidate.GetName().Name, "Terraria", StringComparison.Ordinal))
                {
                    terraria = candidate;
                    break;
                }
            }

            if (terraria == null || !TerrariaSplit.Compatibility.TerrariaFeatureCatalog.SupportsRaceVersion(
                TerrariaSplit.Compatibility.TerrariaFeature.RacePreparation, terraria.GetName().Version))
            {
                return new PayloadCommandResult(41, "The Terraria player creator is not compatible with this client.", false);
            }

            Type mainType = terraria.GetType("Terraria.Main", false);
            MethodInfo queue = mainType == null
                ? null
                : mainType.GetMethod(
                    "QueueMainThreadAction",
                    BindingFlags.Static | BindingFlags.Public,
                    null,
                    new[] { typeof(Action) },
                    null);
            if (queue == null)
            {
                return new PayloadCommandResult(42, "The Terraria main-thread player creator is unavailable.", false);
            }

            FieldInfo showSplash = mainType.GetField(
                "showSplash",
                BindingFlags.Static | BindingFlags.Public);
            if (showSplash == null)
            {
                return new PayloadCommandResult(42, "The Terraria player creator readiness state is unavailable.", false);
            }

            if ((bool)showSplash.GetValue(null))
            {
                return PlayerCreationNotReady();
            }

            var request = new MainThreadPlayerCreationRequest();
            Action action = delegate
            {
                if (!request.TryBegin())
                {
                    return;
                }

                try
                {
                    request.Complete(CreateAndSaveLocalPlayer(terraria, mainType, name, template, difficulty));
                }
                catch (Exception ex)
                {
                    request.Complete(new PayloadCommandResult(43, "The Race player could not be created: " + Unwrap(ex).Message, false));
                }
            };

            try
            {
                queue.Invoke(null, new object[] { action });
            }
            catch (Exception ex)
            {
                if (request.TryCancelBeforeStart())
                {
                    request.Dispose();
                    return new PayloadCommandResult(42, "The Race player creation action could not be queued: " + Unwrap(ex).Message, false);
                }

                request.Wait();
            }

            if (!request.Wait(TimeSpan.FromSeconds(10)) && request.TryCancelBeforeStart())
            {
                request.Dispose();
                return new PayloadCommandResult(44, "The Race player creation action timed out before it started.", false);
            }

            // If the action started at the timeout boundary, it already owns the save operation.
            // Waiting for completion keeps the returned path and the on-disk player in one state.
            request.Wait();
            PayloadCommandResult result = request.Result;
            request.Dispose();
            return result ?? new PayloadCommandResult(43, "The Race player creator returned no result.", false);
        }

        private static PayloadCommandResult PlayerCreationNotReady()
        {
            return new PayloadCommandResult(
                45,
                "Terraria is still starting; Race player creation will retry.",
                false);
        }

        private static PayloadCommandResult CreateAndSaveLocalPlayer(
            Assembly terraria,
            Type mainType,
            string name,
            string template,
            byte difficulty)
        {
            LinuxRaceSessionContext session = IsLinuxMonoRuntime() ? RequireLinuxRaceSession() : null;
            Type playerType = RequireType(terraria, "Terraria.Player");
            Type creationType = RequireType(terraria, "Terraria.GameContent.UI.States.UICharacterCreation");
            Type playerFileDataType = RequireType(terraria, "Terraria.IO.PlayerFileData");
            Type fileMetadataType = RequireType(terraria, "Terraria.IO.FileMetadata");
            Type fileType = RequireType(terraria, "Terraria.IO.FileType");

            object player = Activator.CreateInstance(playerType);
            object creation = Activator.CreateInstance(creationType, new[] { player });
            if (template.Length > 0)
            {
                ApplyPlayerTemplate(creationType, creation, template);
            }

            RequireField(playerType, "name").SetValue(player, name);
            RequireField(playerType, "difficulty").SetValue(player, difficulty);
            RequireMethod(creationType, "TryAutoAssigningHair", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(creation, null);
            RequireMethod(creationType, "SetupPlayerStatsAndInventoryBasedOnDifficulty", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(creation, null);
            ClearInitialItemPrefixes(terraria, playerType, player);

            MethodInfo getPath = mainType.GetMethod(
                "GetPlayerPathFromName",
                BindingFlags.Static | BindingFlags.Public,
                null,
                new[] { typeof(string), typeof(bool) },
                null);
            if (getPath == null)
            {
                throw new MissingMethodException(mainType.FullName, "GetPlayerPathFromName");
            }

            string path = (string)getPath.Invoke(null, new object[] { name, false });
            if (session != null && !ReferenceEquals(session, linuxRaceSession))
                throw new IOException("The Linux Race session changed during player creation.");
            if (session != null)
            {
                if (!session.IsHostAlive() || !LinuxSavePathsMatch(session) || !session.IsPlayerLocation(path))
                    throw new IOException("The Race player path is outside the private Linux player directory.");
                if (!session.IsNewPlayerPath(path))
                    path = Path.Combine(session.PlayerRoot, Path.GetFileNameWithoutExtension(path) + "-" + Guid.NewGuid().ToString("N") + ".plr");
                if (!session.IsNewPlayerPath(path))
                    throw new IOException("An unused private Linux Race player path could not be selected.");
            }
            object data = Activator.CreateInstance(playerFileDataType, new object[] { path, false });
            object playerFileType = Enum.Parse(fileType, "Player", false);
            object metadata = RequireMethod(fileMetadataType, "FromCurrentSettings", BindingFlags.Static | BindingFlags.Public)
                .Invoke(null, new[] { playerFileType });
            RequireField(playerFileDataType.BaseType, "Metadata").SetValue(data, metadata);
            RequireProperty(playerFileDataType, "Player").SetValue(data, player, null);

            MethodInfo save = playerType.GetMethod(
                "SavePlayer",
                BindingFlags.Static | BindingFlags.Public,
                null,
                new[] { playerFileDataType, typeof(bool), typeof(bool) },
                null);
            if (save == null)
            {
                throw new MissingMethodException(playerType.FullName, "SavePlayer");
            }

            save.Invoke(null, new object[] { data, true, false });
            RequireMethod(mainType, "LoadPlayers", BindingFlags.Static | BindingFlags.Public).Invoke(null, null);
            if (!File.Exists(path) || (session != null && !session.IsAllowedPlayer(path)))
            {
                throw new IOException("Terraria did not create the local player file.");
            }

            return new PayloadCommandResult(0, Path.GetFullPath(path), false);
        }

        private static void ClearInitialItemPrefixes(Assembly terraria, Type playerType, object player)
        {
            Type itemType = RequireType(terraria, "Terraria.Item");
            MethodInfo resetPrefix = RequireMethod(
                itemType,
                "ResetPrefix",
                BindingFlags.Instance | BindingFlags.Public);

            ResetItemPrefixes(
                (Array)RequireField(playerType, "inventory").GetValue(player),
                resetPrefix);
            ResetItemPrefixes(
                (Array)RequireField(playerType, "armor").GetValue(player),
                resetPrefix);
        }

        private static void ResetItemPrefixes(Array items, MethodInfo resetPrefix)
        {
            foreach (object item in items)
            {
                if (item != null)
                {
                    resetPrefix.Invoke(item, null);
                }
            }
        }

        private static void ApplyPlayerTemplate(Type creationType, object creation, string template)
        {
            if (IsLinuxMonoRuntime())
            {
                RequireLinuxRaceSession();
                ApplyLinuxPlayerTemplate(creationType, creation, template);
                return;
            }
            ApplyWindowsPlayerTemplate(creationType, creation, template);
        }

        private static void ApplyWindowsPlayerTemplate(Type creationType, object creation, string template)
        {
            uint before = WindowsClipboardSnapshot.GetClipboardSequenceNumber();
            IDataObject source = Clipboard.GetDataObject();
            using (var previous = source == null ? null : WindowsClipboardSnapshot.Capture(source))
            {
                if (before != WindowsClipboardSnapshot.GetClipboardSequenceNumber())
                    throw new InvalidOperationException("The clipboard changed during Race template preparation.");
                var data = new DataObject();
                data.SetText(template, TextDataFormat.UnicodeText);
                Clipboard.SetDataObject(data, true, 2, 50);
                uint owned = WindowsClipboardSnapshot.GetClipboardSequenceNumber();
                try
                {
                    if (Clipboard.GetText(TextDataFormat.UnicodeText) != template)
                        throw new InvalidOperationException("The Race player template was replaced before it could be pasted.");
                    RequireMethod(creationType, "Click_PastePlayerTemplate", BindingFlags.Instance | BindingFlags.NonPublic)
                        .Invoke(creation, new object[] { null, null });
                }
                finally
                {
                    if (owned != 0 && owned == WindowsClipboardSnapshot.GetClipboardSequenceNumber() &&
                        Clipboard.GetText(TextDataFormat.UnicodeText) == template &&
                        owned == WindowsClipboardSnapshot.GetClipboardSequenceNumber())
                    {
                        if (previous != null) Clipboard.SetDataObject(previous.Data, true, 2, 50);
                        else Clipboard.Clear();
                    }
                }
            }
        }

        private static void ApplyLinuxPlayerTemplate(Type creationType, object creation, string template)
        {
            Assembly relogic = null;
            foreach (Assembly candidate in AppDomain.CurrentDomain.GetAssemblies())
                if (candidate.GetName().Name == "ReLogic") { relogic = candidate; break; }
            if (relogic == null) throw new TypeLoadException("The Terraria ReLogic platform service is unavailable.");
            Type platform = RequireType(relogic, "ReLogic.OS.Platform");
            Type clipboardType = RequireType(relogic, "ReLogic.OS.IClipboard");
            MethodInfo get = null;
            foreach (MethodInfo method in platform.GetMethods(BindingFlags.Static | BindingFlags.Public))
                if (method.Name == "Get" && method.IsGenericMethodDefinition && method.GetGenericArguments().Length == 1 &&
                    method.GetParameters().Length == 0) { get = method; break; }
            if (get == null) throw new MissingMethodException(platform.FullName, "Get<IClipboard>");
            object clipboard = get.MakeGenericMethod(clipboardType).Invoke(null, null);
            PropertyInfo value = clipboardType.GetProperty("Value", BindingFlags.Instance | BindingFlags.Public);
            if (clipboard == null || value == null || value.PropertyType != typeof(string) || !value.CanRead || !value.CanWrite)
                throw new MissingMemberException(clipboardType.FullName, "Value");
            Assembly fna = null;
            foreach (Assembly candidate in AppDomain.CurrentDomain.GetAssemblies())
                if (candidate.GetName().Name == "FNA") { fna = candidate; break; }
            Type sdl = fna == null ? null : fna.GetType("SDL3.SDL", false);
            const BindingFlags nativeFlags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            MethodInfo readText = sdl == null ? null : sdl.GetMethod("SDL_GetClipboardText", nativeFlags, null, Type.EmptyTypes, null);
            MethodInfo readFormats = sdl == null ? null : sdl.GetMethod("SDL_GetClipboardMimeTypes", nativeFlags, null,
                new[] { typeof(UIntPtr).MakeByRefType() }, null);
            MethodInfo free = sdl == null ? null : sdl.GetMethod("SDL_free", nativeFlags, null, new[] { typeof(IntPtr) }, null);
            if (readText == null || readText.ReturnType != typeof(string) || readFormats == null ||
                readFormats.ReturnType != typeof(IntPtr) || free == null)
                throw new NotSupportedException("FNA does not expose the native clipboard format inspection needed for safe Race template restoration.");
            // IClipboard.Value sanitizes line breaks on read. SDL's raw text preserves the
            // complete previous plain-text value; the game's own Value setter/paste remain in use.
            RaceClipboardScope.Apply(template,
                delegate { return readText.Invoke(null, null) as string; },
                delegate(string text) { value.SetValue(clipboard, text, null); },
                delegate
                {
                    RequireMethod(creationType, "Click_PastePlayerTemplate", BindingFlags.Instance | BindingFlags.NonPublic)
                        .Invoke(creation, new object[] { null, null });
                },
                delegate { RequireLinuxPlainTextClipboard(readFormats, free, readText); });
        }

        private static void RequireLinuxPlainTextClipboard(MethodInfo readFormats, MethodInfo free, MethodInfo readText)
        {
            object[] arguments = { UIntPtr.Zero };
            IntPtr formats = (IntPtr)readFormats.Invoke(null, arguments);
            if (formats == IntPtr.Zero)
                throw new InvalidOperationException("The native clipboard formats could not be read; the Race template was not applied.");
            try
            {
                ulong count = ((UIntPtr)arguments[0]).ToUInt64();
                if (count > 128) throw new InvalidOperationException("The clipboard format list is unsupported.");
                var names = new string[(int)count];
                for (int index = 0; index < names.Length; index++)
                {
                    IntPtr name = Marshal.ReadIntPtr(formats, checked(index * IntPtr.Size));
                    if (name == IntPtr.Zero) throw new InvalidOperationException("The clipboard format list is incomplete.");
                    names[index] = Marshal.PtrToStringAnsi(name);
                }
                RaceClipboardScope.RequirePlainTextFormats(names);
                if (count == 0 && !string.IsNullOrEmpty(readText.Invoke(null, null) as string))
                    throw new InvalidOperationException("The clipboard text has no verifiable format; the Race template was not applied.");
            }
            finally
            {
                free.Invoke(null, new object[] { formats });
            }
        }

        private static byte ParsePlayerDifficulty(string value)
        {
            if (string.Equals(value, "Mediumcore", StringComparison.OrdinalIgnoreCase))
            {
                return 1;
            }

            if (string.Equals(value, "Hardcore", StringComparison.OrdinalIgnoreCase))
            {
                return 2;
            }

            return string.Equals(value, "Journey", StringComparison.OrdinalIgnoreCase) ? (byte)3 : (byte)0;
        }

        private static Type RequireType(Assembly assembly, string name)
        {
            Type type = assembly.GetType(name, false);
            if (type == null)
            {
                throw new TypeLoadException(name);
            }

            return type;
        }

        private static FieldInfo RequireField(Type type, string name)
        {
            FieldInfo field = type == null ? null : type.GetField(name, BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (field == null)
            {
                throw new MissingFieldException(type == null ? string.Empty : type.FullName, name);
            }

            return field;
        }

        private static PropertyInfo RequireProperty(Type type, string name)
        {
            PropertyInfo property = type.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (property == null)
            {
                throw new MissingMemberException(type.FullName, name);
            }

            return property;
        }

        private static MethodInfo RequireMethod(Type type, string name, BindingFlags flags)
        {
            MethodInfo method = type.GetMethod(name, flags);
            if (method == null)
            {
                throw new MissingMethodException(type.FullName, name);
            }

            return method;
        }

        private static Exception Unwrap(Exception exception)
        {
            while (exception is TargetInvocationException && exception.InnerException != null)
            {
                exception = exception.InnerException;
            }

            return exception;
        }

        private sealed class MainThreadPlayerCreationRequest : IDisposable
        {
            private const int Pending = 0;
            private const int Running = 1;
            private const int Completed = 2;
            private const int Canceled = 3;
            private readonly ManualResetEvent completed = new ManualResetEvent(false);
            private int state;

            public PayloadCommandResult Result { get; private set; }

            public bool TryBegin()
            {
                return Interlocked.CompareExchange(ref state, Running, Pending) == Pending;
            }

            public bool TryCancelBeforeStart()
            {
                return Interlocked.CompareExchange(ref state, Canceled, Pending) == Pending;
            }

            public void Complete(PayloadCommandResult result)
            {
                Result = result;
                Interlocked.Exchange(ref state, Completed);
                completed.Set();
            }

            public bool Wait(TimeSpan timeout)
            {
                return completed.WaitOne(timeout);
            }

            public void Wait()
            {
                completed.WaitOne();
            }

            public void Dispose()
            {
                completed.Dispose();
            }
        }
    }
}
