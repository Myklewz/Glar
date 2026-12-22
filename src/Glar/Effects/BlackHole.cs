using System.Numerics;

namespace Glar;

/// <summary>
/// The Recycle Bin becomes a black hole: it opens, bends the desktop around it, draws the
/// file in (stretched thin, as such things go) and closes with a last blink of light.
/// </summary>
internal sealed class BlackHole(Vector2 middle, IReadOnlyList<(EffectPicture Picture, RectF From)> files) : Effect
{
    public override float Length => 1.75f;
    public override string[] Shaders => ["PSHole", "PSSprite", "PSGlow"];

    public override void Draw(EffectRenderer r)
    {
        float s = r.Scale, t = Time;
        float open = Out(t / 0.32f), shut = Step(1.30f, 1.60f, t);
        float feed = MathF.Exp(-MathF.Pow((t - 1.02f) * 7, 2)); // it swells as it swallows
        float radius = (44 * open + 13 * feed) * (1 - shut) * s;
        float reach = 480 * s * open * (1 - 0.6f * shut);
        float strength = open * (1 - shut * shut);
        if (radius > 0.3f)
            r.Quad("PSHole", middle.X - reach, middle.Y - reach, middle.X + reach, middle.Y + reach, null, t,
                new Vector4(middle, radius, reach), new Vector4(strength, 0, 0, 0));
        for (int i = 0; i < files.Count; i++) DrawFile(r, files[i].Picture, files[i].From, t - 0.05f * i, radius);
        // The last blink.
        float blink = MathF.Exp(-MathF.Pow((t - 1.62f) * 22, 2));
        if (blink > 0.01f)
        {
            float b = 90 * s * blink;
            r.Quad("PSGlow", middle.X - b * 2.6f, middle.Y - b * 0.16f, middle.X + b * 2.6f, middle.Y + b * 0.16f, null, t, heat: 0.95f, opacity: blink, shade: 1.4f);
            r.Quad("PSGlow", middle.X - b, middle.Y - b, middle.X + b, middle.Y + b, null, t, heat: 0.9f, opacity: blink, shade: 1.2f);
        }
    }

    /// <summary>
    /// Each part of the picture falls on its own: the nearer it is, the sooner and faster. So it
    /// stretches into a ribbon that winds once around the hole on its way in.
    /// </summary>
    private void DrawFile(EffectRenderer r, EffectPicture pic, RectF from, float t, float radius)
    {
        const int N = 14, M = 22;
        var c = new Vector2(from.CenterX, from.CenterY);
        float far = (c - middle).Length() + from.W;
        var p = new Vector2[N + 1, M + 1];
        var gone = new float[N + 1, M + 1];
        for (int x = 0; x <= N; x++)
            for (int y = 0; y <= M; y++)
            {
                var at = new Vector2(from.X + from.W * x / N, from.Y + from.H * y / M);
                // A little life before it is caught.
                at = c + (at - c) * (1 + 0.05f * MathF.Sin(t * 26) * Step(0.1f, 0.35f, t) * (1 - Step(0.35f, 0.5f, t)));
                var d = at - middle;
                float dist = d.Length();
                float start = 0.26f + 0.30f * dist / far, k = Math.Clamp((t - start) / 0.62f, 0, 1);
                float fall = k * k * (0.35f + 0.65f * k);
                float nr = dist * (1 - fall) + radius * 0.15f * fall;
                float ang = MathF.Atan2(d.Y, d.X) + fall * fall * 5.0f;
                p[x, y] = middle + new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * nr;
                gone[x, y] = Math.Clamp((nr - radius * 0.75f) / (radius * 0.55f + 1), 0, 1);
            }
        var v = new List<EffectVertex>(N * M * 6);
        EffectVertex V(int x, int y)
        {
            float heat = 0.55f * MathF.Pow(1 - gone[x, y], 2) * (gone[x, y] > 0.01f ? 1 : 0);
            return new EffectVertex { Pos = r.Clip(p[x, y].X, p[x, y].Y), Uv = new((float)x / N, (float)y / M), A = new(9, gone[x, y], 0, 0), N = new(0, 0, 1, 1), E = new(0, 0, 0, heat) };
        }
        for (int x = 0; x < N; x++)
            for (int y = 0; y < M; y++)
            {
                if (gone[x, y] + gone[x + 1, y] + gone[x, y + 1] + gone[x + 1, y + 1] < 0.01f) continue;
                v.Add(V(x, y)); v.Add(V(x + 1, y)); v.Add(V(x + 1, y + 1));
                v.Add(V(x, y)); v.Add(V(x + 1, y + 1)); v.Add(V(x, y + 1));
            }
        r.Draw("PSSprite", System.Runtime.InteropServices.CollectionsMarshal.AsSpan(v), pic, t);
    }

    public override void Dispose() { foreach (var f in files) f.Picture.Dispose(); }
}

/// <summary>Shutting down: a hole opens in the middle of the screen and takes everything, the wallpaper last.</summary>
internal sealed class Drain : Effect
{
    /// <summary>Stay dark afterwards: the PC is about to switch off.</summary>
    public bool Hold;
    public override float Length => Hold ? 14 : 3.5f;
    public override string[] Shaders => ["PSDrain"];

    public override void Draw(EffectRenderer r)
    {
        float s = r.Scale, t = Time;
        var middle = new Vector2(r.Width / 2f, r.Height * 0.47f);
        float corner = new Vector2(r.Width, r.Height).Length() * 0.56f;
        float open = Step(0, 0.7f, t), pull = Math.Clamp((t - 0.35f) / 2.35f, 0, 1);
        float gone = corner * corner * MathF.Pow(pull, 2.6f) * 1.05f;
        float shut = Step(2.72f, 3.0f, t);
        float radius = (16 * open + 64 * Ease(pull)) * s * (1 - shut);
        float flash = MathF.Exp(-MathF.Pow((t - 3.02f) * 13, 2));
        r.Quad("PSDrain", 0, 0, r.Width, r.Height, null, t,
            new Vector4(middle, MathF.Max(radius, 0.5f), gone), new Vector4(open * (1 - shut), flash, 0.5f * open + 2.4f * pull * pull, 0));
    }
}

/// <summary>Locking: two slabs of armoured glass slam shut, bolts turn, and only then the PC locks.</summary>
internal sealed class Lockdown : Effect
{
    /// <summary>When they meet; Windows locks a moment later.</summary>
    public const float Slam = 0.40f;
    public override float Length => 2.4f;
    public override string[] Shaders => ["PSSlabs", "PSGlow"];
    private readonly Random _rnd = new(3);
    private List<(Vector2 P, Vector2 V, float Life)>? _sparks;

    public override void Draw(EffectRenderer r)
    {
        float s = r.Scale, t = Time;
        // Heavy: they gather speed, hit, spring back a hair and settle.
        float k = Math.Clamp(t / Slam, 0, 1), after = t - Slam;
        float gap = after < 0 ? (1 - k * k * k) * r.Width : 9 * s * MathF.Abs(MathF.Sin(after * 26)) * MathF.Exp(-after * 13);
        float blow = after < 0 ? 0 : MathF.Exp(-after * 7);
        float run = after < 0 ? 0 : Out(after / 0.35f);
        float bolts = Step(0.60f, 1.35f, t);
        r.Quad("PSSlabs", 0, 0, r.Width, r.Height, null, t, new Vector4(gap, blow, run, bolts));
        if (after < 0) return;
        if (_sparks is null)
        {
            _sparks = new();
            for (int i = 0; i < 150; i++)
                _sparks.Add((new Vector2(r.Width / 2f, (float)_rnd.NextDouble() * r.Height),
                    new Vector2((float)(_rnd.NextDouble() - 0.5) * 1500, (float)(_rnd.NextDouble() - 0.6) * 520) * s, 0.25f + 0.55f * (float)_rnd.NextDouble()));
        }
        Sparks.Draw(r, _sparks, after, t);
    }
}

/// <summary>Showers of sparks: thrown, pulled down, cooling as they go.</summary>
internal static class Sparks
{
    public static void Draw(EffectRenderer r, List<(Vector2 P, Vector2 V, float Life)> sparks, float t, float clock, float size = 1)
    {
        var v = new List<EffectVertex>(sparks.Count * 6);
        float s = r.Scale;
        foreach (var (p0, v0, life) in sparks)
        {
            if (t < 0 || t > life) continue;
            float k = t / life, slow = (1 - MathF.Exp(-2.4f * t)) / 2.4f;
            var p = p0 + v0 * slow + new Vector2(0, 700 * s * t * t);
            var vel = v0 * MathF.Exp(-2.4f * t) + new Vector2(0, 1400 * s * t);
            var along = vel.LengthSquared() > 1 ? Vector2.Normalize(vel) : Vector2.UnitX;
            var across = new Vector2(-along.Y, along.X) * 2.1f * s * size;
            along *= (3 + vel.Length() * 0.011f / s) * s * size;
            float heat = 0.95f - 0.6f * k, a = 1 - k * k;
            EffectVertex V(Vector2 q, float u, float w) => new() { Pos = r.Clip(q.X, q.Y), Uv = new(u, w), A = new(9, a, 0, 0), N = new(0, 0, 1, 1.5f), E = new(0, 0, 0, heat) };
            var a1 = V(p - along - across, 0, 0); var b1 = V(p + along - across, 1, 0); var c1 = V(p + along + across, 1, 1); var d1 = V(p - along + across, 0, 1);
            v.Add(a1); v.Add(b1); v.Add(c1); v.Add(a1); v.Add(c1); v.Add(d1);
        }
        r.Draw("PSGlow", System.Runtime.InteropServices.CollectionsMarshal.AsSpan(v), null, clock);
    }
}
