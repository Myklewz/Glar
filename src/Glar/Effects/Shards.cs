using System.Numerics;

namespace Glar;

/// <summary>A broken-off piece: a convex shape around its own middle.</summary>
internal sealed class Shard
{
    public required Vector2 Center;    // in the picture, px
    public required Vector2[] Corners; // relative to the centre, clockwise
    public float[] EdgeDistance = [];  // from the centre to each side
    public Vector2[] EdgeOut = [];     // outward direction of each side
    public float Size;

    public void Prepare()
    {
        int n = Corners.Length;
        EdgeDistance = new float[n];
        EdgeOut = new Vector2[n];
        for (int i = 0; i < n; i++)
        {
            var a = Corners[i];
            var b = Corners[(i + 1) % n];
            var d = Vector2.Normalize(b - a);
            var o = new Vector2(d.Y, -d.X);
            float dist = Vector2.Dot(a, o);
            if (dist < 0) { o = -o; dist = -dist; }
            EdgeOut[i] = o;
            EdgeDistance[i] = dist;
            Size = MathF.Max(Size, a.Length());
        }
    }
}

/// <summary>Where a piece is at one moment.</summary>
internal struct ShardState
{
    public Vector3 Pos;       // its middle: overlay px, z towards you
    public Quaternion Turn;
    public float Opacity, Glassy, Loose, Shade, Stone, Heat, Size;

    public static ShardState Lerp(in ShardState a, in ShardState b, float t) => new()
    {
        Pos = Vector3.Lerp(a.Pos, b.Pos, t),
        Turn = Quaternion.Slerp(a.Turn, b.Turn, t),
        Opacity = a.Opacity + (b.Opacity - a.Opacity) * t,
        Glassy = a.Glassy + (b.Glassy - a.Glassy) * t,
        Loose = a.Loose + (b.Loose - a.Loose) * t,
        Shade = a.Shade + (b.Shade - a.Shade) * t,
        Stone = a.Stone + (b.Stone - a.Stone) * t,
        Heat = a.Heat + (b.Heat - a.Heat) * t,
        Size = a.Size + (b.Size - a.Size) * t,
    };
}

/// <summary>Breaks rectangles into pieces and draws the pieces in perspective.</summary>
internal static class Shards
{
    /// <summary>
    /// Breaks a pane the way a blow does: small splinters where it was hit, larger pieces
    /// further out, along rings and rays. (Voronoi cells around points laid out like that.)
    /// </summary>
    public static List<Shard> Break(float w, float h, Vector2 hit, float scale, Random rnd, float coarse = 1)
    {
        var points = new List<Vector2> { hit };
        float far = new[] { hit.Length(), (hit - new Vector2(w, 0)).Length(), (hit - new Vector2(0, h)).Length(), (hit - new Vector2(w, h)).Length() }.Max();
        float r = 13 * scale * coarse, turn = (float)rnd.NextDouble() * 6.28f;
        int rays = 9;
        while (r < far + 60 * scale)
        {
            for (int i = 0; i < rays; i++)
            {
                float a = turn + (i + 0.75f * (float)(rnd.NextDouble() - 0.5)) * 6.2832f / rays;
                float d = r * (0.80f + 0.40f * (float)rnd.NextDouble());
                var p = hit + new Vector2(MathF.Cos(a), MathF.Sin(a)) * d;
                if (p.X > 1 && p.Y > 1 && p.X < w - 1 && p.Y < h - 1) points.Add(p);
            }
            turn += 0.5f * 6.2832f / rays;
            r *= 1.42f;
            if (rays < 26) rays += 2;
        }
        return Cells(points, w, h);
    }

    /// <summary>Evenly crumbled: for stone.</summary>
    public static List<Shard> Crumble(float w, float h, float size, Random rnd)
    {
        var points = new List<Vector2>();
        int nx = Math.Max(2, (int)(w / size)), ny = Math.Max(2, (int)(h / size));
        for (int y = 0; y < ny; y++)
            for (int x = 0; x < nx; x++)
                points.Add(new Vector2((x + 0.12f + 0.76f * (float)rnd.NextDouble()) * w / nx, (y + 0.12f + 0.76f * (float)rnd.NextDouble()) * h / ny));
        return Cells(points, w, h);
    }

    private static List<Shard> Cells(List<Vector2> points, float w, float h)
    {
        var list = new List<Shard>();
        var poly = new List<Vector2>();
        var next = new List<Vector2>();
        foreach (var p in points)
        {
            poly.Clear();
            poly.Add(new(0, 0)); poly.Add(new(w, 0)); poly.Add(new(w, h)); poly.Add(new(0, h));
            foreach (var q in points)
            {
                if (q == p || poly.Count == 0) continue;
                // Keep the side of the halfway line that is nearer to p.
                var mid = (p + q) / 2;
                var dir = q - p;
                next.Clear();
                for (int i = 0; i < poly.Count; i++)
                {
                    var a = poly[i];
                    var b = poly[(i + 1) % poly.Count];
                    float da = Vector2.Dot(a - mid, dir), db = Vector2.Dot(b - mid, dir);
                    if (da <= 0) next.Add(a);
                    if ((da < 0 && db > 0) || (da > 0 && db < 0)) next.Add(a + (b - a) * (da / (da - db)));
                }
                (poly, next) = (next, poly);
            }
            // Drop corners that fell together.
            var corners = new List<Vector2>();
            foreach (var c in poly) if (corners.Count == 0 || (corners[^1] - c).LengthSquared() > 0.04f) corners.Add(c);
            if (corners.Count > 2 && (corners[0] - corners[^1]).LengthSquared() <= 0.04f) corners.RemoveAt(corners.Count - 1);
            if (corners.Count < 3) continue;
            var center = Vector2.Zero;
            foreach (var c in corners) center += c;
            center /= corners.Count;
            var shard = new Shard { Center = center, Corners = corners.Select(c => c - center).ToArray() };
            shard.Prepare();
            list.Add(shard);
        }
        return list;
    }

    /// <summary>How far away the eye is, in px: smaller is more dramatic.</summary>
    private static float Eye(EffectRenderer r) => 1500 * r.Scale;

    /// <summary>Turns pieces into triangles, back to front.</summary>
    public static EffectVertex[] Mesh(EffectRenderer r, IReadOnlyList<Shard> shards, ShardState[] states, Vector2 size, Vector2 vanishing, Vector2 shift = default, float grow = 1)
    {
        int n = 0;
        var order = new int[shards.Count];
        for (int i = 0; i < order.Length; i++) order[i] = i;
        Array.Sort(order, (a, b) => states[a].Pos.Z.CompareTo(states[b].Pos.Z));
        foreach (int i in order) if (states[i].Opacity > 0.004f) n += shards[i].Corners.Length * 3;
        var v = new EffectVertex[n];
        float eye = Eye(r);
        int k = 0;
        foreach (int i in order)
        {
            var s = states[i];
            if (s.Opacity <= 0.004f) continue;
            var sh = shards[i];
            float z = grow * (s.Size <= 0 ? 1 : s.Size);
            var normal = Vector3.Transform(Vector3.UnitZ, s.Turn);
            if (normal.Z < 0) normal = -normal; // seen from behind, it is still a pane facing us
            EffectVertex V(Vector2 c, float edge, Vector2 o)
            {
                var p = s.Pos + Vector3.Transform(new Vector3(c * z, 0), s.Turn);
                float w = MathF.Max(0.12f, (eye - p.Z) / eye);
                var at = vanishing + (new Vector2(p.X, p.Y) - vanishing) / w + shift;
                var uv = (sh.Center + c) / size;
                return new EffectVertex
                {
                    Pos = r.Clip(at.X, at.Y, w), Uv = uv,
                    A = new Vector4(edge * z / w, s.Opacity, s.Glassy, s.Loose),
                    N = new Vector4(normal, s.Shade), E = new Vector4(o, s.Stone, s.Heat),
                };
            }
            for (int c = 0; c < sh.Corners.Length; c++)
            {
                var o3 = Vector3.Transform(new Vector3(sh.EdgeOut[c], 0), s.Turn);
                var o = new Vector2(o3.X, o3.Y);
                v[k++] = V(Vector2.Zero, sh.EdgeDistance[c], o);
                v[k++] = V(sh.Corners[c], 0, o);
                v[k++] = V(sh.Corners[(c + 1) % sh.Corners.Length], 0, o);
            }
        }
        return v;
    }
}
