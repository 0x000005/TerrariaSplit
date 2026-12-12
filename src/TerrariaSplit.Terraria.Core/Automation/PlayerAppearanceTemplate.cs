using System.Globalization;
using System.Text.Json;

namespace TerrariaSplit.Terraria.Automation;

internal sealed class PlayerAppearanceTemplate
{
    public const string InvalidMessage = "Invalid player appearance code. In Settings → Automation → Player code, paste a template copied from Terraria or leave it blank to use the default character.";
    public const string FailureCode = "automation.invalid-player-template";

    private readonly Dictionary<string, int> expected = new(StringComparer.Ordinal);
    public string Code { get; }

    private PlayerAppearanceTemplate(string code) => Code = code;

    // Blank selects the default character. Like Terraria, accept surrounding clipboard text.
    public static bool TryParse(string? code, out PlayerAppearanceTemplate? template)
    {
        template = null;
        if (string.IsNullOrWhiteSpace(code)) return true;
        int begin = code.IndexOf('{'), end = code.LastIndexOf('}');
        if (begin < 0 || end <= begin) return false;
        var parsed = new PlayerAppearanceTemplate(code.Trim());
        try
        {
            using var document = JsonDocument.Parse(code.AsMemory(begin, end - begin + 1));
            foreach (var property in document.RootElement.EnumerateObject())
                if (!parsed.ReadField(property)) return false;
        }
        catch (JsonException) { return false; }
        if (parsed.expected.Count == 0) return false;
        template = parsed;
        return true;
    }

    private bool ReadField(JsonProperty property)
    {
        JsonElement value = property.Value;
        string? field = property.Name.ToLowerInvariant() switch
        {
            "version" => "version",
            "hairstyle" => "hair",
            "clothingstyle" => "skinVariant",
            "voicestyle" => "voiceVariant",
            "voicepitch" => "voicePitchOffset",
            "haircolor" => "hairColor",
            "eyecolor" => "eyeColor",
            "skincolor" => "skinColor",
            "shirtcolor" => "shirtColor",
            "undershirtcolor" => "underShirtColor",
            "pantscolor" => "pantsColor",
            "shoecolor" => "shoeColor",
            _ => null
        };
        if (field is null) return true;
        if (field == "version") return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _);
        int number;
        if (field.EndsWith("Color", StringComparison.Ordinal))
        {
            if (value.ValueKind != JsonValueKind.String) return false;
            var hex = value.GetString().AsSpan();
            if (hex.StartsWith("#")) hex = hex[1..];
            if (hex.Length is < 1 or > 6 || !int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out number))
                return false;
        }
        else if (field == "voicePitchOffset")
        {
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetSingle(out float pitch) || !float.IsFinite(pitch)) return false;
            number = BitConverter.SingleToInt32Bits(pitch);
        }
        else if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out number) || number < 0) return false;
        expected[field] = number;
        return true;
    }

    public bool Matches(IReadOnlyDictionary<string, int> actual) => expected.All(pair =>
        actual.TryGetValue(pair.Key, out int value) &&
        (pair.Key.EndsWith("Color", StringComparison.Ordinal) ? ((value & 255) << 16 | (value >> 8 & 255) << 8 | (value >> 16 & 255)) == pair.Value :
         pair.Key == "voicePitchOffset" ? Math.Abs(BitConverter.Int32BitsToSingle(value) - BitConverter.Int32BitsToSingle(pair.Value)) < 0.001f : value == pair.Value));
}
