using System.Numerics;

namespace Glar;

/// <summary>Something hit something: a short ring, sparks and a puff, as strong as the blow.</summary>
internal sealed class Impact(Vector2 at, Vector2 normal, float power) : Effect
{
    public override float Length => 0.8f;
    public override string[] Shaders => ["PSRing", "PSGlow", "PSPuff"];
    private List<(Vector2, Vector2, float)>? _sparks;
    private DustCloud? _dust;

    public override void Draw(EffectRenderer r)
    {
        float s = r.Scale, t = Time, p = Math.Clamp(power, 0.12f, 1.4f);
        if (_sparks is null)
        {
            var rnd = new Random((int)(at.X * 7 + at.Y));
            var along = new Vector2(-normal.Y, normal.X);
            _sparks = new();
            for (int i = 0; i < 24 + 70 * p; i++)
                _sparks.Add((at + along * Fx.Rand(rnd, -26, 26) * s, (normal * Fx.Rand(rnd, 80, 900) + along * Fx.Rand(rnd, -900, 900)) * s * (0.5f + 0.6f * p), Fx.Rand(rnd, 0.18f, 0.55f)));
            _dust = new DustCloud(rnd, (int)(6 + 9 * p), () => at + along * Fx.Rand(rnd, -40, 40) * s, () => (normal * Fx.Rand(rnd, 10, 130) + along * Fx.Rand(rnd, -230, 230)) * s, 34 * s, 0.65f);
        }
        _dust!.Draw(r, t, t, 0.26f * p, 0.9f);
        float wave = Out(t / 0.35f), rad = (18 + 190 * p * wave) * s;
        if (wave < 1) r.Quad("PSRing", at.X - rad, at.Y - rad, at.X + rad, at.Y + rad, null, t, opacity: (1 - wave) * MathF.Min(1, p * 1.3f));
        float flash = MathF.Exp(-t * 20) * MathF.Min(1, p), g = 120 * s * (0.6f + p);
        r.Quad("PSGlow", at.X - g, at.Y - g, at.X + g, at.Y + g, null, t, opacity: flash, heat: 0.85f);
        Sparks.Draw(r, _sparks, t, t, 0.8f);
    }
}
