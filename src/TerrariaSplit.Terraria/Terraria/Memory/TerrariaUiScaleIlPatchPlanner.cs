using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace TerrariaSplit.Terraria.Memory;

// Resolve members from the target image, never from a particular build's metadata tokens.
internal static class TerrariaUiScaleIlPatchPlanner
{
    private const string MainType = "Terraria.Main";
    private const string OptionsType = "Terraria.IngameOptions";
    private const string LinksType = "Terraria.Initializers.UILinksInitializer";
    private const string InputType = "Terraria.GameInput.PlayerInput";
    private const string ProfileType = "Terraria.GameInput.PlayerInputProfile";
    private const string SingleType = "System.Single";
    private static readonly TypeNames Names = new();
    private static readonly Dictionary<ushort, OpCode> Opcodes = typeof(OpCodes).GetFields()
        .Where(field => field.FieldType == typeof(OpCode))
        .Select(field => (OpCode)field.GetValue(null)!)
        .ToDictionary(opcode => unchecked((ushort)opcode.Value));

    internal static TerrariaUiScalePatchPlan CreatePlan(byte[] image, IntPtr baseAddress, bool isLoadedImage)
    {
        try
        {
            using var stream = new MemoryStream(image, writable: false);
            using var pe = new PEReader(stream, isLoadedImage ? PEStreamOptions.IsLoadedImage : PEStreamOptions.Default);
            MetadataReader reader = pe.GetMetadataReader();
            if (pe.PEHeaders.CoffHeader.Machine != Machine.I386 ||
                reader.GetString(reader.GetAssemblyDefinition().Name) != "Terraria")
                return TerrariaUiScalePatchPlan.Failed("UI scale requires an x86 Terraria managed image.");

            MethodCode draw = ReadMethod(pe, reader, image, isLoadedImage, OptionsType, "Draw", "System.Void",
                MainType, "Microsoft.Xna.Framework.Graphics.SpriteBatch");
            MethodCode specials = ReadMethod(pe, reader, image, isLoadedImage, LinksType, "HandleOptionsSpecials", "System.Void");

            var display = new List<Instruction>();
            var assignment = new List<Instruction>();
            var gamepad = new List<Instruction>();
            var displayLocals = new HashSet<int>();
            Instruction[] il = draw.Instructions;
            for (int i = 0; i + 11 < il.Length; i++)
            {
                if (Field(reader, il[i], OpCodes.Ldsfld, MainType, "temporaryGUIScaleSlider", isStatic: true) &&
                    Float(il[i + 1], 0.5f) && Is(il[i + 2], OpCodes.Sub) && Range(il[i + 3], 1.5f, 2.5f) &&
                    Is(il[i + 4], OpCodes.Div) && Float(il[i + 5], 0f) && Float(il[i + 6], 1f) &&
                    Call(reader, il[i + 7], "Microsoft.Xna.Framework.MathHelper", "Clamp", SingleType, SingleType, SingleType, SingleType) &&
                    Is(il[i + 8], OpCodes.Ldc_I4_0) && Is(il[i + 9], OpCodes.Ldnull) &&
                    Call(reader, il[i + 10], OptionsType, "DrawValueBar", SingleType,
                        "Microsoft.Xna.Framework.Graphics.SpriteBatch", SingleType, SingleType, "System.Int32", "Terraria.Utils+ColorLerpMethod") &&
                    Local(il[i + 11], store: true) is int local)
                {
                    display.Add(il[i + 3]);
                    displayLocals.Add(local);
                }
            }
            for (int i = 0; i + 5 < il.Length; i++)
            {
                if (Local(il[i], store: false) is int local && displayLocals.Contains(local) &&
                    Range(il[i + 1], 1.5f, 2.5f) && Is(il[i + 2], OpCodes.Mul) &&
                    Float(il[i + 3], 0.5f) && Is(il[i + 4], OpCodes.Add) &&
                    Field(reader, il[i + 5], OpCodes.Stsfld, MainType, "temporaryGUIScaleSlider", isStatic: true))
                    assignment.Add(il[i + 1]);
            }

            il = specials.Instructions;
            for (int i = 0; i + 7 < il.Length; i++)
            {
                if (Call(reader, il[i], MainType, "get_UIScaleWanted", SingleType) && Float(il[i + 1], 0.5f) &&
                    Range(il[i + 2], 2f, 3f) && Call(reader, il[i + 3], InputType, "get_CurrentProfile", ProfileType) &&
                    Field(reader, il[i + 4], OpCodes.Ldfld, ProfileType, "InterfaceDeadzoneX", isStatic: false) &&
                    Float(il[i + 5], 0.35f) && Call(reader, il[i + 6], LinksType, "HandleSliderHorizontalInput", SingleType,
                        SingleType, SingleType, SingleType, SingleType, SingleType) &&
                    Call(reader, il[i + 7], MainType, "set_UIScale", "System.Void", SingleType))
                    gamepad.Add(il[i + 2]);
            }

            if (display.Count != 1 || assignment.Count != 1 || gamepad.Count != 1)
                return TerrariaUiScalePatchPlan.Failed(
                    $"UI scale IL structure mismatch: expected one site each; mouse display={display.Count}, mouse assignment={assignment.Count}, gamepad={gamepad.Count}.");

            var writes = new List<PatchWrite>();
            AddWrite(draw, display[0], 2.5f);
            AddWrite(draw, assignment[0], 2.5f);
            AddWrite(specials, gamepad[0], 3f);
            return writes.Count == 0
                ? TerrariaUiScalePatchPlan.AlreadyAppliedPlan("Terraria UI scale enhancement is already active up to 300%.")
                : TerrariaUiScalePatchPlan.Apply(writes, "Terraria UI scale enhancement will be patched to 300% (member and IL structure validated).");

            void AddWrite(MethodCode method, Instruction instruction, float value)
            {
                if (Float(instruction, value)) return;
                int offset = checked(method.IlImageOffset + instruction.OperandOffset);
                writes.Add(new PatchWrite(IntPtr.Add(baseAddress, offset), BitConverter.GetBytes(value), image.AsSpan(offset, 4).ToArray()));
            }
        }
        catch (Exception ex) when (ex is BadImageFormatException or InvalidOperationException or ArgumentException or OverflowException)
        {
            return TerrariaUiScalePatchPlan.Failed("UI scale metadata/IL validation failed: " + ex.Message);
        }
    }

    private static MethodCode ReadMethod(PEReader pe, MetadataReader reader, byte[] image, bool loaded,
        string owner, string name, string result, params string[] parameters)
    {
        MethodDefinitionHandle[] methods = reader.TypeDefinitions
            .Where(handle => Names.GetTypeFromDefinition(reader, handle, 0) == owner)
            .SelectMany(handle => reader.GetTypeDefinition(handle).GetMethods())
            .Where(handle =>
            {
                MethodDefinition method = reader.GetMethodDefinition(handle);
                return reader.GetString(method.Name) == name && (method.Attributes & MethodAttributes.Static) != 0 &&
                    Signature(method.DecodeSignature(Names, null), result, parameters);
            }).ToArray();
        if (methods.Length != 1)
            throw new BadImageFormatException($"Expected one static {owner}.{name} with the required signature; found {methods.Length}.");

        int rva = reader.GetMethodDefinition(methods[0]).RelativeVirtualAddress;
        MethodBodyBlock body = pe.GetMethodBody(rva);
        byte[] bytes = body.GetILBytes() ?? throw new BadImageFormatException("Missing method IL.");
        int offset = loaded ? rva : FileOffset(pe.PEHeaders, rva);
        RequireBytes(image, offset, 1);
        int headerSize;
        if ((image[offset] & 3) == 2) headerSize = 1;
        else if ((image[offset] & 3) == 3)
        {
            RequireBytes(image, offset, 12);
            headerSize = (image[offset + 1] >> 4) * 4;
            if (headerSize < 12) throw new BadImageFormatException("Invalid fat IL header.");
        }
        else throw new BadImageFormatException("Invalid IL header.");
        int ilOffset = checked(offset + headerSize);
        RequireBytes(image, ilOffset, bytes.Length);
        if (!image.AsSpan(ilOffset, bytes.Length).SequenceEqual(bytes))
            throw new BadImageFormatException("Method IL mapping disagrees with the PE image.");
        return new MethodCode(ilOffset, Decode(bytes));
    }

    private static int FileOffset(PEHeaders headers, int rva)
    {
        foreach (SectionHeader section in headers.SectionHeaders)
            if (rva >= section.VirtualAddress && (long)rva < (long)section.VirtualAddress + section.SizeOfRawData)
                return checked(section.PointerToRawData + rva - section.VirtualAddress);
        throw new BadImageFormatException("Method RVA is outside the PE file sections.");
    }

    private static Instruction[] Decode(byte[] bytes)
    {
        var instructions = new List<Instruction>();
        int position = 0;
        while (position < bytes.Length)
        {
            ushort value = bytes[position++];
            if (value == 0xfe)
            {
                RequireBytes(bytes, position, 1);
                value = (ushort)(0xfe00 | bytes[position++]);
            }
            if (!Opcodes.TryGetValue(value, out OpCode opcode)) throw new BadImageFormatException("Unknown IL opcode.");
            int size = opcode.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => SwitchSize(bytes, position),
                _ => 4
            };
            RequireBytes(bytes, position, size);
            int operand = size switch
            {
                1 => bytes[position],
                2 => BitConverter.ToUInt16(bytes, position),
                >= 4 => BitConverter.ToInt32(bytes, position),
                _ => 0
            };
            instructions.Add(new Instruction(opcode, position, operand));
            position += size;
        }
        return instructions.ToArray();
    }

    private static int SwitchSize(byte[] bytes, int offset)
    {
        RequireBytes(bytes, offset, 4);
        int count = BitConverter.ToInt32(bytes, offset);
        if (count < 0) throw new BadImageFormatException("Invalid IL switch count.");
        return checked(4 + count * 4);
    }

    private static void RequireBytes(byte[] bytes, int offset, int count)
    {
        if (offset < 0 || count < 0 || offset > bytes.Length - count)
            throw new BadImageFormatException("Truncated PE or IL data.");
    }

    private static bool Is(Instruction instruction, OpCode opcode) => instruction.Opcode == opcode;
    private static bool Float(Instruction instruction, float value) =>
        Is(instruction, OpCodes.Ldc_R4) && instruction.Operand == BitConverter.SingleToInt32Bits(value);
    private static bool Range(Instruction instruction, float original, float patched) => Float(instruction, original) || Float(instruction, patched);

    private static int? Local(Instruction instruction, bool store)
    {
        if (Is(instruction, store ? OpCodes.Stloc : OpCodes.Ldloc) || Is(instruction, store ? OpCodes.Stloc_S : OpCodes.Ldloc_S))
            return instruction.Operand;
        int compactIndex = instruction.Opcode.Value - (store ? OpCodes.Stloc_0.Value : OpCodes.Ldloc_0.Value);
        return compactIndex is >= 0 and <= 3 ? compactIndex : null;
    }

    private static bool Field(MetadataReader reader, Instruction instruction, OpCode opcode, string owner, string name, bool isStatic)
    {
        if (!Is(instruction, opcode)) return false;
        EntityHandle handle = MetadataTokens.EntityHandle(instruction.Operand);
        if (handle.Kind != HandleKind.FieldDefinition) return false;
        FieldDefinition field = reader.GetFieldDefinition((FieldDefinitionHandle)handle);
        return reader.GetString(field.Name) == name && Names.GetTypeFromDefinition(reader, field.GetDeclaringType(), 0) == owner &&
            field.DecodeSignature(Names, null) == SingleType && ((field.Attributes & FieldAttributes.Static) != 0) == isStatic;
    }

    private static bool Call(MetadataReader reader, Instruction instruction, string owner, string name, string result, params string[] parameters)
    {
        if (!Is(instruction, OpCodes.Call)) return false;
        EntityHandle handle = MetadataTokens.EntityHandle(instruction.Operand);
        if (handle.Kind == HandleKind.MethodDefinition)
        {
            MethodDefinition method = reader.GetMethodDefinition((MethodDefinitionHandle)handle);
            return reader.GetString(method.Name) == name && Names.GetTypeFromDefinition(reader, method.GetDeclaringType(), 0) == owner &&
                (method.Attributes & MethodAttributes.Static) != 0 && Signature(method.DecodeSignature(Names, null), result, parameters);
        }
        if (handle.Kind == HandleKind.MemberReference)
        {
            MemberReference member = reader.GetMemberReference((MemberReferenceHandle)handle);
            if (reader.GetString(member.Name) != name || member.GetKind() != MemberReferenceKind.Method) return false;
            string declaringType = member.Parent.Kind switch
            {
                HandleKind.TypeReference => Names.GetTypeFromReference(reader, (TypeReferenceHandle)member.Parent, 0),
                HandleKind.TypeDefinition => Names.GetTypeFromDefinition(reader, (TypeDefinitionHandle)member.Parent, 0),
                _ => ""
            };
            MethodSignature<string> signature = member.DecodeMethodSignature(Names, null);
            return declaringType == owner && !signature.Header.IsInstance && Signature(signature, result, parameters);
        }
        return false;
    }

    private static bool Signature(MethodSignature<string> signature, string result, string[] parameters) =>
        !signature.Header.IsInstance && signature.GenericParameterCount == 0 && signature.ReturnType == result &&
        signature.ParameterTypes.SequenceEqual(parameters);

    private sealed record MethodCode(int IlImageOffset, Instruction[] Instructions);
    private readonly record struct Instruction(OpCode Opcode, int OperandOffset, int Operand);

    private sealed class TypeNames : ISignatureTypeProvider<string, object?>
    {
        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte kind)
        {
            TypeDefinition type = reader.GetTypeDefinition(handle);
            return type.GetDeclaringType().IsNil ? Qualify(reader.GetString(type.Namespace), reader.GetString(type.Name))
                : GetTypeFromDefinition(reader, type.GetDeclaringType(), kind) + "+" + reader.GetString(type.Name);
        }
        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte kind)
        {
            TypeReference type = reader.GetTypeReference(handle);
            return type.ResolutionScope.Kind == HandleKind.TypeReference
                ? GetTypeFromReference(reader, (TypeReferenceHandle)type.ResolutionScope, kind) + "+" + reader.GetString(type.Name)
                : Qualify(reader.GetString(type.Namespace), reader.GetString(type.Name));
        }
        private static string Qualify(string ns, string name) => ns.Length == 0 ? name : ns + "." + name;
        public string GetTypeFromSpecification(MetadataReader reader, object? context, TypeSpecificationHandle handle, byte kind) => reader.GetTypeSpecification(handle).DecodeSignature(this, context);
        public string GetPrimitiveType(PrimitiveTypeCode code) => "System." + code;
        public string GetArrayType(string element, ArrayShape shape) => element + "[" + new string(',', shape.Rank - 1) + "]";
        public string GetByReferenceType(string element) => element + "&";
        public string GetFunctionPointerType(MethodSignature<string> signature) => "fnptr";
        public string GetGenericInstantiation(string type, ImmutableArray<string> args) => type + "<" + string.Join(",", args) + ">";
        public string GetGenericMethodParameter(object? context, int index) => "!!" + index;
        public string GetGenericTypeParameter(object? context, int index) => "!" + index;
        public string GetModifiedType(string modifier, string element, bool required) => element;
        public string GetPinnedType(string element) => element;
        public string GetPointerType(string element) => element + "*";
        public string GetSZArrayType(string element) => element + "[]";
    }
}
