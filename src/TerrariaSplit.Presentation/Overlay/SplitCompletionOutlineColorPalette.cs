using System.Drawing;
using static TerrariaSplit.UI.Rendering.OverlayColorMath;

namespace TerrariaSplit.UI.Rendering;

internal static class SplitCompletionOutlineColorPalette
{
    public static Color[] GetColors(string id, double seconds)
    {
        string style = SplitCompletionOutlineStyles.Normalize(id);
        float shift = (float)(seconds * GetSpeed(style));
        return style switch
        {
            SplitCompletionOutlineStyles.Rainbow => Hues(shift, 0.84f, 1f, 0f, 95f, 190f, 285f),
            SplitCompletionOutlineStyles.Aurora => AuroraColors(shift),
            SplitCompletionOutlineStyles.Gold => GoldColors(shift),
            _ => [Color.Transparent, Color.Transparent, Color.Transparent, Color.Transparent]
        };
    }

    private static double GetSpeed(string style)
    {
        return style switch
        {
            SplitCompletionOutlineStyles.Rainbow => 150.0,
            SplitCompletionOutlineStyles.Aurora => 142.5,
            SplitCompletionOutlineStyles.Gold => 165.0,
            _ => 0.0
        };
    }

    private static Color[] GoldColors(float shift)
    {
        float phase = ((shift / 360f) % 1f + 1f) % 1f;
        float[] stops = [0f, 0.12f, 0.24f, 0.38f, 0.50f, 0.62f, 0.76f, 0.88f, 1f];
        var colors = new Color[stops.Length];
        for (int i = 0; i < stops.Length; i++)
        {
            float distance = MathF.Abs(stops[i] - phase);
            distance = MathF.Min(distance, 1f - distance);
            float highlight = MathF.Pow(MathF.Max(0f, 1f - distance / 0.18f), 1.45f);
            float secondary = MathF.Pow(MathF.Max(0f, 1f - MathF.Abs(distance - 0.28f) / 0.16f), 2.0f);
            float sparkle = (MathF.Sin((shift * 4.2f + stops[i] * 720f) * MathF.PI / 180f) + 1f) * 0.5f;
            float value = Math.Clamp(0.86f + highlight * 0.14f + sparkle * 0.08f - secondary * 0.10f, 0f, 1f);
            float saturation = Math.Clamp(0.58f - highlight * 0.34f + secondary * 0.18f, 0f, 1f);
            colors[i] = FromHsv(48f, saturation, value);
        }

        return colors;
    }

    private static Color[] AuroraColors(float shift)
    {
        float phase = ((shift / 360f) % 1f + 1f) % 1f;
        Color[] palette =
        [
            FromHsv(166f, 0.64f, 0.98f),
            FromHsv(196f, 0.66f, 1.00f),
            FromHsv(226f, 0.62f, 0.98f),
            FromHsv(262f, 0.54f, 0.96f),
            FromHsv(292f, 0.42f, 0.98f)
        ];

        float[] stops = [0f, 0.25f, 0.5f, 0.75f, 1f];
        var colors = new Color[stops.Length];
        for (int i = 0; i < stops.Length; i++)
        {
            colors[i] = SampleLoop(palette, stops[i] + phase);
        }

        return colors;
    }

    private static Color SampleLoop(Color[] palette, float position)
    {
        float wrapped = ((position % 1f) + 1f) % 1f;
        float scaled = wrapped * palette.Length;
        int index = (int)MathF.Floor(scaled) % palette.Length;
        int next = (index + 1) % palette.Length;
        float amount = scaled - MathF.Floor(scaled);
        return Blend(palette[index], palette[next], amount);
    }

    private static Color[] Hues(float baseHue, float saturation, float value, params float[] offsets)
    {
        return offsets.Select(offset => FromHsv(baseHue + offset, saturation, value)).ToArray();
    }

}
