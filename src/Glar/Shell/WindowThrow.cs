using System.Numerics;
using System.Runtime.InteropServices;

namespace Glar;

/// <summary>
/// Let go of a window while flinging it and it keeps going: it slides, bounces off the edges
/// of the screen and the dock, and knocks other windows out of its way.
/// </summary>
internal sealed class WindowThrow
{
    private sealed class Body
    {
        public nint Hwnd;
        public Vector2 Pos, Size, Border; // the visible frame; Border: from the window rectangle to it
        public Vector2 Vel;
        public Native.RECT Last;          // what we last set, to notice when someone else moves it
        public readonly HashSet<nint> Through = new(); // it started on top of these: no knock until clear
        public int HardHits;
    }

    private nint _moving;
    private readonly List<(long T, Vector2 P)> _track = new();
    private Native.RECT _startRect;
    private readonly List<Body> _bodies = new();

    public required Func<IEnumerable<nint>> Windows;
    /// <summary>The room it has: the monitor, and the dock's glass (screen px).</summary>
    public required Func<nint, (Native.RECT Room, RectF Dock, float Scale)> World;
    /// <summary>Something was hit: where (screen px), how hard (px per second), and on what side.</summary>
    public required Action<Vector2, float, Vector2> Hit;
    /// <summary>Thrown at the wall as hard as it gets, twice: it breaks.</summary>
    public required Action<nint, Vector2> Smash;

    public bool Busy => _bodies.Count > 0;

    public void MoveStart(nint hwnd)
    {
        _bodies.RemoveAll(b => b.Hwnd == hwnd); // caught in flight
        _moving = hwnd;
        _track.Clear();
        Frame(hwnd, out _startRect);
    }

    /// <summary>Called every frame while a window is dragged, to know how fast it is going at the end.</summary>
    public void Track()
    {
        if (_moving == 0 || !Frame(_moving, out var r)) return;
        long now = Environment.TickCount64;
        _track.Add((now, new Vector2(r.Left, r.Top)));
        _track.RemoveAll(t => now - t.T > 140);
    }

    public bool Dragging => _moving != 0;

    public void MoveEnd(nint hwnd)
    {
        if (_moving != hwnd) { _moving = 0; return; }
        Track();
        _moving = 0;
        if (_track.Count < 3 || Native.IsZoomed(hwnd) || Native.IsIconic(hwnd) || !Frame(hwnd, out var now)) return;
        // Resized, or snapped to a side by Windows: not a throw.
        if (Math.Abs(now.Width - _startRect.Width) > 2 || Math.Abs(now.Height - _startRect.Height) > 2) return;
        var a = _track[0];
        var b = _track[^1];
        float dt = (b.T - a.T) / 1000f;
        if (dt < 0.03f || Environment.TickCount64 - b.T > 60) return;
        var v = (b.P - a.P) / dt;
        float s = World(hwnd).Scale;
        if (v.Length() < 1100 * s) return;
        float top = 9500 * s;
        if (v.Length() > top) v *= top / v.Length();
        Launch(hwnd, v);
    }

    private Body? Launch(nint hwnd, Vector2 v)
    {
        if (!Frame(hwnd, out var f) || !Native.GetWindowRect(hwnd, out var w)) return null;
        var body = _bodies.FirstOrDefault(b => b.Hwnd == hwnd);
        if (body is null) _bodies.Add(body = new Body { Hwnd = hwnd });
        body.Pos = new(f.Left, f.Top);
        body.Size = new(f.Width, f.Height);
        body.Border = new(f.Left - w.Left, f.Top - w.Top);
        body.Vel = v;
        body.Last = w;
        foreach (var other in Windows())
            if (other != hwnd && Frame(other, out var o) && Overlap(body.Pos, body.Size, o)) body.Through.Add(other);
        return body;
    }

    public bool Step(float dt)
    {
        if (_bodies.Count == 0) return false;
        dt = MathF.Min(dt, 1 / 30f);
        foreach (var b in _bodies.ToArray())
        {
            if (!Native.IsWindow(b.Hwnd) || Native.IsIconic(b.Hwnd) || Native.IsZoomed(b.Hwnd) || !Native.GetWindowRect(b.Hwnd, out var seen)
                || seen.Width != b.Last.Width || seen.Height != b.Last.Height) { _bodies.Remove(b); continue; }
            var (room, dock, s) = World(b.Hwnd);
            b.Vel *= MathF.Exp(-1.55f * dt);
            var before = b.Pos;
            b.Pos += b.Vel * dt;
            Walls(b, room, dock, s, before);
            if (!_bodies.Contains(b)) continue;
            Others(b, room, s);
            int x = (int)MathF.Round(b.Pos.X - b.Border.X), y = (int)MathF.Round(b.Pos.Y - b.Border.Y);
            if (!Native.SetWindowPos(b.Hwnd, 0, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | 0x0004 /* NOZORDER */ | 0x4000 /* ASYNCWINDOWPOS */))
            {
                _bodies.Remove(b); // one we may not move
                continue;
            }
            b.Last = new Native.RECT(x, y, x + b.Last.Width, y + b.Last.Height);
            if (b.Vel.Length() < 45 * s) _bodies.Remove(b);
        }
        return _bodies.Count > 0;
    }

    public void Stop() { _bodies.Clear(); _moving = 0; }

    private void Walls(Body b, Native.RECT room, RectF dock, float s, Vector2 before)
    {
        // A window wider or taller than the room has nothing to bounce between.
        if (b.Size.X < room.Width)
        {
            if (b.Pos.X < room.Left && b.Vel.X < 0) { b.Pos.X = room.Left; Bounce(b, new(1, 0), new(room.Left, b.Pos.Y + b.Size.Y / 2), s); }
            else if (b.Pos.X + b.Size.X > room.Right && b.Vel.X > 0) { b.Pos.X = room.Right - b.Size.X; Bounce(b, new(-1, 0), new(room.Right, b.Pos.Y + b.Size.Y / 2), s); }
        }
        if (b.Size.Y < room.Height)
        {
            float bottom = b.Pos.Y + b.Size.Y;
            bool onDock = dock.W > 0 && b.Pos.X < dock.Right && b.Pos.X + b.Size.X > dock.X && before.Y + b.Size.Y <= dock.Y + 1 && bottom > dock.Y;
            float floor = onDock ? dock.Y : room.Bottom;
            if (b.Pos.Y < room.Top && b.Vel.Y < 0) { b.Pos.Y = room.Top; Bounce(b, new(0, 1), new(b.Pos.X + b.Size.X / 2, room.Top), s); }
            else if (bottom > floor && b.Vel.Y > 0) { b.Pos.Y = floor - b.Size.Y; Bounce(b, new(0, -1), new(onDock ? Math.Clamp(b.Pos.X + b.Size.X / 2, dock.X, dock.Right) : b.Pos.X + b.Size.X / 2, floor), s); }
        }
    }

    private void Bounce(Body b, Vector2 n, Vector2 at, float s)
    {
        float hard = -Vector2.Dot(b.Vel, n);
        b.Vel += n * hard * 1.55f;
        if (hard > 500 * s) Hit(at, hard, n);
        if (hard < 5600 * s) return;
        if (++b.HardHits < 2) return;
        _bodies.Remove(b);
        Smash(b.Hwnd, at);
    }

    private void Others(Body b, Native.RECT room, float s)
    {
        foreach (var h in Windows())
        {
            if (h == b.Hwnd || Native.IsZoomed(h) || Native.IsIconic(h) || !Frame(h, out var o)) continue;
            bool over = Overlap(b.Pos, b.Size, o);
            if (b.Through.Contains(h)) { if (!over) b.Through.Remove(h); continue; }
            if (!over) continue;
            // Which side was hit: the one with the shallowest overlap.
            var ac = b.Pos + b.Size / 2;
            var bc = new Vector2(o.Left + o.Width / 2f, o.Top + o.Height / 2f);
            float ox = (b.Size.X + o.Width) / 2 - MathF.Abs(ac.X - bc.X), oy = (b.Size.Y + o.Height) / 2 - MathF.Abs(ac.Y - bc.Y);
            var n = ox < oy ? new Vector2(MathF.Sign(ac.X - bc.X), 0) : new Vector2(0, MathF.Sign(ac.Y - bc.Y));
            var other = _bodies.FirstOrDefault(x => x.Hwnd == h);
            float closing = -Vector2.Dot(b.Vel - (other?.Vel ?? Vector2.Zero), n);
            if (closing <= 0) continue;
            if (closing < 300 * s) { b.Through.Add(h); continue; } // a nudge just slides over
            float ma = b.Size.X * b.Size.Y, mb = Math.Max(1, o.Width * o.Height), j = 1.75f * closing / (1 / ma + 1 / mb);
            b.Vel += n * j / ma;
            var kick = (other?.Vel ?? Vector2.Zero) - n * j / mb;
            float top = 9500 * s;
            if (kick.Length() > top) kick *= top / kick.Length();
            other = Launch(h, kick);
            other?.Through.Add(b.Hwnd);
            b.Through.Add(h);
            float l = MathF.Max(b.Pos.X, o.Left), r = MathF.Min(b.Pos.X + b.Size.X, o.Right), t = MathF.Max(b.Pos.Y, o.Top), m = MathF.Min(b.Pos.Y + b.Size.Y, o.Bottom);
            if (closing > 500 * s) Hit(new Vector2((l + r) / 2, (t + m) / 2), closing, n);
        }
    }

    private static bool Overlap(Vector2 p, Vector2 size, Native.RECT o) => p.X < o.Right && p.X + size.X > o.Left && p.Y < o.Bottom && p.Y + size.Y > o.Top;

    private static bool Frame(nint h, out Native.RECT r) =>
        Native.DwmGetWindowAttribute(h, Native.DWMWA_EXTENDED_FRAME_BOUNDS, out r, Marshal.SizeOf<Native.RECT>()) == 0 && r.Width > 60 && r.Height > 30;
}
