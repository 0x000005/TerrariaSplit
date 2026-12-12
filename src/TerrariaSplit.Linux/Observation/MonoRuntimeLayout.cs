using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;

namespace TerrariaSplit.Linux.Observation;

internal sealed record MonoRuntimeField(int Offset, bool IsStatic, SignatureTypeCode Type, ulong StaticAddress, string? TypeName = null);
internal readonly record struct MonoMetadataType(SignatureTypeCode Code, string? Name = null);

/// <summary>
/// Read-only embedded Mono x64 metadata traversal. The native accessor structure is checked before
/// using ABI offsets, and runtime class tokens/names/field order are checked against the PE.
/// No target function is invoked and no target thread is suspended.
/// </summary>
internal sealed partial class MonoRuntimeLayout
{
    private static readonly string[] FactTypes =
        ["Terraria.Main", "Terraria.NPC", "Terraria.Player", "Terraria.Item", "Terraria.Chest", "Terraria.Entity"];

    private readonly Dictionary<string, Dictionary<string, MonoRuntimeField>> classes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ulong> classAddresses = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> baseTypes = new(StringComparer.Ordinal);
    private readonly Dictionary<int, string> metadataTypeNames = [];
    private readonly Dictionary<string, TypeDefinitionHandle> definitions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(ulong Class, string Name), MonoRuntimeField> dynamicListFields = new();
    private readonly ConcurrentDictionary<ulong, string> objectTypeNames = new();
    private readonly ImmutableArray<byte> metadataImage;
    private readonly ulong gameImage;
    private readonly int domainId;
    private readonly ulong domainAddress;
    private readonly ulong domain;
    private readonly LinuxTerrariaProcessInfo owner;

    private MonoRuntimeLayout(LinuxTerrariaProcessInfo owner, ulong image, ulong domainAddress, ulong domain, int domainId, Entry entry)
    {
        this.owner = owner;
        this.entry = entry;
        assemblyStamp = FileStamp.Read(owner.ManagedAssemblyPath);
        gameImage = image;
        this.domainAddress = domainAddress;
        this.domain = domain;
        this.domainId = domainId;
        using FileStream stream = File.OpenRead(owner.ManagedAssemblyPath);
        using var pe = new PEReader(stream);
        metadataImage = pe.GetMetadata().GetContent();
        MetadataReader metadata = pe.GetMetadataReader();
        foreach (TypeDefinitionHandle handle in metadata.TypeDefinitions)
        {
            TypeDefinition type = metadata.GetTypeDefinition(handle);
            string fullName = $"{metadata.GetString(type.Namespace)}.{metadata.GetString(type.Name)}";
            definitions.TryAdd(fullName, handle);
            metadataTypeNames[MetadataTokens.GetToken(handle)] = fullName;
        }
    }

    // Only the writer touches the copied maps. Published class and field maps stay immutable.
    private MonoRuntimeLayout(MonoRuntimeLayout source)
    {
        owner = source.owner;
        entry = source.entry;
        assemblyStamp = source.assemblyStamp;
        gameImage = source.gameImage;
        domainAddress = source.domainAddress;
        domain = source.domain;
        domainId = source.domainId;
        metadataImage = source.metadataImage;
        definitions = source.definitions;
        metadataTypeNames = source.metadataTypeNames;
        dynamicListFields = source.dynamicListFields;
        objectTypeNames = source.objectTypeNames;
        classes = new(source.classes, StringComparer.Ordinal);
        classAddresses = new(source.classAddresses, StringComparer.Ordinal);
        baseTypes = new(source.baseTypes, StringComparer.Ordinal);
    }

    public int FieldCount => classes.Values.Sum(fields => fields.Count);
    public bool HasCompleteFactLayout =>
        Field("NPC", "downedSlimeKing") is { StaticAddress: > 0 } &&
        Field("Player", "inventory") is not null && Field("Player", "bank4") is not null &&
        Field("Player", "zone5") is not null && Field("Item", "stack") is not null &&
        Field("Chest", "item") is not null && (Field("NPC", "active") ?? Field("Entity", "active")) is not null;
    public MonoRuntimeField? Field(string type, string name)
    {
        string fullName = type.Contains('.') ? type : $"Terraria.{type}";
        for (int depth = 0; depth < 64; depth++)
        {
            if (classes.TryGetValue(fullName, out var fields) && fields.TryGetValue(name, out var field)) return field;
            if (!baseTypes.TryGetValue(fullName, out string? parent)) break;
            fullName = parent;
        }
        return null;
    }

    public bool IsObject(LinuxProcessMemoryReader memory, ulong address, string type) =>
        memory.Process == owner &&
        classAddresses.TryGetValue(type.Contains('.') ? type : $"Terraria.{type}", out ulong expectedClass) &&
        memory.TryReadPointer(address, out ulong vtable) && vtable != 0 &&
        memory.TryReadPointer(vtable, out ulong actualClass) && actualClass == expectedClass;

    public string? ObjectType(LinuxProcessMemoryReader memory, ulong address)
    {
        if (memory.Process != owner || address == 0 || !memory.TryReadPointer(address, out ulong vtable) || vtable == 0 ||
            !memory.TryReadPointer(vtable, out ulong klass) || klass == 0) return null;
        if (objectTypeNames.TryGetValue(klass, out string? cached)) return cached;
        if (!memory.TryReadPointer(klass + 0x38, out ulong image) || image != gameImage ||
            !memory.TryReadInt32(klass + 0x50, out int token) || !metadataTypeNames.TryGetValue(token, out string? expected) ||
            !memory.TryReadPointer(klass + 0x40, out ulong nameAddress) ||
            !memory.TryReadPointer(klass + 0x48, out ulong namespaceAddress)) return null;
        string? name = ReadString(memory, nameAddress);
        string? ns = ReadString(memory, namespaceAddress);
        if (name is null || ns is null || $"{ns}.{name}" != expected) return null;
        objectTypeNames[klass] = expected;
        return expected;
    }

    /// <summary>Resolves requested game fields, or the two observed fields of an initialized List&lt;T&gt;.</summary>
    public MonoRuntimeField? ObjectField(LinuxProcessMemoryReader memory, ulong address, string name)
    {
        if (memory.Process != owner) return null;
        string? gameType = ObjectType(memory, address);
        if (gameType is not null) return Field(gameType, name);
        if (name is not ("_items" or "_size") || address == 0 ||
            !memory.TryReadPointer(address, out ulong vtable) || vtable == 0 ||
            !memory.TryReadPointer(vtable, out ulong klass) || klass == 0) return null;
        if (dynamicListFields.TryGetValue((klass, name), out var cached)) return cached;
        if (!memory.TryReadPointer(klass + 0x40, out ulong className) || ReadString(memory, className) != "List`1" ||
            !memory.TryReadPointer(klass + 0x48, out ulong ns) || ReadString(memory, ns) != "System.Collections.Generic" ||
            !memory.TryReadByte(klass + 0x1B, out byte kind) || kind != 3 ||
            !memory.TryReadPointer(klass + 0xE0, out ulong genericClass) || genericClass == 0 ||
            !memory.TryReadPointer(genericClass, out ulong definition) || definition == 0 ||
            !memory.TryReadInt32(definition + 0xF0, out int count) || count is <= 0 or > 64 ||
            !memory.TryReadPointer(klass + 0x90, out ulong fields) || fields == 0) return null;
        for (int index = 0; index < count; index++)
        {
            ulong field = fields + (ulong)index * 0x20;
            if (!memory.TryReadPointer(field + 8, out ulong fieldName) || ReadString(memory, fieldName) != name) continue;
            if (!memory.TryReadPointer(field + 0x10, out ulong parent) || parent != klass ||
                !memory.TryReadInt32(field + 0x18, out int offset) || offset is < 16 or > 4096 ||
                !memory.TryReadPointer(field, out ulong type) || type == 0 ||
                !memory.TryReadUInt16(type + 8, out ushort attributes) || (attributes & (ushort)FieldAttributes.Static) != 0 ||
                !memory.TryReadByte(type + 10, out byte code) ||
                (name == "_items" ? code != 0x1D : code != 0x08)) return null;
            var resolved = new MonoRuntimeField(offset, false,
                name == "_items" ? SignatureTypeCode.SZArray : SignatureTypeCode.Int32, 0);
            dynamicListFields[(klass, name)] = resolved;
            return resolved;
        }
        return null;
    }

    private static MonoRuntimeLayout ProbeRuntime(LinuxTerrariaProcessInfo process, LinuxProcessMemoryReader memory, Entry entry)
    {
        if (process.Architecture != "x64")
            throw new InvalidDataException("Native Mono layout supports x64 only.");
        var elf = new Elf64Image(process.ExecutablePath);
        int domainIdOffset = ValidateRuntime(elf);
        ulong bias = ReadLoadBias(process, elf);
        ulong assembliesAddress = elf.Symbol("loaded_assemblies");
        ulong domainAddress = elf.Symbol("mono_root_domain");
        if (assembliesAddress == 0 || domainAddress == 0 ||
            !memory.TryReadPointer(domainAddress + bias, out ulong domain) || domain == 0 ||
            !memory.TryReadInt32(domain + (ulong)domainIdOffset, out int domainId) || domainId is < 0 or > 256 ||
            !memory.TryReadPointer(assembliesAddress + bias, out ulong node))
            throw new InvalidDataException("Mono root domain or assembly list is unavailable.");

        ulong image = 0;
        var seen = new HashSet<ulong>();
        for (int index = 0; node != 0 && index < 1024 && seen.Add(node); index++)
        {
            if (!memory.TryReadPointer(node, out ulong assembly) ||
                !memory.TryReadPointer(assembly + 0x60, out ulong candidateImage) ||
                !memory.TryReadPointer(candidateImage + 0x30, out ulong nameAddress)) break;
            string? name = ReadString(memory, nameAddress);
            if (name is not null && Path.GetFileNameWithoutExtension(name) == Path.GetFileNameWithoutExtension(process.ManagedAssemblyPath))
            {
                if (image != 0 && image != candidateImage)
                    throw new InvalidDataException("Multiple matching Mono game images are loaded.");
                image = candidateImage;
            }
            if (!memory.TryReadPointer(node + 8, out node)) break;
        }
        if (image == 0) throw new InvalidDataException("Game assembly is not loaded in the Mono assembly list.");

        return new MonoRuntimeLayout(process, image, domainAddress + bias, domain, domainId, entry);
    }

    private void ResolveTypes(LinuxProcessMemoryReader memory, IEnumerable<string> requiredTypes)
    {
        using var provider = MetadataReaderProvider.FromMetadataImage(metadataImage);
        MetadataReader metadata = provider.GetMetadataReader();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        foreach (string fullName in requiredTypes) ResolveType(fullName, 0);

        void ResolveType(string fullName, int depth)
        {
            if (depth >= 64 || !definitions.TryGetValue(fullName, out var handle) || !NeedsResolution(fullName)) return;
            ulong klass = FindClass(memory, gameImage, (uint)MetadataTokens.GetToken(handle));
            if (klass == 0) return; // A type that has not been initialized is not fabricated.
            ResolveRuntimeType(fullName, handle, klass, depth, null);
        }

        void ResolveRuntimeType(string fullName, TypeDefinitionHandle handle, ulong klass, int depth,
            MonoMetadataType[]? genericArguments)
        {
            if (depth >= 64 || !visited.Add(fullName)) return;
            TypeDefinition type = metadata.GetTypeDefinition(handle);
            string name = metadata.GetString(type.Name);
            string ns = metadata.GetString(type.Namespace);
            uint token = (uint)MetadataTokens.GetToken(handle);
            if (!memory.TryReadPointer(klass + 0x38, out ulong classImage) || classImage != gameImage ||
                !memory.TryReadPointer(klass + 0x40, out ulong className) || ReadString(memory, className) != name ||
                !memory.TryReadPointer(klass + 0x48, out ulong classNamespace) || ReadString(memory, classNamespace) != ns)
                throw new InvalidDataException("Mono class identity does not match the game metadata.");
            ulong definitionClass = klass;
            if (genericArguments is not null &&
                (!memory.TryReadByte(klass + 0x1B, out byte kind) || kind != 3 ||
                !memory.TryReadPointer(klass + 0xE0, out ulong genericClass) || genericClass == 0 ||
                !memory.TryReadPointer(genericClass, out definitionClass) || definitionClass == 0))
                throw new InvalidDataException("Mono generic parent does not expose its verified type definition.");
            if (!memory.TryReadInt32(definitionClass + 0x50, out int actualToken) || (uint)actualToken != token ||
                !memory.TryReadPointer(definitionClass + 0x38, out ulong definitionImage) || definitionImage != gameImage)
                throw new InvalidDataException("Mono parent definition token does not match the game metadata.");
            if (classAddresses.TryGetValue(fullName, out ulong previous) && klass != previous)
                throw new InvalidDataException("Mono class changed during layout extension.");
            classAddresses[fullName] = klass;
            if (!HasFields(fullName))
            {
                var fields = ReadFields(memory, metadata, type, klass, definitionClass, domainId, genericArguments);
                if (fields is not null) classes[fullName] = fields;
            }
            if (type.BaseType.Kind == HandleKind.TypeDefinition)
            {
                TypeDefinition parent = metadata.GetTypeDefinition((TypeDefinitionHandle)type.BaseType);
                string parentName = $"{metadata.GetString(parent.Namespace)}.{metadata.GetString(parent.Name)}";
                baseTypes[fullName] = parentName;
                ResolveType(parentName, depth + 1);
            }
            else if (type.BaseType.Kind == HandleKind.TypeSpecification)
            {
                BlobReader signature = metadata.GetBlobReader(metadata.GetTypeSpecification((TypeSpecificationHandle)type.BaseType).Signature);
                if (signature.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeInstance ||
                    signature.ReadSignatureTypeCode() != SignatureTypeCode.TypeHandle) return;
                EntityHandle parentHandle = signature.ReadTypeHandle();
                if (parentHandle.Kind != HandleKind.TypeDefinition) return;
                TypeDefinition parent = metadata.GetTypeDefinition((TypeDefinitionHandle)parentHandle);
                int count = signature.ReadCompressedInteger();
                if (count is < 1 or > 64 || count != parent.GetGenericParameters().Count)
                    throw new InvalidDataException("Invalid generic parent metadata argument count.");
                var arguments = new MonoMetadataType[count];
                for (int index = 0; index < count; index++)
                {
                    SignatureTypeCode code = signature.ReadSignatureTypeCode();
                    if (code == SignatureTypeCode.GenericTypeParameter)
                    {
                        int parameter = signature.ReadCompressedInteger();
                        if (genericArguments is null || parameter < 0 || parameter >= genericArguments.Length) return;
                        arguments[index] = genericArguments[parameter];
                    }
                    else if (code == SignatureTypeCode.TypeHandle)
                        arguments[index] = new(code, MetadataTypeName(metadata, signature.ReadTypeHandle()));
                    else if (code is SignatureTypeCode.String or SignatureTypeCode.Object or SignatureTypeCode.Boolean or
                        SignatureTypeCode.Byte or SignatureTypeCode.SByte or SignatureTypeCode.Int16 or SignatureTypeCode.UInt16 or
                        SignatureTypeCode.Int32 or SignatureTypeCode.UInt32 or SignatureTypeCode.Int64 or SignatureTypeCode.UInt64 or
                        SignatureTypeCode.Single or SignatureTypeCode.Double or SignatureTypeCode.Char)
                        arguments[index] = new(code);
                    else return;
                }
                if (signature.RemainingBytes != 0 || !memory.TryReadPointer(klass + 0x28, out ulong parentClass) || parentClass == 0)
                    throw new InvalidDataException("Mono generic parent or its metadata signature is unavailable.");
                string parentName = $"{metadata.GetString(parent.Namespace)}.{metadata.GetString(parent.Name)}@0x{parentClass:X}";
                baseTypes[fullName] = parentName;
                ResolveRuntimeType(parentName, (TypeDefinitionHandle)parentHandle, parentClass, depth + 1, arguments);
            }
        }
        if (Field("Main", "gameMenu") is not { IsStatic: true, Type: SignatureTypeCode.Boolean, StaticAddress: > 0 })
            throw new InvalidDataException("Main.gameMenu is not initialized or has an incompatible field signature.");
    }

    private static Dictionary<string, MonoRuntimeField>? ReadFields(LinuxProcessMemoryReader memory,
        MetadataReader metadata, TypeDefinition type, ulong klass, ulong definitionClass, int domainId,
        MonoMetadataType[]? genericArguments)
    {
        FieldDefinitionHandle[] metadataFields = type.GetFields().ToArray();
        if (!memory.TryReadInt32(definitionClass + 0xF0, out int count) || count != metadataFields.Length || count > 20000)
            return null;
        if (count == 0) return new(StringComparer.Ordinal);
        if (!memory.TryReadPointer(klass + 0x90, out ulong fields) || fields == 0) return null;
        ulong staticData = 0;
        if (memory.TryReadPointer(klass + 0xC8, out ulong runtimeInfo) && runtimeInfo != 0 &&
            memory.TryReadUInt16(runtimeInfo, out ushort maxDomain) && maxDomain >= domainId &&
            memory.TryReadPointer(runtimeInfo + 8 + (ulong)domainId * 8, out ulong vtable) && vtable != 0 &&
            memory.TryReadPointer(vtable, out ulong vtableClass) && vtableClass == klass &&
            memory.TryReadByte(vtable + 0x2F, out byte flags) && (flags & 4) != 0 &&
            memory.TryReadInt32(klass + 0x54, out int vtableSize) && vtableSize is >= 0 and <= 20000)
            memory.TryReadPointer(vtable + 0x48 + (ulong)vtableSize * 8, out staticData);

        var result = new Dictionary<string, MonoRuntimeField>(StringComparer.Ordinal);
        for (int index = 0; index < count; index++)
        {
            ulong fieldAddress = fields + (ulong)index * 0x20;
            FieldDefinition definition = metadata.GetFieldDefinition(metadataFields[index]);
            string name = metadata.GetString(definition.Name);
            if (!memory.TryReadPointer(fieldAddress + 8, out ulong fieldName) || ReadString(memory, fieldName) != name ||
                !memory.TryReadPointer(fieldAddress + 0x10, out ulong parent) || parent != klass ||
                !memory.TryReadInt32(fieldAddress + 0x18, out int offset))
                throw new InvalidDataException("Mono field order does not match the game metadata.");
            BlobReader signature = metadata.GetBlobReader(definition.Signature);
            if (signature.ReadSignatureHeader().Kind != SignatureKind.Field)
                throw new InvalidDataException("Invalid game field signature.");
            SignatureTypeCode fieldType = signature.ReadSignatureTypeCode();
            string? fieldTypeName = null;
            if (fieldType == SignatureTypeCode.GenericTypeParameter && genericArguments is not null)
            {
                int parameter = signature.ReadCompressedInteger();
                if (parameter < 0 || parameter >= genericArguments.Length ||
                    !memory.TryReadPointer(fieldAddress, out ulong runtimeType) || runtimeType == 0 ||
                    !memory.TryReadByte(runtimeType + 10, out byte runtimeCode))
                    throw new InvalidDataException("Mono generic field signature is unavailable.");
                MonoMetadataType argument = genericArguments[parameter];
                if (argument.Code == SignatureTypeCode.TypeHandle ? runtimeCode is not (0x11 or 0x12) : runtimeCode != (byte)argument.Code)
                    throw new InvalidDataException("Mono generic field type does not match its metadata argument.");
                fieldType = argument.Code;
                fieldTypeName = argument.Name;
            }
            else if (fieldType == SignatureTypeCode.TypeHandle)
                fieldTypeName = MetadataTypeName(metadata, signature.ReadTypeHandle());
            bool isStatic = (definition.Attributes & FieldAttributes.Static) != 0;
            bool isLiteral = (definition.Attributes & FieldAttributes.Literal) != 0;
            if (offset < 0 || offset > 1024 * 1024 || isLiteral) continue;
            result[name] = new MonoRuntimeField(offset, isStatic, fieldType,
                isStatic && staticData != 0 ? staticData + (ulong)offset : 0, fieldTypeName);
        }
        return result;
    }

    private static string? MetadataTypeName(MetadataReader metadata, EntityHandle handle)
    {
        if (handle.Kind == HandleKind.TypeDefinition)
        {
            TypeDefinition type = metadata.GetTypeDefinition((TypeDefinitionHandle)handle);
            return $"{metadata.GetString(type.Namespace)}.{metadata.GetString(type.Name)}";
        }
        if (handle.Kind == HandleKind.TypeReference)
        {
            TypeReference type = metadata.GetTypeReference((TypeReferenceHandle)handle);
            return $"{metadata.GetString(type.Namespace)}.{metadata.GetString(type.Name)}";
        }
        return null;
    }

    private static ulong FindClass(LinuxProcessMemoryReader memory, ulong image, uint token)
    {
        const ulong TypeCacheOffset = 0x4D0;
        if (!memory.TryReadInt32(image + TypeCacheOffset + 0x18, out int size) || size is <= 0 or > 1000000 ||
            !memory.TryReadPointer(image + TypeCacheOffset + 0x20, out ulong buckets) || buckets == 0 ||
            !memory.TryReadPointer(buckets + (token % (uint)size) * 8, out ulong klass)) return 0;
        var seen = new HashSet<ulong>();
        for (int index = 0; klass != 0 && index < 4096 && seen.Add(klass); index++)
        {
            if (!memory.TryReadInt32(klass + 0x50, out int actualToken)) return 0;
            if ((uint)actualToken == token) return klass;
            if (!memory.TryReadPointer(klass + 0xF8, out klass)) return 0;
        }
        return 0;
    }

    private static int ValidateRuntime(Elf64Image elf)
    {
        // These are runtime ABI accessors, independent of Terraria assembly versions.
        (string Name, int Offset, byte[] Code)[] accessors =
        [
            ("mono_assembly_get_image_internal", 0, [0x48, 0x8B, 0x47, 0x60, 0xC3]),
            ("mono_image_get_name", 0, [0x48, 0x8B, 0x47, 0x30, 0xC3]),
            ("mono_class_get_image", 0, [0x48, 0x8B, 0x47, 0x38, 0xC3]),
            ("class_key_extract", 0, [0x8B, 0x47, 0x50, 0xC3]),
            ("class_next_value", 0, [0x48, 0x8D, 0x87, 0xF8, 0, 0, 0, 0xC3]),
            ("mono_class_get_fields_internal", 0x1D, [0x4C, 0x8B, 0xAF, 0x90, 0, 0, 0]),
            ("mono_field_get_offset", 0xD, [0x8B, 0x43, 0x18]),
            ("mono_type_get_type", 0, [0x0F, 0xB6, 0x47, 10, 0xC3]),
            ("mono_vtable_get_static_field_data", 0, [0xF6, 0x47, 0x2F, 4, 0x74, 0x12, 0x48, 0x8B, 7, 0x48, 0x63, 0x40, 0x54, 0x48, 0x8B, 0x44, 0xC7, 0x48, 0xC3])
        ];
        string[] failures = accessors.Where(accessor => !elf.Matches(accessor.Name, accessor.Offset, accessor.Code))
            .Select(accessor => $"{accessor.Name}+0x{accessor.Offset:X}").ToArray();
        if (failures.Length != 0)
            throw new InvalidDataException("Native Mono accessor ABI does not match the verified read-only layout: " + string.Join(", ", failures));

        // Official dedicated-server and Steam client runtimes use different MonoDomain
        // layouts. Select only a complete, verified accessor profile; never mix offsets.
        if (elf.Matches("mono_class_get_name", 0x21, [0x48, 0x8B, 0x6D, 0x40]) &&
            elf.Matches("mono_class_get_namespace", 0x21, [0x48, 0x8B, 0x6D, 0x48]) &&
            elf.Matches("mono_class_get_parent", 0x21, [0x48, 0x8B, 0x6D, 0x28]) &&
            elf.Matches("mono_class_get_field_count", 0x60, [0x8B, 0x87, 0xF0, 0, 0, 0]) &&
            elf.Matches("mono_class_get_field_count", 0x30, [0x48, 0x8B, 0x97, 0xE0, 0, 0, 0, 0x48, 0x8B, 0x3A]) &&
            elf.Matches("mono_field_get_flags", 0x11, [0x0F, 0xB7, 0x40, 8]) &&
            elf.Matches("mono_class_create_from_typedef", 0x50, [0x48, 0x8D, 0x83, 0xD0, 4, 0, 0]) &&
            elf.Matches("mono_class_setup_runtime_info", 0x17, [0x48, 0x8B, 0x9F, 0xC8, 0, 0, 0]) &&
            elf.Matches("mono_class_setup_runtime_info", 0x27, [0x48, 0x63, 0x86, 0xBC, 0, 0, 0])) return 0xBC;

        if (elf.Matches("mono_class_get_name", 0x26, [0x4C, 0x8B, 0x63, 0x40]) &&
            elf.Matches("mono_class_get_namespace", 0x26, [0x4C, 0x8B, 0x63, 0x48]) &&
            elf.Matches("mono_class_get_parent", 0x26, [0x4C, 0x8B, 0x63, 0x28]) &&
            elf.Matches("mono_class_get_field_count", 0x15, [0x8B, 0x87, 0xF0, 0, 0, 0]) &&
            elf.Matches("mono_class_get_field_count", 0x60, [0x48, 0x8B, 0x87, 0xE0, 0, 0, 0, 0x48, 0x8B, 0x38]) &&
            elf.Matches("mono_field_get_flags", 8, [0x0F, 0xB7, 0x40, 8]) &&
            elf.Matches("mono_class_create_from_typedef", 0x5D, [0x4C, 0x8D, 0xBD, 0xD0, 4, 0, 0]) &&
            elf.Matches("mono_class_setup_runtime_info", 0x17, [0x4C, 0x8B, 0xA7, 0xC8, 0, 0, 0]) &&
            elf.Matches("mono_class_setup_runtime_info", 0x1E, [0x48, 0x63, 0x86, 0x8C, 0, 0, 0])) return 0x8C;

        throw new InvalidDataException("Native Mono accessor profile does not match a verified runtime layout.");
    }

    private static ulong ReadLoadBias(LinuxTerrariaProcessInfo process, Elf64Image elf)
    {
        if (!elf.IsPositionIndependent) return 0;
        foreach (string line in File.ReadLines($"/proc/{process.ProcessId}/maps"))
        {
            string[] fields = line.Split(' ', 6, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length == 6 && fields[2] == "00000000" && fields[5] == process.ExecutablePath &&
                ulong.TryParse(fields[0].Split('-')[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong start))
                return checked(start - elf.FirstLoadAddress);
        }
        throw new InvalidDataException("Native runtime load address is unavailable.");
    }

    private static string? ReadString(LinuxProcessMemoryReader memory, ulong address)
    {
        if (address == 0) return null;
        byte[] bytes = new byte[512];
        int length = 0;
        while (length < bytes.Length)
        {
            // Bound each read to a page, avoiding an unreadable page after a short string.
            int count = Math.Min(64, Math.Min(bytes.Length - length, 4096 - (int)((address + (ulong)length) & 4095)));
            if (!memory.TryRead(address + (ulong)length, bytes.AsSpan(length, count))) return null;
            int end = bytes.AsSpan(length, count).IndexOf((byte)0);
            if (end >= 0) return Encoding.UTF8.GetString(bytes, 0, length + end);
            length += count;
        }
        return null;
    }
}
