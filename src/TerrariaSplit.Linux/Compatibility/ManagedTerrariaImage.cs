using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace TerrariaSplit.Linux.Compatibility;

// Reads PE metadata and IL only. It never loads Terraria or its dependencies into the CLR.
internal sealed class ManagedTerrariaImage : IDisposable
{
    private static readonly Dictionary<ushort, OpCode> Opcodes = typeof(OpCodes).GetFields()
        .Where(field => field.FieldType == typeof(OpCode))
        .Select(field => (OpCode)field.GetValue(null)!)
        .ToDictionary(opcode => unchecked((ushort)opcode.Value));
    private readonly PEReader pe;
    private readonly MetadataReader reader;
    private readonly TypeNames names = new();
    private readonly Dictionary<int, string> methodNames = [];

    internal ManagedTerrariaImage(byte[] image)
    {
        pe = new PEReader(new MemoryStream(image, writable: false));
        try
        {
            if (!pe.HasMetadata) throw new BadImageFormatException("A managed PE image is required.");
            reader = pe.GetMetadataReader();
            AssemblyDefinition assembly = reader.GetAssemblyDefinition();
            AssemblyName = reader.GetString(assembly.Name);
            Version = assembly.Version;
            ModuleVersionId = reader.GetGuid(reader.GetModuleDefinition().Mvid);
            Machine = pe.PEHeaders.CoffHeader.Machine;
            CorFlags = pe.PEHeaders.CorHeader?.Flags ?? throw new BadImageFormatException("A CLR header is required.");
            AssemblyReferences = reader.AssemblyReferences.Select(handle =>
            {
                AssemblyReference reference = reader.GetAssemblyReference(handle);
                return reader.GetString(reference.Name) + ", Version=" + reference.Version;
            }).Order(StringComparer.Ordinal).ToImmutableArray();
            foreach (TypeDefinitionHandle typeHandle in reader.TypeDefinitions)
            {
                TypeDefinition type = reader.GetTypeDefinition(typeHandle);
                string owner = names.GetTypeFromDefinition(reader, typeHandle, 0);
                foreach (FieldDefinitionHandle fieldHandle in type.GetFields())
                {
                    FieldDefinition field = reader.GetFieldDefinition(fieldHandle);
                    Fields.Add(owner + "." + reader.GetString(field.Name));
                }
                foreach (MethodDefinitionHandle methodHandle in type.GetMethods())
                {
                    MethodDefinition definition = reader.GetMethodDefinition(methodHandle);
                    MethodSignature<string> signature = definition.DecodeSignature(names, null);
                    string identity = Identity(owner, reader.GetString(definition.Name), signature);
                    methodNames.Add(MetadataTokens.GetToken(methodHandle), identity);
                    byte[] body = definition.RelativeVirtualAddress == 0 ? [] :
                        pe.GetMethodBody(definition.RelativeVirtualAddress).GetILBytes() ?? [];
                    bool hasManagedBody = body.Length > 0 &&
                        (definition.Attributes & MethodAttributes.Abstract) == 0 &&
                        (definition.ImplAttributes & MethodImplAttributes.CodeTypeMask) == MethodImplAttributes.IL &&
                        definition.GetGenericParameters().Count == 0 && type.GetGenericParameters().Count == 0;
                    Methods.Add(new ManagedMethod(identity, body, hasManagedBody, signature.ReturnType,
                        (definition.Attributes & MethodAttributes.Static) != 0, definition.GetGenericParameters().Count));
                }
            }
        }
        catch
        {
            pe.Dispose();
            throw;
        }
    }

    internal string AssemblyName { get; }
    internal Version Version { get; }
    internal Guid ModuleVersionId { get; }
    internal Machine Machine { get; }
    internal CorFlags CorFlags { get; }
    internal ImmutableArray<string> AssemblyReferences { get; }
    internal List<ManagedMethod> Methods { get; } = [];
    internal HashSet<string> Fields { get; } = new(StringComparer.Ordinal);

    internal byte[]? ReadEmbeddedAssembly(string name)
    {
        ManifestResource[] matches = reader.ManifestResources.Select(reader.GetManifestResource)
            .Where(resource => resource.Implementation.IsNil &&
                reader.GetString(resource.Name).EndsWith(name + ".dll", StringComparison.Ordinal)).ToArray();
        if (matches.Length != 1 || pe.PEHeaders.CorHeader == null) return null;
        var block = pe.GetSectionData(pe.PEHeaders.CorHeader.ResourcesDirectory.RelativeVirtualAddress);
        int offset = checked((int)matches[0].Offset);
        BlobReader resourceReader = block.GetReader(offset, checked(block.Length - offset));
        int length = resourceReader.ReadInt32();
        if (length <= 0 || length > resourceReader.RemainingBytes)
            throw new BadImageFormatException("Invalid embedded assembly resource length.");
        return resourceReader.ReadBytes(length);
    }

    internal string? CalledMethod(IlInstruction instruction)
    {
        if (instruction.Opcode != OpCodes.Call && instruction.Opcode != OpCodes.Callvirt) return null;
        EntityHandle handle = MetadataTokens.EntityHandle(instruction.Operand);
        if (handle.Kind == HandleKind.MethodDefinition)
            return methodNames.GetValueOrDefault(instruction.Operand);
        if (handle.Kind == HandleKind.MemberReference)
        {
            MemberReference member = reader.GetMemberReference((MemberReferenceHandle)handle);
            if (member.GetKind() != MemberReferenceKind.Method) return null;
            string owner = member.Parent.Kind switch
            {
                HandleKind.TypeDefinition => names.GetTypeFromDefinition(reader, (TypeDefinitionHandle)member.Parent, 0),
                HandleKind.TypeReference => names.GetTypeFromReference(reader, (TypeReferenceHandle)member.Parent, 0),
                HandleKind.TypeSpecification => names.GetTypeFromSpecification(reader, null, (TypeSpecificationHandle)member.Parent, 0),
                _ => ""
            };
            return Identity(owner, reader.GetString(member.Name), member.DecodeMethodSignature(names, null));
        }
        if (handle.Kind == HandleKind.MethodSpecification)
        {
            MethodSpecification specification = reader.GetMethodSpecification((MethodSpecificationHandle)handle);
            return CalledMethod(instruction with { Operand = MetadataTokens.GetToken(specification.Method) });
        }
        return null;
    }

    internal string? ReferencedField(IlInstruction instruction)
    {
        if (instruction.Opcode.OperandType != OperandType.InlineField) return null;
        EntityHandle handle = MetadataTokens.EntityHandle(instruction.Operand);
        if (handle.Kind != HandleKind.FieldDefinition) return null;
        FieldDefinition field = reader.GetFieldDefinition((FieldDefinitionHandle)handle);
        return names.GetTypeFromDefinition(reader, field.GetDeclaringType(), 0) + "." + reader.GetString(field.Name);
    }

    internal static ImmutableArray<IlInstruction> Decode(byte[] body)
    {
        var result = ImmutableArray.CreateBuilder<IlInstruction>();
        int position = 0;
        while (position < body.Length)
        {
            ushort value = body[position++];
            if (value == 0xfe)
            {
                RequireBytes(body, position, 1);
                value = (ushort)(0xfe00 | body[position++]);
            }
            if (!Opcodes.TryGetValue(value, out OpCode opcode))
                throw new BadImageFormatException("Unknown IL opcode.");
            int size = opcode.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => SwitchSize(body, position),
                _ => 4
            };
            RequireBytes(body, position, size);
            int operand = size switch
            {
                1 => body[position],
                2 => BitConverter.ToUInt16(body, position),
                >= 4 => BitConverter.ToInt32(body, position),
                _ => 0
            };
            result.Add(new IlInstruction(opcode, operand));
            position += size;
        }
        return result.ToImmutable();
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
            throw new BadImageFormatException("Truncated IL data.");
    }

    private static string Identity(string owner, string name, MethodSignature<string> signature) =>
        owner + "." + name + "(" + string.Join(",", signature.ParameterTypes) + ")";

    public void Dispose() => pe.Dispose();

    internal sealed record ManagedMethod(string Identity, byte[] Body, bool HasManagedBody,
        string ReturnType, bool IsStatic, int GenericParameterCount);
    internal readonly record struct IlInstruction(OpCode Opcode, int Operand);

    private sealed class TypeNames : ISignatureTypeProvider<string, object?>
    {
        public string GetTypeFromDefinition(MetadataReader metadata, TypeDefinitionHandle handle, byte kind)
        {
            TypeDefinition type = metadata.GetTypeDefinition(handle);
            return type.GetDeclaringType().IsNil ? Qualify(metadata.GetString(type.Namespace), metadata.GetString(type.Name)) :
                GetTypeFromDefinition(metadata, type.GetDeclaringType(), kind) + "+" + metadata.GetString(type.Name);
        }
        public string GetTypeFromReference(MetadataReader metadata, TypeReferenceHandle handle, byte kind)
        {
            TypeReference type = metadata.GetTypeReference(handle);
            return type.ResolutionScope.Kind == HandleKind.TypeReference ?
                GetTypeFromReference(metadata, (TypeReferenceHandle)type.ResolutionScope, kind) + "+" + metadata.GetString(type.Name) :
                Qualify(metadata.GetString(type.Namespace), metadata.GetString(type.Name));
        }
        public string GetTypeFromSpecification(MetadataReader metadata, object? context, TypeSpecificationHandle handle, byte kind) =>
            metadata.GetTypeSpecification(handle).DecodeSignature(this, context);
        private static string Qualify(string ns, string name) => ns.Length == 0 ? name : ns + "." + name;
        public string GetPrimitiveType(PrimitiveTypeCode code) => "System." + code;
        public string GetArrayType(string element, ArrayShape shape) => element + "[" + new string(',', shape.Rank - 1) + "]";
        public string GetByReferenceType(string element) => element + "&";
        public string GetFunctionPointerType(MethodSignature<string> signature) => "fnptr";
        public string GetGenericInstantiation(string type, ImmutableArray<string> args)
        {
            int arity = type.IndexOf('`');
            return (arity < 0 ? type : type[..arity]) + "{" + string.Join(",", args) + "}";
        }
        public string GetGenericMethodParameter(object? context, int index) => "!!" + index;
        public string GetGenericTypeParameter(object? context, int index) => "!" + index;
        public string GetModifiedType(string modifier, string element, bool required) => element;
        public string GetPinnedType(string element) => element;
        public string GetPointerType(string element) => element + "*";
        public string GetSZArrayType(string element) => element + "[]";
    }
}
