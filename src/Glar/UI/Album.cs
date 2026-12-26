using System.Numerics;
using Vortice.Mathematics;

namespace Glar;

/// <summary>
/// The colours of the cover that is playing, for everything made of glass: with "Album colours"
/// on, the dock, every panel and the accent colour take them. A new song fades in over the last.
/// </summary>
internal static class Album
{
    private static Smooth _on = new(0, 5);
    private static Vector3[] _now = [];
    private static Vector3 _accent;
    private static float _tinted; // how much of the accent is the cover's (a grey cover has none to give)

    /// <summary>How far the glass has taken the colours, 0…1.</summary>
    public static float Amount => _now.Length == 3 ? _on.Value : 0;
    public static bool On => Amount > 0.01f;
    public static Vector3[] Colors => _now;

    /// <summary>Called once a frame. True while the colours are changing.</summary>
    public static bool Step(float dt)
    {
        var want = App.Settings.AlbumColors && App.Status.Media is { Colors.Length: 3 } m ? m.Colors : null;
        _on.Target = want is null ? 0 : 1;
        bool moving = _on.Step(dt);
        if (want is null) return moving;
        if (_now.Length != 3 || _on.Value < 0.02f)
        {
            _now = (Vector3[])want.Clone();
            (_accent, _tinted) = AccentOf(want);
            return true;
        }
        float k = 1 - MathF.Exp(-dt * 4);
        var (accent, tinted) = AccentOf(want);
        float far = Vector3.DistanceSquared(_accent, accent) + MathF.Abs(_tinted - tinted);
        for (int i = 0; i < 3; i++) far += Vector3.DistanceSquared(_now[i], want[i]);
        if (far < 0.0002f) return moving;
        for (int i = 0; i < 3; i++) _now[i] = Vector3.Lerp(_now[i], want[i], k);
        _accent = Vector3.Lerp(_accent, accent, k);
        _tinted += (tinted - _tinted) * k;
        return true;
    }

    /// <summary>The accent colour as it is now: Windows' own, or the cover's.</summary>
    public static Color4 Tint(Color4 windows)
    {
        float t = Amount * _tinted;
        return t < 0.01f ? windows : new Color4(windows.R + (_accent.X - windows.R) * t, windows.G + (_accent.Y - windows.G) * t, windows.B + (_accent.Z - windows.B) * t, 1);
    }

    /// <summary>The accent for text and thin symbols: on glass stained in the same colour they have to be a good deal lighter.</summary>
    public static Color4 Ink(Color4 accent)
    {
        float t = 0.62f * Amount;
        return new Color4(accent.R + (1 - accent.R) * t, accent.G + (1 - accent.G) * t, accent.B + (1 - accent.B) * t, 1);
    }

    /// <summary>The cover's strongest real colour, neither too bright for a white symbol on it nor too dark to stand out.</summary>
    internal static (Vector3 Color, float Amount) AccentOf(Vector3[] colors)
    {
        foreach (var c in colors)
        {
            float max = MathF.Max(c.X, MathF.Max(c.Y, c.Z)), min = MathF.Min(c.X, MathF.Min(c.Y, c.Z));
            if (max < 0.05f || (max - min) / max < 0.3f) continue;
            float l = 0.2126f * c.X + 0.7152f * c.Y + 0.0722f * c.Z;
            if (l > 0.42f) return (c * (0.42f / l), 1);
            return (l < 0.24f ? Vector3.Lerp(c, Vector3.One, (0.24f - l) / (1 - l)) : c, 1);
        }
        return (Vector3.One, 0);
    }

    /// <summary>Lights a panel's glass in the colours: one in each of two corners, one along the bottom.</summary>
    public static void Light(GlassPanel p)
    {
        var glows = p.View.Fx.Glows;
        glows.Clear();
        if (!On) return;
        var g = p.Glass;
        float r = Math.Clamp((g.W + g.H) * 0.27f, 30, 260), a = Amount;
        glows.Add((new Vector2(g.X + g.W * 0.1f, g.Y + g.H * 0.12f), r, 0.85f * a, _now[0]));
        glows.Add((new Vector2(g.Right - g.W * 0.05f, g.Y + g.H * 0.45f), r, 0.6f * a, _now[1]));
        glows.Add((new Vector2(g.X + g.W * 0.4f, g.Bottom), r, 0.7f * a, _now[2]));
    }
}
