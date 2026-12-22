using System.Numerics;

namespace Glar;

/// <summary>
/// A window breaks where you clicked: cracks run out from that point, then it bursts into
/// panes of glass that fall, bounce off the dock and fade. The whole flight is worked out
/// up front, so it can also be played backwards (<see cref="Rebuild"/>) to undo it.
/// </summary>
internal sealed class ShatterFlight
{
    public const float Frame = 1 / 60f, Crack = 0.13f, Total = 1.9f;
    public required List<Shard> Shards;
    public required ShardState[][] Frames;
    public required Vector2 Size, Vanishing;

    /// <param name="at">Top left of the window, overlay px.</param>
    /// <param name="hit">Where it was hit, from the window's top left.</param>
    /// <param name="floor">The dock's glass, overlay px: pieces bounce on it.</param>
    public static ShatterFlight Make(Vector2 at, Vector2 size, Vector2 hit, RectF floor, float screenBottom, float scale, int seed, float force = 1)
    {
        var rnd = new Random(seed);
        float R(float a, float b) => a + (b - a) * (float)rnd.NextDouble();
        hit = Vector2.Clamp(hit, new Vector2(4), size - new Vector2(4));
        var shards = Glar.Shards.Break(size.X, size.Y, hit, scale, rnd);
        int n = shards.Count, frames = (int)(Total / Frame) + 1;
        float far = shards.Max(s => (s.Center - hit).Length()) + 1;

        var pos = new Vector3[n];
        var vel = new Vector3[n];
        var axis = new Vector3[n];
        var spin = new float[n];
        var turn = new Quaternion[n];
        var free = new float[n];
        var life = new float[n];
        var bounces = new int[n];
        for (int i = 0; i < n; i++)
        {
            var d = shards[i].Center - hit;
            float dist = d.Length() / far;
            var dir = d.LengthSquared() > 1 ? Vector2.Normalize(d) : new Vector2(R(-1, 1), R(-1, 1));
            float light = Math.Clamp(60 * scale / MathF.Max(shards[i].Size, 1), 0.35f, 1.6f); // small pieces fly further
            float push = (260 + 760 * MathF.Pow(1 - dist, 2)) * R(0.65f, 1.35f) * light * scale * force;
            pos[i] = new Vector3(at + shards[i].Center, 0);
            vel[i] = new Vector3(dir.X * push, dir.Y * push * 0.75f - R(40, 260) * scale, R(-120, 620) * (1.15f - dist) * scale * force);
            axis[i] = Vector3.Normalize(new Vector3(-dir.Y + R(-0.6f, 0.6f), dir.X + R(-0.6f, 0.6f), R(-0.5f, 0.5f)));
            spin[i] = R(1.2f, 5.5f) * MathF.Sqrt(light) * (rnd.Next(2) == 0 ? 1 : -1);
            turn[i] = Quaternion.Identity;
            free[i] = Crack + dist * 0.10f + R(0, 0.02f); // the break travels outwards
            life[i] = R(0.95f, 1.55f);
        }

        var all = new ShardState[frames][];
        float gravity = 2500 * scale;
        for (int f = 0; f < frames; f++)
        {
            float t = f * Frame;
            const int Sub = 2;
            for (int k = 0; k < Sub; k++)
            {
                float dt = Frame / Sub, now = t + k * dt;
                for (int i = 0; i < n; i++)
                {
                    if (now < free[i]) continue;
                    vel[i].Y += gravity * dt;
                    vel[i].X *= 1 - 0.5f * dt;
                    vel[i].Z *= 1 - 0.8f * dt;
                    var before = pos[i];
                    pos[i] += vel[i] * dt;
                    turn[i] = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(axis[i], spin[i] * dt) * turn[i]);
                    if (bounces[i] >= 3 || vel[i].Y <= 0) continue;
                    float half = shards[i].Size * 0.4f;
                    bool onDock = pos[i].X > floor.X && pos[i].X < floor.Right && before.Y + half <= floor.Y + 2 && pos[i].Y + half > floor.Y;
                    bool onScreen = pos[i].Y + half > screenBottom;
                    if (!onDock && !onScreen) continue;
                    pos[i].Y = (onDock ? floor.Y : screenBottom) - half;
                    vel[i].Y *= -R(0.22f, 0.44f);
                    vel[i].X = vel[i].X * 0.7f + R(-160, 160) * scale;
                    spin[i] *= -R(0.5f, 1.1f);
                    bounces[i]++;
                }
            }
            var row = all[f] = new ShardState[n];
            for (int i = 0; i < n; i++)
            {
                float dist = (shards[i].Center - hit).Length() / far;
                // The crack front reaches it, then it comes loose.
                float cracked = Math.Clamp((t - dist * Crack * 0.75f) / 0.035f, 0, 1);
                float since = t - free[i];
                float drain = Math.Clamp(since / 0.55f, 0, 1);
                float fade = 1 - Math.Clamp((t - life[i]) / 0.35f, 0, 1);
                var p = pos[i];
                if (since < 0 && cracked > 0) p += new Vector3(R(-0.5f, 0.5f) * scale, R(-0.5f, 0.5f) * scale, 0);
                row[i] = new ShardState
                {
                    Pos = p, Turn = turn[i], Size = 1, Shade = 1,
                    Loose = since > 0 ? 1 : cracked * 0.55f,
                    Glassy = 0.46f * drain * drain * (3 - 2 * drain),
                    Opacity = fade * fade * (3 - 2 * fade),
                };
            }
        }
        return new ShatterFlight { Shards = shards, Frames = all, Size = size, Vanishing = at + size / 2 };
    }

    public ShardState[] At(float t)
    {
        float f = Math.Clamp(t / Frame, 0, Frames.Length - 1);
        int a = (int)f, b = Math.Min(a + 1, Frames.Length - 1);
        if (a == b) return Frames[a];
        var row = new ShardState[Shards.Count];
        for (int i = 0; i < row.Length; i++) row[i] = ShardState.Lerp(Frames[a][i], Frames[b][i], f - a);
        return row;
    }

    public void Draw(EffectRenderer r, EffectPicture picture, float t, float clock)
    {
        var states = At(t);
        r.Draw("PSShadow", Glar.Shards.Mesh(r, Shards, states, Size, Vanishing, new Vector2(3, 12) * r.Scale, 1.03f), picture, clock);
        r.Draw("PSShard", Glar.Shards.Mesh(r, Shards, states, Size, Vanishing), picture, clock);
    }
}

internal sealed class Shatter(ShatterFlight flight, EffectPicture picture) : Effect
{
    public ShatterFlight Flight => flight;
    public EffectPicture Picture => picture;
    /// <summary>Kept for undo: then whoever asked for the undo owns the picture.</summary>
    public bool KeepPicture;
    public override float Length => ShatterFlight.Total;
    public override string[] Shaders => ["PSShadow", "PSShard"];
    public override void Draw(EffectRenderer r) => flight.Draw(r, picture, Time, Time);
    public override void Dispose() { if (!KeepPicture) picture.Dispose(); }
}

/// <summary>The same flight backwards: the pieces rise, find each other and close without a seam.</summary>
internal sealed class Rebuild(ShatterFlight flight, EffectPicture picture) : Effect
{
    private const float Fly = 1.05f;
    /// <summary>The window is back underneath: the picture can go.</summary>
    public Func<bool>? Ready;
    private float _ready = -1;
    public override float Length => _ready >= 0 ? _ready + 0.12f : 6;
    public override string[] Shaders => ["PSShadow", "PSShard"];

    public override void Draw(EffectRenderer r)
    {
        float k = Math.Clamp(Time / Fly, 0, 1);
        // Slow to lift off, fast in the middle, a soft landing.
        float back = 1 - (k * k * (3 - 2 * k) * 0.65f + k * 0.35f);
        if (k >= 1 && _ready < 0 && (Ready is null || Ready())) _ready = Time;
        flight.Draw(r, picture, back * ShatterFlight.Total * 0.93f, Time);
    }
    public override void Dispose() => picture.Dispose();
}
