using System.Numerics;

namespace Glar;

/// <summary>Picks the colours an album cover is remembered by.</summary>
internal static class CoverColors
{
    /// <summary>Three colours of a picture (BGRA), the strongest first; vivid ones count for more than greys.</summary>
    public static Vector3[] Of(byte[] px)
    {
        const int Hues = 24;
        var sum = new Vector3[Hues + 1];
        var weight = new float[Hues + 1]; // the last one is for greys
        for (int i = 0; i + 3 < px.Length; i += 4)
        {
            var c = new Vector3(px[i + 2], px[i + 1], px[i]) / 255f;
            float max = MathF.Max(c.X, MathF.Max(c.Y, c.Z)), min = MathF.Min(c.X, MathF.Min(c.Y, c.Z)), d = max - min;
            if (max < 0.08f) continue;
            float sat = d / max;
            int bin = sat < 0.18f ? Hues : (int)(Hue(c, max, d) / 360f * Hues) % Hues;
            float w = bin == Hues ? 0.04f * max : sat * (0.3f + 0.7f * max);
            sum[bin] += c * w;
            weight[bin] += w;
        }
        // Neighbouring hues are one colour to the eye.
        var found = new List<(Vector3 Color, float Weight, int Bin)>();
        for (int b = 0; b <= Hues; b++)
        {
            if (weight[b] <= 0) continue;
            found.Add((sum[b] / weight[b], weight[b], b));
        }
        found.Sort((a, b) => b.Weight.CompareTo(a.Weight));
        var picked = new List<(Vector3 Color, int Bin)>();
        float least = found.Count > 0 ? found[0].Weight * 0.06f : 0;
        foreach (var f in found)
        {
            if (picked.Count == 3 || f.Weight < least) break;
            if (f.Bin < Hues && picked.Any(p => p.Bin < Hues && Math.Min((p.Bin - f.Bin + Hues) % Hues, (f.Bin - p.Bin + Hues) % Hues) < 3)) continue;
            picked.Add((Lift(f.Color), f.Bin));
        }
        if (picked.Count == 0) return [];
        var list = picked.Select(p => p.Color).ToList();
        // A cover in one colour: shades of it.
        while (list.Count < 3) list.Add(Vector3.Lerp(list[0], list.Count == 1 ? Vector3.One : new Vector3(0.1f, 0.12f, 0.3f), 0.35f));
        return list.ToArray();
    }

    /// <summary>Bright enough to glow in glass, in the same hue.</summary>
    private static Vector3 Lift(Vector3 c)
    {
        float max = MathF.Max(c.X, MathF.Max(c.Y, c.Z));
        return max < 0.85f && max > 0.01f ? c * (0.85f / max) : c;
    }

    private static float Hue(Vector3 c, float max, float d)
    {
        float h = max == c.X ? (c.Y - c.Z) / d : max == c.Y ? 2 + (c.Z - c.X) / d : 4 + (c.X - c.Y) / d;
        h *= 60;
        return h < 0 ? h + 360 : h;
    }
}
