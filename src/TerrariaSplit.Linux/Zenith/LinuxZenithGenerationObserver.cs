using System.Drawing;
using System.Reflection.Metadata;
using System.Text;
using TerrariaSplit.Linux.Observation;

namespace TerrariaSplit.Linux.Zenith;

internal readonly record struct LinuxZenithGenerationSnapshot(bool IsGameMenu, bool IsGenerating, Size Screen, string? CurrentPassName);

/// <summary>Reads only the bound native client's verified Mono generation fields.</summary>
internal sealed class LinuxZenithGenerationObserver(LinuxTerrariaProcessInfo process)
{
    private const string GeneratorType = "Terraria.WorldBuilding.WorldGenerator";
    private const string ControllerType = ".Controller";
    private static readonly string[] Types =
    [
        "Terraria.WorldGen", "Terraria.GameInput.PlayerInput", GeneratorType,
        ControllerType, "Terraria.WorldBuilding.GenPass"
    ];
    private readonly LinuxProcessMemoryReader memory = new(process);
    private MonoRuntimeLayout? layout;

    public LinuxZenithGenerationSnapshot Read()
    {
        if (!LinuxTerrariaProcessDiscovery.IsCurrent(process)) throw new InvalidOperationException("The bound native Terraria process ended or changed identity.");
        using IDisposable batch = memory.BeginReadBatch();
        layout = layout?.Latest(memory) ?? MonoRuntimeLayout.Resolve(process, memory, Types);
        try
        {
            bool gameMenu = StaticBool("Terraria.Main", "gameMenu");
            bool generating = StaticBool("Terraria.WorldGen", "generatingWorld");
            if (!gameMenu || !generating)
            {
                RequireCurrentProcess();
                return new(gameMenu, generating, default, null);
            }

            var screen = new Size(StaticInt("Terraria.GameInput.PlayerInput", "_originalScreenWidth"),
                StaticInt("Terraria.GameInput.PlayerInput", "_originalScreenHeight"));
            if (screen.Width <= 0 || screen.Height <= 0) throw new InvalidDataException("The live game viewport is unavailable during Zenith star catch.");
            ulong controller = StaticPointer(GeneratorType, "CurrentController", ControllerType);
            // generatingWorld is set before the pass controller is constructed.
            // This is a valid loading state, not a broken Mono field layout.
            if (controller == 0)
            {
                RequireCurrentProcess();
                return new(gameMenu, generating, screen, null);
            }
            if (!layout.IsObject(memory, controller, ControllerType)) throw new InvalidDataException("The live world generation controller identity is unavailable.");
            ulong generator = ObjectPointer(controller, ControllerType, "_generator", GeneratorType);
            if (generator == 0 || !layout.IsObject(memory, generator, GeneratorType))
                throw new InvalidDataException("The live world generator identity is unavailable.");
            ulong pass = ObjectPointer(generator, GeneratorType, "_currentPass", "Terraria.WorldBuilding.GenPass");
            if (pass == 0 || layout.ObjectType(memory, pass) is null)
                throw new InvalidDataException("The current world generation pass identity is unavailable.");
            string passName = ReadString(ObjectPointer(pass, "Terraria.WorldBuilding.GenPass", "Name", null, SignatureTypeCode.String));
            if (string.IsNullOrWhiteSpace(passName)) throw new InvalidDataException("The current world generation pass name is empty.");

            // A changing generation chain is retried; its partial values never authorize input.
            if (!StaticBool("Terraria.Main", "gameMenu") || !StaticBool("Terraria.WorldGen", "generatingWorld") ||
                StaticPointer(GeneratorType, "CurrentController", ControllerType) != controller ||
                ObjectPointer(controller, ControllerType, "_generator", GeneratorType) != generator ||
                ObjectPointer(generator, GeneratorType, "_currentPass", "Terraria.WorldBuilding.GenPass") != pass ||
                screen.Width != StaticInt("Terraria.GameInput.PlayerInput", "_originalScreenWidth") ||
                screen.Height != StaticInt("Terraria.GameInput.PlayerInput", "_originalScreenHeight"))
                throw new InvalidDataException("The live generation state changed during observation.");
            RequireCurrentProcess();
            return new(true, true, screen, passName);
        }
        catch (InvalidDataException)
        {
            // Types initialized after the first generation frame must be resolved again.
            layout = null;
            throw;
        }
    }

    private void RequireCurrentProcess()
    {
        if (!LinuxTerrariaProcessDiscovery.IsCurrent(process)) throw new InvalidOperationException("The bound native Terraria process ended during generation observation.");
    }

    private ulong StaticAddress(string type, string name, SignatureTypeCode expectedType, string? expectedName = null)
    {
        MonoRuntimeField? field = layout!.Field(type, name);
        if (field is not { IsStatic: true, StaticAddress: > 0 } || field.Type != expectedType ||
            expectedName is not null && field.TypeName != expectedName)
            throw new InvalidDataException($"The verified generation field is unavailable or incompatible: {type}.{name}.");
        return field.StaticAddress;
    }

    private bool StaticBool(string type, string name) => memory.ReadBoolean(StaticAddress(type, name, SignatureTypeCode.Boolean)) ??
        throw new InvalidDataException("A live generation boolean is unreadable.");

    private int StaticInt(string type, string name) => memory.TryReadInt32(StaticAddress(type, name, SignatureTypeCode.Int32), out int value) ? value :
        throw new InvalidDataException("A live generation integer is unreadable.");

    private ulong StaticPointer(string type, string name, string expectedName) => PointerAt(StaticAddress(type, name, SignatureTypeCode.TypeHandle, expectedName));

    private ulong ObjectPointer(ulong instance, string type, string name, string? expectedName,
        SignatureTypeCode expectedType = SignatureTypeCode.TypeHandle)
    {
        MonoRuntimeField? field = layout!.Field(type, name);
        if (instance == 0 || field is not { IsStatic: false, Offset: >= 16 } || field.Type != expectedType ||
            expectedName is not null && field.TypeName != expectedName)
            throw new InvalidDataException($"The verified generation object field is unavailable or incompatible: {type}.{name}.");
        return PointerAt(instance + (ulong)field.Offset);
    }

    private ulong PointerAt(ulong address) => memory.TryReadPointer(address, out ulong pointer) ? pointer :
        throw new InvalidDataException("A live generation pointer is unreadable.");

    private string ReadString(ulong address)
    {
        if (address == 0 || !memory.TryReadInt32(address + 16, out int length) || length is <= 0 or > 256)
            throw new InvalidDataException("The live generation pass string is unavailable or exceeds its read bound.");
        byte[] bytes = new byte[length * 2];
        if (!memory.TryRead(address + 20, bytes) || !memory.TryReadInt32(address + 16, out int after) || after != length)
            throw new InvalidDataException("The live generation pass string changed while reading.");
        return Encoding.Unicode.GetString(bytes);
    }
}
