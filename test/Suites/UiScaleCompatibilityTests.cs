using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using TerrariaSplit.Compatibility;
using TerrariaSplit.Terraria.Memory;

namespace TerrariaSplit.Tests;

internal static class UiScaleCompatibilityTests
{
    public static IEnumerable<TestCase> All()
    {
        yield return TestCase.Sync("UI scale routes 145 and 146 families to one implementation and excludes 144", TestSuite.Core, SharedRouting);
        yield return TestCase.Sync("UI scale semantic IL survives metadata token and local slot changes", TestSuite.Core, TokenChanges);
        yield return TestCase.Sync("UI scale semantic IL validates all sites before patching and repairs partial application", TestSuite.Core, Validation);
        yield return TestCase.Sync("UI scale semantic IL maps loaded images and file images consistently", TestSuite.Core, ImageMapping);
        yield return TestCase.Sync("native UI scale shared IL validates the selected executable without modifying it", TestSuite.Native, NativeCompatible);
    }

    private static TerrariaUiScalePatchPlan Plan(byte[] bytes, bool loaded = false) =>
        TerrariaUiScalePatch.CreatePlan(bytes, IntPtr.Zero, loaded);

    private static void SharedRouting()
    {
        foreach (string version in new[] { "1.4.5.7", "1.4.5.8", "1.4.6.1", "1.4.6.2", "1.4.6.99" })
        {
            TerrariaFeatureMatch match = TerrariaFeatureCatalog.Resolve(TerrariaFeature.UiScale, version);
            Check.True(match.CanAttempt);
            Check.Equal(TerrariaImplementation.UiScaleIl, match.Implementation);
            AssertPatch(Fixture(version: version));
        }
        foreach (string version in new[] { "1.4.4.9", "1.4.3.6", "unknown" })
            Check.False(TerrariaFeatureCatalog.Resolve(TerrariaFeature.UiScale, version).CanAttempt);
    }

    private static void TokenChanges()
    {
        foreach (string version in new[] { "1.4.5.8", "1.4.6.1", "1.4.6.2" })
        foreach (int padding in new[] { 0, 7, 40 })
        foreach (int slot in new[] { 0, 44, 280 })
        {
            byte[] image = Fixture(padding: padding, slot: slot, version: version);
            AssertPatch(image);
            TerrariaUiScalePatchPlan plan = TerrariaUiScalePatch.CreatePlan(image, new IntPtr(0x10000000));
            if (!plan.CanApply) throw new InvalidOperationException(plan.Message);
            foreach (PatchWrite write in plan.Writes) Check.True(write.Address.ToInt64() >= 0x10000000);
        }
    }

    private static void Validation()
    {
        foreach (byte[] image in new[]
        {
            Fixture(duplicate: true), Fixture(omitGamepad: true), Fixture(wrongField: true),
            Fixture(wrongSignature: true), Fixture(wrongLocal: true), Fixture(wrongRange: true),
            Array.Empty<byte>(), new byte[1024], Fixture()[..200]
        })
        {
            TerrariaUiScalePatchPlan plan = Plan(image);
            Check.False(plan.CanApply);
            Check.Equal(0, plan.Writes.Count);
        }
        byte[] original = Fixture();
        TerrariaUiScalePatchPlan pending = Plan(original);
        if (!pending.CanApply) throw new InvalidOperationException(pending.Message);
        PatchWrite first = pending.Writes[0];
        first.Bytes.CopyTo(original, first.Address.ToInt32());
        Check.Equal(2, Plan(original).Writes.Count);
        AssertPatch(original, expectedWrites: 2);
    }

    private static void ImageMapping()
    {
        byte[] image = Fixture(padding: 40, slot: 280);
        byte[] mapped = MapImage(image);
        AssertPatch(mapped, loaded: true);
        byte[] patchedFile = TerrariaUiScalePatch.ApplyToBufferForTest(image);
        byte[] patchedMemory = TerrariaUiScalePatch.ApplyToBufferForTest(mapped, isLoadedImage: true);
        Check.True(MapImage(patchedFile).SequenceEqual(patchedMemory));
    }

    private static void NativeCompatible()
    {
        string path = Environment.GetEnvironmentVariable("TERRARIA_SPLIT_TEST_TERRARIA_EXE") ??
            @"C:\Program Files (x86)\Steam\steamapps\common\Terraria\Terraria.exe";
        byte[] image = File.ReadAllBytes(path);
        using var pe = new PEReader(new MemoryStream(image));
        MetadataReader reader = pe.GetMetadataReader();
        Version version = reader.GetAssemblyDefinition().Version;
        TerrariaFeatureMatch capability = TerrariaFeatureCatalog.Resolve(TerrariaFeature.UiScale, version.ToString());
        Check.True(capability.CanAttempt);
        Check.Equal(TerrariaImplementation.UiScaleIl, capability.Implementation);
        AssertPatch(image);
        AssertPatch(MapImage(image), loaded: true);
        Check.True(File.ReadAllBytes(path).SequenceEqual(image));
        Console.WriteLine($"UI scale verified: version={version}, mvid={reader.GetGuid(reader.GetModuleDefinition().Mvid)}, sites=3, raw/mapped images and idempotence passed.");
        foreach (PatchWrite write in Plan(image).Writes)
            Console.WriteLine($"UI scale file offset=0x{write.Address.ToInt64():X}, original={BitConverter.ToSingle(write.OriginalBytes):R}, patched={BitConverter.ToSingle(write.Bytes):R}");
    }

    private static void AssertPatch(byte[] image, bool loaded = false, int expectedWrites = 3)
    {
        byte[] original = (byte[])image.Clone();
        TerrariaUiScalePatchPlan plan = Plan(image, loaded);
        if (!plan.CanApply) throw new InvalidOperationException(plan.Message);
        Check.False(plan.AlreadyApplied);
        Check.Equal(expectedWrites, plan.Writes.Count);
        foreach (PatchWrite write in plan.Writes)
        {
            Check.Equal(4, write.Bytes.Length);
            float before = BitConverter.ToSingle(write.OriginalBytes);
            float after = BitConverter.ToSingle(write.Bytes);
            Check.True((before == 1.5f && after == 2.5f) || (before == 2f && after == 3f));
            write.Bytes.CopyTo(original, write.Address.ToInt32());
        }
        byte[] patched = TerrariaUiScalePatch.ApplyToBufferForTest(image, loaded);
        Check.True(patched.SequenceEqual(original));
        TerrariaUiScalePatchPlan again = Plan(patched, loaded);
        if (!again.CanApply) throw new InvalidOperationException(again.Message);
        Check.True(again.AlreadyApplied);
        Check.Equal(0, again.Writes.Count);
        Check.True(TerrariaUiScalePatch.ApplyToBufferForTest(patched, loaded).SequenceEqual(patched));
    }

    private static byte[] MapImage(byte[] file)
    {
        using var pe = new PEReader(new MemoryStream(file));
        PEHeader header = pe.PEHeaders.PEHeader!;
        byte[] image = new byte[header.SizeOfImage];
        Array.Copy(file, image, header.SizeOfHeaders);
        foreach (SectionHeader section in pe.PEHeaders.SectionHeaders)
            Array.Copy(file, section.PointerToRawData, image, section.VirtualAddress, section.SizeOfRawData);
        return image;
    }

    // The 1458 and 1461 source share these operations; vary version, tokens and local slots independently.
    private static byte[] Fixture(int padding = 0, int slot = 44, bool duplicate = false, bool omitGamepad = false,
        bool wrongField = false, bool wrongSignature = false, bool wrongLocal = false, bool wrongRange = false, string version = "1.4.6.1")
    {
        var assembly = new PersistedAssemblyBuilder(new AssemblyName("Terraria") { Version = new Version(version) }, typeof(object).Assembly);
        ModuleBuilder module = assembly.DefineDynamicModule("Terraria");
        const TypeAttributes typeFlags = TypeAttributes.Public;
        const MethodAttributes staticMethod = MethodAttributes.Public | MethodAttributes.Static;
        for (int i = 0; i < padding; i++)
        {
            TypeBuilder dummy = module.DefineType("Padding" + i, typeFlags);
            dummy.DefineField("Field", typeof(float), FieldAttributes.Public | FieldAttributes.Static);
            dummy.DefineMethod("Method", staticMethod, typeof(void), Type.EmptyTypes).GetILGenerator().Emit(OpCodes.Ret);
            dummy.CreateType();
        }
        TypeBuilder main = module.DefineType("Terraria.Main", typeFlags);
        FieldBuilder slider = main.DefineField(wrongField ? "OtherSlider" : "temporaryGUIScaleSlider", typeof(float), FieldAttributes.Public | FieldAttributes.Static);
        MethodBuilder wanted = main.DefineMethod("get_UIScaleWanted", staticMethod, typeof(float), Type.EmptyTypes);
        EmitZero(wanted);
        MethodBuilder setter = main.DefineMethod("set_UIScale", staticMethod, typeof(void), [typeof(float)]);
        setter.GetILGenerator().Emit(OpCodes.Ret);
        TypeBuilder batch = module.DefineType("Microsoft.Xna.Framework.Graphics.SpriteBatch", typeFlags);
        TypeBuilder utils = module.DefineType("Terraria.Utils", typeFlags);
        TypeBuilder color = utils.DefineNestedType("ColorLerpMethod", TypeAttributes.NestedPublic);
        TypeBuilder math = module.DefineType("Microsoft.Xna.Framework.MathHelper", typeFlags);
        MethodBuilder clamp = math.DefineMethod("Clamp", staticMethod, typeof(float), [typeof(float), typeof(float), typeof(float)]);
        EmitZero(clamp);
        TypeBuilder profile = module.DefineType("Terraria.GameInput.PlayerInputProfile", typeFlags);
        FieldBuilder deadzone = profile.DefineField("InterfaceDeadzoneX", typeof(float), FieldAttributes.Public);
        TypeBuilder input = module.DefineType("Terraria.GameInput.PlayerInput", typeFlags);
        MethodBuilder current = input.DefineMethod("get_CurrentProfile", staticMethod, profile, Type.EmptyTypes);
        current.GetILGenerator().Emit(OpCodes.Ldnull);
        current.GetILGenerator().Emit(OpCodes.Ret);
        TypeBuilder options = module.DefineType("Terraria.IngameOptions", typeFlags);
        MethodBuilder bar = options.DefineMethod("DrawValueBar", staticMethod, typeof(float),
            [batch, typeof(float), typeof(float), wrongSignature ? typeof(float) : typeof(int), color]);
        EmitZero(bar);
        MethodBuilder draw = options.DefineMethod("Draw", staticMethod, typeof(void), [main, batch]);
        ILGenerator il = draw.GetILGenerator();
        for (int i = 0; i <= slot + 1; i++) il.DeclareLocal(typeof(float));
        EmitMouse();
        if (duplicate) EmitMouse();
        il.Emit(OpCodes.Ret);

        TypeBuilder links = module.DefineType("Terraria.Initializers.UILinksInitializer", typeFlags);
        MethodBuilder horizontal = links.DefineMethod("HandleSliderHorizontalInput", staticMethod, typeof(float),
            [typeof(float), typeof(float), typeof(float), typeof(float), typeof(float)]);
        EmitZero(horizontal);
        MethodBuilder specials = links.DefineMethod("HandleOptionsSpecials", staticMethod, typeof(void), Type.EmptyTypes);
        ILGenerator controller = specials.GetILGenerator();
        if (!omitGamepad)
        {
            controller.Emit(OpCodes.Call, wanted);
            controller.Emit(OpCodes.Ldc_R4, 0.5f);
            controller.Emit(OpCodes.Ldc_R4, 2f);
            controller.Emit(OpCodes.Call, current);
            controller.Emit(OpCodes.Ldfld, deadzone);
            controller.Emit(OpCodes.Ldc_R4, 0.35f);
            controller.Emit(OpCodes.Call, horizontal);
            controller.Emit(OpCodes.Call, setter);
        }
        controller.Emit(OpCodes.Ret);
        foreach (TypeBuilder type in new[] { main, batch, color, utils, math, profile, input, options, links }) type.CreateType();
        using var stream = new MemoryStream();
        assembly.Save(stream);
        return stream.ToArray();

        void EmitMouse()
        {
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Ldc_R4, 1f);
            il.Emit(OpCodes.Ldsfld, slider);
            il.Emit(OpCodes.Ldc_R4, 0.5f);
            il.Emit(OpCodes.Sub);
            il.Emit(OpCodes.Ldc_R4, wrongRange ? 1.6f : 1.5f);
            il.Emit(OpCodes.Div);
            il.Emit(OpCodes.Ldc_R4, 0f);
            il.Emit(OpCodes.Ldc_R4, 1f);
            il.Emit(OpCodes.Call, clamp);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Call, bar);
            EmitLocal(store: true, slot);
            EmitLocal(store: false, wrongLocal ? slot + 1 : slot);
            il.Emit(OpCodes.Ldc_R4, 1.5f);
            il.Emit(OpCodes.Mul);
            il.Emit(OpCodes.Ldc_R4, 0.5f);
            il.Emit(OpCodes.Add);
            il.Emit(OpCodes.Stsfld, slider);
        }

        void EmitLocal(bool store, int index)
        {
            if (index == 0) il.Emit(store ? OpCodes.Stloc_0 : OpCodes.Ldloc_0);
            else if (index < 256) il.Emit(store ? OpCodes.Stloc_S : OpCodes.Ldloc_S, (byte)index);
            else il.Emit(store ? OpCodes.Stloc : OpCodes.Ldloc, (short)index);
        }
    }

    private static void EmitZero(MethodBuilder method)
    {
        method.GetILGenerator().Emit(OpCodes.Ldc_R4, 0f);
        method.GetILGenerator().Emit(OpCodes.Ret);
    }
}
