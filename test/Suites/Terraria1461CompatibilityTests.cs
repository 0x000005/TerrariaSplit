using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using TerrariaSplit.Compatibility;
using TerrariaSplit.MemoryBridge.Payload;
using TerrariaSplit.Terraria.Memory;

namespace TerrariaSplit.Tests;

internal static class Terraria1461CompatibilityTests
{
    public static IEnumerable<TestCase> All()
    {
        yield return TestCase.Sync("race hook contracts survive token MVID and method body changes while retaining signatures", TestSuite.Core, SemanticHookJourney);
        yield return TestCase.Sync("native146x validates hook signatures luck call structures menu memory schema and scale against the installed game", TestSuite.Native, NativeCompatibilityJourney);
    }

    private static void SemanticHookJourney()
    {
        var methods = new List<MethodInfo>();
        for (int version = 1; version <= 2; version++)
        {
            var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("Terraria") { Version = new Version(1, 4, 6, version) }, AssemblyBuilderAccess.RunAndCollect);
            ModuleBuilder module = assembly.DefineDynamicModule("Terraria");
            for (int i = 0; i < version; i++)
            {
                TypeBuilder dummy = module.DefineType("Padding" + i, TypeAttributes.Public);
                dummy.DefineMethod("Ignore", MethodAttributes.Public | MethodAttributes.Static, typeof(void), Type.EmptyTypes).GetILGenerator().Emit(OpCodes.Ret);
                dummy.CreateType();
            }
            Type fileData = module.DefineType("Terraria.IO.PlayerFileData", TypeAttributes.Public).CreateType()!;
            TypeBuilder main = module.DefineType("Terraria.Main", TypeAttributes.Public);
            MethodBuilder select = main.DefineMethod("SelectPlayer", MethodAttributes.Public | MethodAttributes.Static, typeof(void), [fileData]);
            ILGenerator il = select.GetILGenerator();
            for (int i = 0; i < version; i++) il.Emit(OpCodes.Nop);
            il.Emit(OpCodes.Ret);
            main.DefineMethod("SelectPlayer", MethodAttributes.Public | MethodAttributes.Static, typeof(void), [typeof(int)]).GetILGenerator().Emit(OpCodes.Ret);
            Type created = main.CreateType()!;
            MethodInfo method = created.GetMethod("SelectPlayer", [fileData])!;
            methods.Add(method);
            Check.True(TerrariaRaceHookContract.HasManagedBody(method));
            Check.False(TerrariaRaceHookContract.HasManagedBody(created.GetMethod("SelectPlayer", [typeof(int)])!));
        }
        Check.False(methods[0].MetadataToken == methods[1].MetadataToken);
        Check.False(methods[0].Module.ModuleVersionId == methods[1].Module.ModuleVersionId);
        Check.False(methods[0].GetMethodBody()!.GetILAsByteArray()!.SequenceEqual(methods[1].GetMethodBody()!.GetILAsByteArray()!));
        Check.Equal(TerrariaRaceHookContract.MethodIdentity(methods[0]), TerrariaRaceHookContract.MethodIdentity(methods[1]));
    }

    private static void NativeCompatibilityJourney()
    {
        string binary = Environment.GetEnvironmentVariable("TERRARIA_SPLIT_TEST_TERRARIA_EXE") ??
            @"C:\Program Files (x86)\Steam\steamapps\common\Terraria\Terraria.exe";
        if (!File.Exists(binary)) throw new FileNotFoundException("The native146x audit requires Terraria 1.4.6.x.", binary);
        byte[] image = File.ReadAllBytes(binary);
        using var stream = new MemoryStream(image, writable: false);
        using var pe = new PEReader(stream);
        MetadataReader metadata = pe.GetMetadataReader();
        Guid mvid = metadata.GetGuid(metadata.GetModuleDefinition().Mvid);
        Check.True(TerrariaBuilds.IsRaceVersion(metadata.GetAssemblyDefinition().Version));
        Check.Equal(Machine.I386, pe.PEHeaders.CoffHeader.Machine);
        var names = new TypeNames();
        var methods = new Dictionary<string, (int Token, byte[] Body)>(StringComparer.Ordinal);
        var byToken = new Dictionary<int, string>();
        var fields = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (TypeDefinitionHandle handle in metadata.TypeDefinitions)
        {
            TypeDefinition type = metadata.GetTypeDefinition(handle);
            string typeName = names.GetTypeFromDefinition(metadata, handle, 0);
            fields[typeName] = type.GetFields().Select(field => metadata.GetString(metadata.GetFieldDefinition(field).Name)).ToHashSet(StringComparer.Ordinal);
            foreach (MethodDefinitionHandle methodHandle in type.GetMethods())
            {
                MethodDefinition method = metadata.GetMethodDefinition(methodHandle);
                MethodSignature<string> signature = method.DecodeSignature(names, (object?)null);
                string key = typeName + "." + metadata.GetString(method.Name) + "(" + string.Join(",", signature.ParameterTypes) + ")";
                int token = MetadataTokens.GetToken(methodHandle);
                byToken[token] = key;
                if (method.RelativeVirtualAddress != 0)
                    methods[key] = (token, pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes()!);
            }
        }
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(TestDirectory.FindSourceRoot(),
            "src", "TerrariaSplit.MemoryBridge.Payload", "terraria-compatibility.json")));
        JsonElement client = manifest.RootElement.GetProperty("supportedClients")[0];
        Check.Equal(TerrariaBuilds.RaceVersionFamily, client.GetProperty("terrariaVersionFamily").GetString());
        int auditedCount = 0;
        foreach (string requiredMethod in TerrariaRaceHookContract.RequiredMethods)
        {
            Check.True(methods[requiredMethod].Body.Length > 0);
            auditedCount++;
        }
        Check.Equal(50, auditedCount);
        var luckCalls = new List<string>();
        var naturalCalls = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var pair in methods)
        {
            foreach (Instruction instruction in Decode(pair.Value.Body))
            {
                if (instruction.Opcode != OpCodes.Call && instruction.Opcode != OpCodes.Callvirt) continue;
                int token = BitConverter.ToInt32(pair.Value.Body, instruction.Operand);
                if (!byToken.TryGetValue(token, out string? target)) continue;
                if (target.StartsWith("Terraria.GameContent.Luck.Roll", StringComparison.Ordinal))
                    luckCalls.Add(pair.Key + "->" + target);
                if (pair.Key == "Terraria.Main.UpdateTime()" &&
                    (target.StartsWith("Terraria.Main.StartRain(") || target.StartsWith("Terraria.Main.StartSlimeRain(") || target.StartsWith("Terraria.NPC.SpawnOnPlayer(")))
                    naturalCalls[target] = naturalCalls.GetValueOrDefault(target) + 1;
            }
        }
        Check.Sequence(TerrariaRaceHookContract.LuckCallSites, luckCalls.Order(StringComparer.Ordinal));
        Check.Equal(10, luckCalls.Count);
        Check.Equal(3, naturalCalls["Terraria.Main.StartRain(System.Boolean,System.Nullable{System.Single},System.Boolean)"]);
        Check.Equal(1, naturalCalls["Terraria.Main.StartSlimeRain(System.Boolean)"]);
        Check.Equal(7, naturalCalls["Terraria.NPC.SpawnOnPlayer(System.Int32,System.Int32,System.Single,System.Single,System.Single,System.Single)"]);
        // Validate the ingredient-local and RNG call structure used by the shimmer transpiler.
        byte[] shimmerBody = methods["Terraria.WorldItem.GetShimmered()"].Body;
        Instruction[] shimmer = Decode(shimmerBody).ToArray();
        int ingredientStores = 0, alchemyRolls = 0;
        for (int index = 0; index < shimmer.Length; index++)
        {
            Instruction instruction = shimmer[index];
            if (instruction.Opcode == OpCodes.Call || instruction.Opcode == OpCodes.Callvirt)
            {
                EntityHandle called = MetadataTokens.EntityHandle(BitConverter.ToInt32(shimmerBody, instruction.Operand));
                if (called.Kind == HandleKind.MemberReference)
                {
                    MemberReference member = metadata.GetMemberReference((MemberReferenceHandle)called);
                    if (metadata.GetString(member.Name) == "get_Current" && member.Parent.Kind == HandleKind.TypeSpecification &&
                        names.GetTypeFromSpecification(metadata, null, (TypeSpecificationHandle)member.Parent, 0).Contains("Terraria.Recipe+RequiredItemEntry", StringComparison.Ordinal) &&
                        index + 1 < shimmer.Length && shimmer[index + 1].Opcode.Name!.StartsWith("stloc", StringComparison.Ordinal))
                        ingredientStores++;
                }
            }
            if (instruction.Opcode == OpCodes.Ldsfld && index + 2 < shimmer.Length && shimmer[index + 1].Opcode == OpCodes.Ldc_I4_3 &&
                shimmer[index + 2].Opcode == OpCodes.Callvirt)
            {
                FieldDefinition field = metadata.GetFieldDefinition(MetadataTokens.FieldDefinitionHandle(
                    BitConverter.ToInt32(shimmerBody, instruction.Operand) & 0x00ffffff));
                if (metadata.GetString(field.Name) == "rand") alchemyRolls++;
            }
        }
        Check.True(ingredientStores > 0);
        Check.Equal(1, alchemyRolls);
        Check.True(methods.ContainsKey("Terraria.Main.ClearPendingPlayerSelectCallbacks()"));
        foreach (string key in new[]
        {
            "Terraria.NPC.CheckActive()", "Terraria.NPC.EncourageDespawn(System.Int32)",
            "Terraria.NPC.checkDead()", "Terraria.NPC.AI()", "Terraria.Main.DrawInterface_35_YouDied()",
            "Terraria.Player.Spawn(Terraria.PlayerSpawnContext)",
            "Terraria.Item.NewItem(Terraria.DataStructures.IEntitySource,System.Int32,System.Int32,System.Int32,System.Int32,System.Int32,System.Int32,System.Boolean,System.Int32,Terraria.NewItemOwnership,System.Nullable{Microsoft.Xna.Framework.Vector2},Terraria.Item+NewItemModifier)"
        })
            if (!methods.ContainsKey(key)) throw new InvalidOperationException("Missing Boss penalty target: " + key);
        RequireFields(fields, "Terraria.Main", "gameMenu", "MenuUI", "player", "myPlayer", "npc", "mouseItem", "showSplash", "IsEngineLoaded");
        RequireFields(fields, "Terraria.Player", "inventory", "armor", "dye", "miscEquips", "miscDyes", "bank", "bank2", "bank3", "bank4",
            "zone1", "zone2", "zone3", "zone4", "zone5", "dead", "lastDeathPostion");
        RequireFields(fields, "Terraria.Item", "type", "stack");
        RequireFields(fields, "Terraria.NPC", "type", "active", "townNPC", "homeless", "homeTileX", "homeTileY", "activeTime", "lifeMax", "timeLeft");
        RequireFields(fields, "Terraria.Entity", "position", "width", "height");
        RequireFields(fields, "Terraria.GameContent.UI.States.UICharacterCreation", "_player", "_pasteTemplateButton");
        RequireFields(fields, "Terraria.GameContent.UI.States.UIWorldCreation", "_seedPlate", "_sizeButtons", "_difficultyButtons", "_evilButtons");
        RequireFields(fields, "Terraria.GameContent.UI.States.UIWorldCreationAdvanced", "_randomButton", "_seedPlate", "_seedButtons", "_backButton");
        RequireFields(fields, "Terraria.GameContent.UI.States.UIVirtualKeyboard", "_textBox", "_submitButton", "_submitButton2", "outerLayer1", "outerLayer2");
        TerrariaUiScalePatchPlan scale = TerrariaUiScalePatch.CreatePlan(image, IntPtr.Zero);
        Check.True(scale.CanApply);
        Check.Equal(3, scale.Writes.Count);
        byte[] patchedImage = TerrariaUiScalePatch.ApplyToBufferForTest(image);
        Check.True(TerrariaUiScalePatch.CreatePlan(patchedImage, IntPtr.Zero).AlreadyApplied);
        Console.WriteLine($"Race runtime contract verified: version={metadata.GetAssemblyDefinition().Version}, mvid={mvid}, hookSignatures={auditedCount}, luckCalls={luckCalls.Count}, naturalCalls=3/1/7, shimmerRolls={alchemyRolls}.");
    }

    private static void RequireFields(Dictionary<string, HashSet<string>> fields, string type, params string[] names)
    {
        foreach (string name in names)
            if (!fields.TryGetValue(type, out var available) || !available.Contains(name))
                throw new InvalidOperationException("Missing required Terraria 146x field: " + type + "." + name);
    }

    private sealed record Instruction(int Offset, OpCode Opcode, int Operand);
    private static readonly Dictionary<ushort, OpCode> Opcodes = typeof(OpCodes).GetFields()
        .Where(field => field.FieldType == typeof(OpCode)).Select(field => (OpCode)field.GetValue(null)!)
        .ToDictionary(op => unchecked((ushort)op.Value));

    private static IEnumerable<Instruction> Decode(byte[] body)
    {
        int position = 0;
        while (position < body.Length)
        {
            int start = position;
            ushort value = body[position++];
            if (value == 0xfe) value = (ushort)(0xfe00 | body[position++]);
            OpCode opcode = Opcodes[value];
            int size = opcode.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + BitConverter.ToInt32(body, position) * 4,
                _ => 4
            };
            yield return new(start, opcode, position);
            position += size;
        }
    }

    private sealed class TypeNames : ISignatureTypeProvider<string, object?>
    {
        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte kind)
        {
            TypeDefinition type = reader.GetTypeDefinition(handle);
            if (!type.GetDeclaringType().IsNil)
                return GetTypeFromDefinition(reader, type.GetDeclaringType(), kind) + "+" + reader.GetString(type.Name);
            string ns = reader.GetString(type.Namespace);
            return (ns.Length == 0 ? "" : ns + ".") + reader.GetString(type.Name);
        }
        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte kind)
        {
            TypeReference type = reader.GetTypeReference(handle);
            return reader.GetString(type.Namespace) + "." + reader.GetString(type.Name);
        }
        public string GetTypeFromSpecification(MetadataReader reader, object? context, TypeSpecificationHandle handle, byte kind) => reader.GetTypeSpecification(handle).DecodeSignature(this, context);
        public string GetPrimitiveType(PrimitiveTypeCode code) => "System." + code;
        public string GetArrayType(string element, ArrayShape shape) => element + "[" + new string(',', shape.Rank - 1) + "]";
        public string GetByReferenceType(string element) => element + "&";
        public string GetFunctionPointerType(MethodSignature<string> signature) => "fnptr";
        public string GetGenericInstantiation(string type, ImmutableArray<string> args) => System.Text.RegularExpressions.Regex.Replace(type, "`[0-9]+$", "") + "{" + string.Join(",", args) + "}";
        public string GetGenericMethodParameter(object? context, int index) => "!!" + index;
        public string GetGenericTypeParameter(object? context, int index) => "!" + index;
        public string GetModifiedType(string modifier, string element, bool required) => element;
        public string GetPinnedType(string element) => element;
        public string GetPointerType(string element) => element + "*";
        public string GetSZArrayType(string element) => element + "[]";
    }
}
