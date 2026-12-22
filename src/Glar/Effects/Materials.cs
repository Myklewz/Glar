using System.Numerics;
using System.Runtime.InteropServices;

namespace Glar;

/// <summary>Shared bits for effects that build their own triangles.</summary>
internal static class Fx
{
    public static float Rand(Random r, float a, float b) => a + (b - a) * (float)r.NextDouble();

    public static EffectVertex Vertex(EffectRenderer r, Vector2 p, float u, float v, float opacity = 1, float shade = 1, float heat = 0, float w = 1, Vector2 seed = default) => new()
    {
        Pos = r.Clip(p.X, p.Y, w), Uv = new(u, v), A = new(99, opacity, 0, 1), N = new(0, 0, 1, shade), E = new(seed, 0, heat),
    };

    public static void Quad(List<EffectVertex> list, in EffectVertex a, in EffectVertex b, in EffectVertex c, in EffectVertex d)
    {
        list.Add(a); list.Add(b); list.Add(c); list.Add(a); list.Add(c); list.Add(d);
    }

    /// <summary>A square facing us, turned by an angle.</summary>
    public static void Sprite(List<EffectVertex> list, EffectRenderer r, Vector2 p, float half, float angle, float opacity, float shade, float heat = 0, Vector2 seed = default)
    {
        var x = new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * half;
        var y = new Vector2(-x.Y, x.X);
        Quad(list, Vertex(r, p - x - y, 0, 0, opacity, shade, heat, 1, seed), Vertex(r, p + x - y, 1, 0, opacity, shade, heat, 1, seed),
            Vertex(r, p + x + y, 1, 1, opacity, shade, heat, 1, seed), Vertex(r, p - x + y, 0, 1, opacity, shade, heat, 1, seed));
    }

    public static ReadOnlySpan<EffectVertex> Span(List<EffectVertex> l) => CollectionsMarshal.AsSpan(l);
}

/// <summary>Puffs of dust that roll outwards and thin out.</summary>
internal sealed class DustCloud
{
    private readonly List<(Vector2 P, Vector2 V, float Size, float Life, float Turn, Vector2 Seed)> _puffs = new();

    public DustCloud(Random rnd, int count, Func<Vector2> from, Func<Vector2> push, float size, float life)
    {
        for (int i = 0; i < count; i++)
            _puffs.Add((from(), push(), size * Fx.Rand(rnd, 0.6f, 1.5f), life * Fx.Rand(rnd, 0.6f, 1.2f), Fx.Rand(rnd, -1, 1), new(Fx.Rand(rnd, 0, 9), Fx.Rand(rnd, 0, 9))));
    }

    public void Draw(EffectRenderer r, float t, float clock, float opacity = 0.5f, float light = 1)
    {
        if (t < 0) return;
        var v = new List<EffectVertex>();
        foreach (var p in _puffs)
        {
            float k = t / p.Life;
            if (k >= 1) continue;
            float slow = (1 - MathF.Exp(-3.2f * t)) / 3.2f;
            Fx.Sprite(v, r, p.P + p.V * slow, p.Size * (0.35f + 0.9f * MathF.Sqrt(k)), p.Turn * (1 + t), opacity * (1 - k) * Math.Clamp(k * 9, 0, 1), light, 0, p.Seed);
        }
        r.Draw("PSPuff", Fx.Span(v), null, clock);
    }
}

/// <summary>
/// Force-quit: the window shakes, glows at the edges, and something invisible crumples it into
/// a ball that gets smaller and hotter until it pops.
/// </summary>
internal sealed class Crush : Effect
{
    private const int Nx = 30, Ny = 20;
    public const float Balled = 1.18f, Pop = 1.42f;
    private readonly EffectPicture _pic;
    private readonly RectF _at;
    private readonly bool _stone;
    private readonly float[,] _facet = new float[Nx, Ny];
    private readonly Vector3[,] _dent = new Vector3[Nx + 1, Ny + 1];
    private readonly Random _rnd = new(11);
    private List<(Vector2, Vector2, float)>? _sparks;
    private DustCloud? _dust;

    public Crush(EffectPicture picture, RectF at, bool stone = false)
    {
        (_pic, _at, _stone) = (picture, at, stone);
        for (int x = 0; x < Nx; x++) for (int y = 0; y < Ny; y++) _facet[x, y] = Fx.Rand(_rnd, 0.42f, 1.22f);
        for (int x = 0; x <= Nx; x++) for (int y = 0; y <= Ny; y++) _dent[x, y] = new(Fx.Rand(_rnd, -1, 1), Fx.Rand(_rnd, -1, 1), Fx.Rand(_rnd, -1, 1));
    }

    public override float Length => 2.1f;
    public override string[] Shaders => ["PSSprite", "PSGlow", "PSPuff"];

    public override void Draw(EffectRenderer r)
    {
        float s = r.Scale, t = Time;
        var c = new Vector2(_at.CenterX, _at.CenterY);
        if (t < Pop)
        {
            // It resists in jerks: squeezed, holds, squeezed harder.
            float a = Step(0.42f, 0.66f, t), b = Step(0.70f, 0.90f, t), d = Step(0.93f, Balled, t);
            float squeeze = 0.30f * a + 0.36f * b + 0.34f * d;
            float shake = (3 + 5 * Step(0, 0.4f, t)) * (1 - 0.7f * squeeze) * s * (t < 0.42f ? Step(0, 0.1f, t) : 0.55f);
            var jolt = new Vector2(MathF.Sin(t * 91), MathF.Cos(t * 77)) * shake;
            float ball = 27 * s * (1 - 0.55f * Step(Balled, Pop, t));
            var v = new List<EffectVertex>(Nx * Ny * 6);
            var p = new Vector2[Nx + 1, Ny + 1];
            var z = new float[Nx + 1, Ny + 1];
            float turn = squeeze * squeeze * 1.3f;
            for (int x = 0; x <= Nx; x++)
                for (int y = 0; y <= Ny; y++)
                {
                    float u = x * 2f / Nx - 1, w = y * 2f / Ny - 1;
                    var flat = new Vector2(u * _at.W / 2, w * _at.H / 2);
                    // On the ball: the middle in front, the rim folded round the back.
                    float m = MathF.Sqrt(u * u + w * w);
                    float bend = MathF.Min(m * 1.75f, 3.0f), dir = MathF.Atan2(w, u);
                    var round = new Vector3(MathF.Sin(bend) * MathF.Cos(dir), MathF.Sin(bend) * MathF.Sin(dir), MathF.Cos(bend)) * (1 + 0.24f * _dent[x, y].X) * ball;
                    var dent = _dent[x, y] * (MathF.Sin(MathF.Min(squeeze, 1) * MathF.PI) * 44 * s);
                    // The rim gives first.
                    float k = Math.Clamp(squeeze * (0.72f + 0.42f * m), 0, 1);
                    k = k * k * (3 - 2 * k);
                    var q = Vector2.Lerp(flat, new(round.X, round.Y), k) + new Vector2(dent.X, dent.Y) * (1 - 0.6f * k);
                    (float sin, float cos) = MathF.SinCos(turn);
                    p[x, y] = c + jolt + new Vector2(q.X * cos - q.Y * sin, q.X * sin + q.Y * cos);
                    z[x, y] = round.Z * k + dent.Z;
                }
            float hot = 0.10f * Step(0.15f, 0.42f, t) + 0.30f * squeeze + 0.55f * Step(Balled - 0.15f, Pop, t);
            var cells = new List<(float Z, int X, int Y)>();
            for (int x = 0; x < Nx; x++) for (int y = 0; y < Ny; y++) cells.Add((z[x, y] + z[x + 1, y + 1], x, y));
            cells.Sort((q, w) => q.Z.CompareTo(w.Z));
            foreach (var (_, x, y) in cells)
            {
                float shade = 1 + (_facet[x, y] - 1) * Math.Clamp(squeeze * 1.6f, 0, 1);
                if (_stone) shade *= 0.8f;
                float Edge(int i, int j) => hot * (0.45f + 0.75f * MathF.Pow(MathF.Max(MathF.Abs(i * 2f / Nx - 1), MathF.Abs(j * 2f / Ny - 1)), 7 - 6 * squeeze));
                EffectVertex V(int i, int j) => Fx.Vertex(r, p[i, j], (float)i / Nx, (float)j / Ny, 1, shade, Edge(i, j));
                Fx.Quad(v, V(x, y), V(x + 1, y), V(x + 1, y + 1), V(x, y + 1));
            }
            // Its glow on everything around, before the thing itself.
            float glow = (0.12f * squeeze + 0.75f * Step(Balled - 0.2f, Pop, t)) * (0.92f + 0.08f * MathF.Sin(t * 60));
            float g = (150 + 120 * squeeze) * s;
            if (glow > 0.01f) r.Quad("PSGlow", c.X - g, c.Y - g, c.X + g, c.Y + g, null, t, opacity: glow, heat: 0.42f);
            r.Draw("PSSprite", Fx.Span(v), _pic, t);
            return;
        }
        float after = t - Pop;
        if (_sparks is null)
        {
            _sparks = new();
            for (int i = 0; i < 170; i++)
            {
                float a = Fx.Rand(_rnd, 0, 6.2832f), f = Fx.Rand(_rnd, 250, 1500) * s;
                _sparks.Add((c, new Vector2(MathF.Cos(a), MathF.Sin(a)) * f, Fx.Rand(_rnd, 0.25f, 0.68f)));
            }
            _dust = new DustCloud(_rnd, 14, () => c, () => new Vector2(Fx.Rand(_rnd, -1, 1), Fx.Rand(_rnd, -1, 0.6f)) * 190 * s, 46 * s, 0.6f);
        }
        float flash = MathF.Exp(-after * 15), wave = Out(after / 0.4f), rad = (40 + 250 * wave) * s;
        _dust!.Draw(r, after, t, 0.30f, 0.6f);
        r.Quad("PSGlow", c.X - 260 * s, c.Y - 260 * s, c.X + 260 * s, c.Y + 260 * s, null, t, opacity: flash, heat: 1, shade: 1.6f);
        r.Quad("PSRing", c.X - rad, c.Y - rad, c.X + rad, c.Y + rad, null, t, opacity: 1 - wave);
        Sparks.Draw(r, _sparks, after, t);
    }

    public override void Dispose() => _pic.Dispose();
}

/// <summary>
/// An app that stops answering turns to stone. The overlay stays until it wakes up (the stone
/// breaks off) or is ended (it crumbles).
/// </summary>
internal sealed class Petrify(EffectPicture picture, RectF at, Vector2 from) : Effect
{
    public enum End { None, Wakes, Dies }
    private End _end;
    private float _endAt;
    private List<Shard>? _pieces;
    private ShardState[]? _state;
    private Vector3[]? _vel, _axis;
    private float[]? _spin, _free;
    private float _simulated;
    private DustCloud? _dust;
    /// <summary>The bottom of the screen and the dock's glass, overlay px.</summary>
    public required float Ground;
    public required RectF Floor;
    /// <summary>For the pictures: ends by itself after a while.</summary>
    public float DemoEnd = -1;

    /// <summary>Taken away without a sound (the window went behind another).</summary>
    public bool Cancelled;
    public bool Ending => _end != End.None;
    public void Finish(End how) { if (_end == End.None) { _end = how; _endAt = Time; } }
    public override float Length => Cancelled ? 0 : _end != End.None ? _endAt + 1.9f : DemoEnd > 0 ? DemoEnd + 1.9f : float.MaxValue;
    public override string[] Shaders => ["PSStone", "PSShard", "PSShadow", "PSPuff"];
    public override void Dispose() => picture.Dispose();

    public override void Draw(EffectRenderer r)
    {
        if (DemoEnd > 0 && Time >= DemoEnd) Finish(End.Dies);
        float s = r.Scale;
        if (_end == End.None)
        {
            r.Quad("PSStone", at.X, at.Y, at.Right, at.Bottom, picture, Time, new Vector4(at.X, at.Y, at.Right, at.Bottom), new Vector4(Out(Time / 1.5f), from.X, from.Y, 0));
            return;
        }
        float t = Time - _endAt;
        if (_pieces is null) Break(s);
        while (_simulated < t) { Fall(1 / 120f, s); _simulated += 1 / 120f; }
        var size = new Vector2(at.W, at.H);
        var middle = new Vector2(at.CenterX, at.CenterY);
        _dust!.Draw(r, t, Time, 0.42f, 0.85f);
        r.Draw("PSShadow", Shards.Mesh(r, _pieces!, _state!, size, middle, new Vector2(3, 10) * s, 1.04f), picture, Time);
        r.Draw("PSShard", Shards.Mesh(r, _pieces!, _state!, size, middle), picture, Time);
    }

    private void Break(float s)
    {
        var rnd = new Random(5);
        _pieces = Shards.Crumble(at.W, at.H, (_end == End.Wakes ? 44 : 34) * s, rnd);
        int n = _pieces.Count;
        (_state, _vel, _axis, _spin, _free) = (new ShardState[n], new Vector3[n], new Vector3[n], new float[n], new float[n]);
        for (int i = 0; i < n; i++)
        {
            var c = _pieces[i].Center;
            _state[i] = new ShardState { Pos = new Vector3(at.X + c.X, at.Y + c.Y, 0), Turn = Quaternion.Identity, Opacity = 1, Shade = 1, Stone = 1, Loose = 0.35f, Size = 1 };
            // Waking up it bursts off everywhere at once; dying, it gives way from the bottom.
            _free[i] = _end == End.Wakes ? Fx.Rand(rnd, 0, 0.12f) : 0.42f * (1 - c.Y / at.H) + Fx.Rand(rnd, 0, 0.16f);
            float force = _end == End.Wakes ? 1 : 0.22f;
            _vel[i] = new Vector3((c.X / at.W - 0.5f) * 900 * force + Fx.Rand(rnd, -120, 120), ((c.Y / at.H - 0.6f) * 520 - 120) * force, Fx.Rand(rnd, 0, 420) * force) * s;
            _axis[i] = Vector3.Normalize(new Vector3(Fx.Rand(rnd, -1, 1), Fx.Rand(rnd, -1, 1), Fx.Rand(rnd, -1, 1) + 0.01f));
            _spin[i] = Fx.Rand(rnd, -6, 6);
        }
        _dust = new DustCloud(rnd, 46, () => new(at.X + Fx.Rand(rnd, 0, at.W), at.Y + at.H * Fx.Rand(rnd, 0.45f, 1)), () => new Vector2(Fx.Rand(rnd, -1, 1) * 240, Fx.Rand(rnd, -120, 60)) * s, 85 * s, 1.5f);
    }

    private void Fall(float dt, float s)
    {
        for (int i = 0; i < _state!.Length; i++)
        {
            if (_simulated < _free![i]) continue;
            ref var p = ref _state[i];
            p.Loose = 1;
            _vel![i].Y += 2700 * s * dt;
            float before = p.Pos.Y, half = _pieces![i].Size * 0.5f;
            p.Pos += _vel[i] * dt;
            p.Turn = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(_axis![i], _spin![i] * dt) * p.Turn);
            bool dock = p.Pos.X > Floor.X && p.Pos.X < Floor.Right && before + half <= Floor.Y + 3 && p.Pos.Y + half > Floor.Y;
            if ((dock || p.Pos.Y + half > Ground) && _vel[i].Y > 0)
            {
                p.Pos.Y = (dock ? Floor.Y : Ground) - half;
                _vel[i] = new Vector3(_vel[i].X * 0.55f + (i % 7 - 3) * 14 * s, -_vel[i].Y * 0.18f, _vel[i].Z * 0.4f);
                _spin[i] *= 0.45f;
            }
            float life = 1.05f + 0.45f * (i * 37 % 100) / 100f;
            p.Opacity = 1 - Math.Clamp((_simulated - life) / 0.35f, 0, 1);
        }
    }
}

/// <summary>A picture falls apart into its own pixels, and the wind takes them.</summary>
internal sealed class Dust : Effect
{
    private readonly EffectPicture _pic;
    private readonly RectF _at;
    private const int N = 56;
    private const float Rise = 0.55f; // it is lifted out and grows first, so there is something to see
    private readonly float _grow = 3.2f;
    private readonly (float Start, float Lift, float Drift, float Phase, float Size)[,] _g = new (float, float, float, float, float)[N, N];
    public Dust(EffectPicture picture, RectF at)
    {
        (_pic, _at) = (picture, at);
        var rnd = new Random(21);
        for (int x = 0; x < N; x++)
            for (int y = 0; y < N; y++)
            {
                float edge = 0.5f * MathF.Sin(y * 0.33f) + 0.5f * MathF.Sin(y * 0.13f + 2);
                _g[x, y] = (Rise + 0.22f + 1.05f * (0.78f * x / N + 0.16f * (1 - (float)y / N)) + 0.06f * edge + Fx.Rand(rnd, 0, 0.12f),
                    Fx.Rand(rnd, 0.5f, 1.3f), Fx.Rand(rnd, 0.6f, 1.5f), Fx.Rand(rnd, 0, 6.28f), Fx.Rand(rnd, 0.5f, 1.25f));
            }
    }
    public override float Length => 3.7f;
    public override string[] Shaders => ["PSSprite"];
    public override void Dispose() => _pic.Dispose();

    public override void Draw(EffectRenderer r)
    {
        float s = r.Scale, up = Out(Time / Rise), size = _at.W * (1 + (_grow - 1) * up), cell = size / N;
        float left = _at.CenterX - size / 2, top = _at.CenterY - size / 2 - 118 * s * up + 3 * s * MathF.Sin(Time * 3.1f) * up;
        var v = new List<EffectVertex>(N * N * 6);
        for (int x = 0; x < N; x++)
            for (int y = 0; y < N; y++)
            {
                var g = _g[x, y];
                float t = Time - g.Start;
                var p = new Vector2(left + (x + 0.5f) * cell, top + (y + 0.5f) * cell);
                float half = cell * 0.5f, a = 1, heat = 0;
                if (t > 0)
                {
                    float k = t / 1.25f;
                    if (k >= 1) continue;
                    // Loosened, lifted, then carried off in long waves.
                    p += new Vector2((60 * t + 260 * t * t) * g.Drift, -(46 * t + 150 * t * t) * g.Lift) * s;
                    p += new Vector2(MathF.Sin(t * 5 + g.Phase), MathF.Cos(t * 4.2f + g.Phase * 1.7f)) * 16 * s * k * (1 + k);
                    half *= g.Size * (1 - 0.65f * k);
                    a = 1 - k * k;
                    heat = 0.30f * MathF.Exp(-t * 9);
                }
                else half *= 1.03f; // no seams while it is whole
                float u = (float)x / N, w = (float)y / N, d = 1f / N;
                Fx.Quad(v, Fx.Vertex(r, p + new Vector2(-half, -half), u, w, a, 1, heat), Fx.Vertex(r, p + new Vector2(half, -half), u + d, w, a, 1, heat),
                    Fx.Vertex(r, p + new Vector2(half, half), u + d, w + d, a, 1, heat), Fx.Vertex(r, p + new Vector2(-half, half), u, w + d, a, 1, heat));
            }
        r.Draw("PSSprite", Fx.Span(v), _pic, Time);
    }
}

/// <summary>
/// Something is added to the dock: a press comes down on it, sparks fly, and the icon is left
/// glowing hot until it has cooled.
/// </summary>
internal sealed class Stamp(EffectPicture icon, RectF at) : Effect
{
    public const float Hit = 0.34f;
    public override float Length => 2.3f;
    public override string[] Shaders => ["PSMetal", "PSSprite", "PSGlow", "PSPuff"];
    private List<(Vector2, Vector2, float)>? _sparks;
    private DustCloud? _steam;
    public override void Dispose() => icon.Dispose();

    public override void Draw(EffectRenderer r)
    {
        float s = r.Scale, t = Time, after = t - Hit;
        float w = at.W * 2.5f, h = 92 * s, up = at.Y + at.H + 40 * s;
        // Down like a hammer, a short dwell, then up again unhurried.
        float down = after < 0 ? MathF.Pow(Math.Clamp(t / Hit, 0, 1), 3.2f) : 1 - Step(0.16f, 0.62f, after);
        float y = at.Y + at.H * 0.12f - up * (1 - down) + (after is > 0 and < 0.16f ? 2.2f * s * MathF.Sin(after * 160) * MathF.Exp(-after * 22) : 0);
        float cx = at.CenterX;
        if (after >= 0)
        {
            float hot = MathF.Exp(-after * 1.55f);
            float fade = 1 - Step(1.45f, Length - Hit, after);
            float squash = 1 - 0.16f * MathF.Exp(-after * 9) * MathF.Cos(after * 30);
            float ih = at.H * squash, iw = at.W * (2 - squash);
            float g = at.W * (1.0f + 0.5f * hot);
            r.Quad("PSGlow", cx - g, at.CenterY - g, cx + g, at.CenterY + g, null, t, opacity: 0.8f * hot, heat: 0.5f);
            r.Quad("PSSprite", cx - iw / 2, at.Bottom - ih, cx + iw / 2, at.Bottom, icon, t, opacity: fade, heat: 0.92f * hot, shade: 1 - 0.25f * hot);
        }
        if (y > -h - 20 * s && t < Hit + 0.75f)
        {
            // The piston behind the head, then the head with its warning stripes.
            r.Quad("PSMetal", cx - w * 0.17f, -20 * s, cx + w * 0.17f, y - h + 8 * s, null, t, new Vector4(w * 0.34f, MathF.Max(1, y - h + 28 * s), 0, 0), shade: 0.62f);
            r.Quad("PSMetal", cx - w * 0.33f, y - h - 13 * s, cx + w * 0.33f, y - h + 4 * s, null, t, new Vector4(w * 0.66f, 17 * s, 0, 0), shade: 0.8f);
            r.Quad("PSMetal", cx - w / 2, y - h, cx + w / 2, y, null, t, new Vector4(w, h, 1, 0), heat: after > 0 ? 0.30f * MathF.Exp(-after * 3) : 0);
        }
        if (after < 0) return;
        if (_sparks is null)
        {
            var rnd = new Random(9);
            _sparks = new();
            for (int i = 0; i < 120; i++)
            {
                float dir = rnd.Next(2) * 2 - 1;
                _sparks.Add((new(cx + dir * at.W * Fx.Rand(rnd, 0.35f, 0.75f), at.Y + at.H * Fx.Rand(rnd, 0.1f, 0.9f)), new Vector2(dir * Fx.Rand(rnd, 260, 1300), Fx.Rand(rnd, -620, 40)) * s, Fx.Rand(rnd, 0.25f, 0.75f)));
            }
            _steam = new DustCloud(rnd, 18, () => new(cx + Fx.Rand(rnd, -0.6f, 0.6f) * at.W, at.Bottom - at.H * 0.3f), () => new Vector2(Fx.Rand(rnd, -210, 210), Fx.Rand(rnd, -110, 10)) * s, 30 * s, 0.95f);
        }
        _steam!.Draw(r, after, t, 0.34f, 1.1f);
        float flash = MathF.Exp(-after * 18);
        r.Quad("PSGlow", cx - 190 * s, at.CenterY - 60 * s, cx + 190 * s, at.CenterY + 60 * s, null, t, opacity: flash, heat: 1, shade: 1.5f);
        Sparks.Draw(r, _sparks, after, t);
    }
}

/// <summary>
/// A deleted file goes through a shredder above the dock: the page sinks into the slot and
/// comes out below as strips of its real picture, which swing, curl and drop.
/// </summary>
internal sealed class Shredder(EffectPicture page, RectF at, float ground) : Effect
{
    // at: the page while it hangs above the slot; the slot is at its lower edge.
    private const int Strips = 13, Rows = 22;
    private const float Feed0 = 0.38f, Feed = 1.15f;
    public override float Length => 2.5f;
    public override string[] Shaders => ["PSMetal", "PSSprite"];
    public override void Dispose() => page.Dispose();

    public override void Draw(EffectRenderer r)
    {
        float s = r.Scale, t = Time;
        float show = Out(t / 0.28f), leave = Step(1.95f, 2.3f, t);
        float slot = at.Bottom, half = at.W * 0.5f + 26 * s, bodyH = 40 * s;
        float drop = (1 - show) * -30 * s;
        float busy = t is > Feed0 and < Feed0 + Feed ? 1 : 0;
        var hum = new Vector2(MathF.Sin(t * 190), MathF.Cos(t * 170)) * 0.8f * s * busy;
        float opacity = show * (1 - leave);
        // The page moves in bites, as the blades catch it.
        float fed = Math.Clamp((t - Feed0) / Feed, 0, 1);
        fed = Math.Clamp(fed + 0.012f * MathF.Sin(fed * 95) * busy, 0, 1);
        float gone = fed * at.H;

        var v = new List<EffectVertex>();
        // Strips first: they come out behind the machine's front.
        for (int i = 0; i < Strips; i++)
        {
            float x0 = at.X + at.W * i / Strips, x1 = at.X + at.W * (i + 0.86f) / Strips;
            float phase = i * 1.93f, curl = 0.55f + 0.5f * MathF.Sin(i * 2.7f);
            float loose = MathF.Max(0, t - Feed0 - Feed - 0.012f * (i * 7 % Strips));
            float fall = 0.5f * 2100 * s * loose * loose;
            float len = gone;
            if (len < 1) continue;
            EffectVertex P(int row, bool right)
            {
                float k = row / (float)Rows, down = k * len;
                // The page goes in lower edge first, so that edge leads: k = 1 is the bottom of the page.
                float w = 1 - (len - down) / at.H;
                float swing = MathF.Pow(k, 1.6f) * (MathF.Sin(t * 7.5f + phase + k * 2.2f) * 13 + curl * 24 * MathF.Sin(phase)) * s * (1 + 2.0f * loose);
                float roll = MathF.Sin(k * 5.2f * curl + phase + t * 3.1f) * k; // turning edge-on as it curls
                float mid = (x0 + x1) / 2 + swing + loose * MathF.Sin(phase * 2) * 130 * s;
                float hw = (x1 - x0) / 2 * MathF.Max(0.22f, MathF.Cos(roll * 1.25f));
                float shade = 0.70f + 0.36f * MathF.Cos(roll * 1.6f + 0.35f);
                float yy = slot + bodyH * 0.5f + down * (1 - 0.10f * k * curl) + fall;
                float a = 1 - Math.Clamp((loose - 0.55f) / 0.35f, 0, 1);
                return Fx.Vertex(r, new Vector2(mid + (right ? hw : -hw), MathF.Min(yy, ground + 40 * s)), (i + (right ? 0.86f : 0)) / Strips, w, a * show, shade);
            }
            for (int row = 0; row < Rows; row++) Fx.Quad(v, P(row, false), P(row, true), P(row + 1, true), P(row + 1, false));
        }
        r.Draw("PSSprite", Fx.Span(v), page, t);

        if (opacity > 0.004f)
        {
            // What is left of the page above the slot.
            if (fed < 1)
            {
                float top = at.Y + gone + drop, uvEnd = 1 - fed;
                v.Clear();
                float a = Out(t / 0.22f);
                Fx.Quad(v, Fx.Vertex(r, new(at.X + hum.X, top), 0, 0, a), Fx.Vertex(r, new(at.Right + hum.X, top), 1, 0, a),
                    Fx.Vertex(r, new(at.Right + hum.X, slot), 1, uvEnd, a, 0.86f), Fx.Vertex(r, new(at.X + hum.X, slot), 0, uvEnd, a, 0.86f));
                r.Draw("PSSprite", Fx.Span(v), page, t);
            }
            float cx = at.CenterX + hum.X, y = slot + hum.Y + drop;
            r.Quad("PSMetal", cx - half, y - 6 * s, cx + half, y + bodyH, null, t, new Vector4(half * 2, bodyH + 6 * s, 1, 0), opacity: opacity);
            // The slot itself: a dark mouth.
            r.Quad("PSMetal", cx - at.W / 2 - 7 * s, y - 2 * s, cx + at.W / 2 + 7 * s, y + 4.5f * s, null, t, new Vector4(at.W + 14 * s, 6.5f * s, 0, 0), opacity: opacity, shade: 0.12f);
        }
    }
}

/// <summary>
/// Emptying the bin: two steel plates press everything that was in it into a cube, which
/// drops on the dock with a clunk, bounces and rolls off the screen.
/// </summary>
internal sealed class Compactor(Vector2 middle, RectF floor, float right) : Effect
{
    private const float Shut = 0.95f, Open = 1.18f;
    public override float Length => 2.75f;
    public override string[] Shaders => ["PSMetal", "PSScrap", "PSPuff"];
    private readonly (Vector2 P, float Turn, float Size, float Seed)[] _scraps = Enumerable.Range(0, 46).Select(i =>
    {
        var rnd = new Random(i * 77 + 5);
        return (new Vector2(Fx.Rand(rnd, -1, 1), Fx.Rand(rnd, -1, 1)), Fx.Rand(rnd, -2, 2), Fx.Rand(rnd, 0.55f, 1.25f), (float)i);
    }).ToArray();
    private DustCloud? _dust, _thud;

    public override void Draw(EffectRenderer r)
    {
        float s = r.Scale, t = Time;
        float side = 58 * s;                       // the finished cube
        float ph = 210 * s, pw = 92 * s;           // a plate
        float come = Out(t / 0.32f), press = MathF.Pow(Math.Clamp((t - 0.42f) / (Shut - 0.42f), 0, 1), 1.7f), away = In((t - Open) / 0.42f);
        float gap = 250 * s * (1 - press) + side * press + (t > Shut && t < Open ? MathF.Sin(t * 210) * 1.4f * s * MathF.Exp(-(t - Shut) * 16) : 0);
        float outward = (1 - come) * (r.Width * 0.6f) + away * (r.Width * 0.7f);

        if (t < Shut)
        {
            // Everything in the bin, tumbling closer together.
            float a = Out((t - 0.05f) / 0.3f);
            foreach (var g in _scraps)
            {
                var one = new List<EffectVertex>();
                var spread = new Vector2(gap * 0.40f, 92 * s * (1 - press) + side * 0.36f * press);
                var p = middle + new Vector2(g.P.X * spread.X, g.P.Y * spread.Y) + new Vector2(0, (1 - a) * -90 * s);
                Fx.Sprite(one, r, p, 21 * s * g.Size, g.Turn + t * 1.6f * (1 - press) * MathF.Sign(g.Turn), a, 1.0f - 0.25f * press);
                r.Draw("PSScrap", Fx.Span(one), null, t, new Vector4(g.Seed, 0, 0, 0));
            }
        }
        else DrawCube(r, t, side);

        foreach (int d in new[] { -1, 1 })
        {
            float inner = middle.X + d * (gap / 2 + outward), outer = inner + d * pw;
            if (d < 0 ? inner < -20 : inner > r.Width + 20) continue;
            // Its ram, then the plate; the stripes run along the face that presses.
            float ramEnd = d < 0 ? -20 * s : r.Width + 20 * s;
            float rl = MathF.Min(outer, ramEnd), rr = MathF.Max(outer, ramEnd);
            r.Quad("PSMetal", rl, middle.Y - 19 * s, rr, middle.Y + 19 * s, null, t, new Vector4(MathF.Max(1, rr - rl), 38 * s, 0, 0), shade: 0.6f);
            var plate = new List<EffectVertex>();
            float top = middle.Y - ph / 2, bot = middle.Y + ph / 2;
            Fx.Quad(plate, Fx.Vertex(r, new(outer, top), 0, 0), Fx.Vertex(r, new(inner, top), 1, 0), Fx.Vertex(r, new(inner, bot), 1, 1), Fx.Vertex(r, new(outer, bot), 0, 1));
            r.Draw("PSMetal", Fx.Span(plate), null, t, new Vector4(pw, ph, 1, 1));
        }
        if (t >= Shut)
        {
            var rnd = new Random(2);
            _dust ??= new DustCloud(rnd, 22, () => middle + new Vector2(Fx.Rand(rnd, -30, 30), Fx.Rand(rnd, -90, 90)) * s, () => new Vector2(Fx.Rand(rnd, -90, 90), Fx.Rand(rnd, -150, 150)) * s, 40 * s, 0.7f);
            _dust.Draw(r, t - Shut, t, 0.4f);
        }
    }

    private void DrawCube(EffectRenderer r, float t, float side)
    {
        float s = r.Scale, h = side / 2, drop = t - Open, g = 2900 * s;
        float land = floor.Y - h - middle.Y, tl = MathF.Sqrt(2 * land / g);
        float x = middle.X, y = middle.Y, ax = 0, az = 0, turn = 0.18f * Step(Open, Open + 0.1f, t);
        if (drop > 0)
        {
            if (drop < tl) y += 0.5f * g * drop * drop;
            else
            {
                // Two bounces, then it rolls on along the dock and off the edge of the screen.
                float after = drop - tl, v1 = g * tl * 0.30f, b1 = 2 * v1 / g, v2 = v1 * 0.38f, b2 = 2 * v2 / g;
                float up = after < b1 ? v1 * after - 0.5f * g * after * after : after < b1 + b2 ? v2 * (after - b1) - 0.5f * g * (after - b1) * (after - b1) : 0;
                float roll = 210 * s * after + 620 * s * after * after;
                x += roll;
                az = roll / h * 0.72f;
                float corner = MathF.Abs(MathF.Sin(az % (MathF.PI / 2) * 2)) * h * 0.38f; // a cube rides up on its corners
                y = floor.Y - h - MathF.Max(0, up) - corner;
                if (x > floor.Right) { float e = (x - floor.Right) / (420 * s); y += e * e * 300 * s; }
                var rnd = new Random(4);
                var foot = new Vector2(middle.X, floor.Y);
                _thud ??= new DustCloud(rnd, 14, () => foot + new Vector2(Fx.Rand(rnd, -34, 34), 0) * s, () => new Vector2(Fx.Rand(rnd, -220, 220), Fx.Rand(rnd, -70, 0)) * s, 26 * s, 0.6f);
                _thud.Draw(r, after, t, 0.42f);
            }
        }
        if (x - side > right) return;
        ax = -0.42f;
        var rot = Quaternion.CreateFromAxisAngle(Vector3.UnitX, ax) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f + turn) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0);
        // Rolling is about the axis towards us, before we look at it from the side.
        var spin = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, az);
        Vector3[] n = [Vector3.UnitZ, -Vector3.UnitZ, Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY];
        for (int f = 0; f < 6; f++)
        {
            Vector3 u = MathF.Abs(n[f].Y) > 0.5f ? Vector3.UnitX : Vector3.UnitY, v = Vector3.Cross(n[f], u);
            Vector3 T(Vector3 p) => Vector3.Transform(Vector3.Transform(p, spin), rot);
            var facing = T(n[f]);
            if (facing.Z <= 0.02f) continue;
            float shade = 0.42f + 0.72f * MathF.Max(0, Vector3.Dot(facing, Vector3.Normalize(new Vector3(-0.45f, -0.75f, 0.6f)))) + 0.12f * facing.Z;
            EffectVertex P(float a, float b)
            {
                var q = T((n[f] + u * a + v * b) * h);
                float w = 1 - q.Z / (900 * s);
                return Fx.Vertex(r, new Vector2(x + q.X / w, y + q.Y / w), (a + 1) / 2, (b + 1) / 2, 1, shade, 0, w);
            }
            var face = new List<EffectVertex>();
            Fx.Quad(face, P(-1, -1), P(1, -1), P(1, 1), P(-1, 1));
            r.Draw("PSScrap", Fx.Span(face), null, t, new Vector4(f * 1.7f + 0.4f, 0, 0, 0));
        }
    }
}
