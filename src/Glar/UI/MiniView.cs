using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.DirectWrite;

namespace Glar;

/// <summary>
/// A window shrunk to a small live picture in a glass frame, always on top. Drag it anywhere,
/// scroll over it to resize it, double-click it to have the window back.
///
/// The glass sits in the middle of a window that is large enough for the biggest size: while
/// the tile moves only that window moves, and while it grows nothing has to be reallocated.
/// </summary>
internal sealed class MiniView : PanelView
{
    private const float Rim = 7, HeadH = 34, Radius = 16, ScreenMargin = 16, SnapDistance = 44, Gap = 12, Room = 26;
    private const float MinWidth = 200, MaxWidth = 640, StartWidth = 320, MaxPicture = 640;

    public override bool TakesAlbum => true;
    public override float? OwnInk => Album.On ? 0 : null;
    public TrackedWindow Window { get; }
    /// <summary>The real window's place, while it is parked off the screen.</summary>
    public ParkedWindow? Place { get; set; }
    /// <summary>The window is back; the tile is only fading out.</summary>
    public bool Ending { get; set; }
    /// <summary>The window has lost the focus since it was shrunk: having it again means someone switched to it.</summary>
    public bool Armed { get; set; }
    public long NextCheck { get; set; }
    public int Escapes { get; set; }

    private nint _thumb;
    private float _aspect = 16 / 9f;
    // The tile hangs by the corner nearest to a corner of the screen (0: left/top, 1: right/bottom),
    // in pixels, so it stays put there while it changes size.
    private Spring _x = new(0, 210, 25), _y = new(0, 210, 25);
    private Spring _width = new(StartWidth, 210, 27); // DIPs
    private int _ax = 1, _ay = 1;
    private Smooth _head = new(0, 15);
    private Vector2 _mouse = new(-1000, -1000);
    private bool _hover, _down, _dragging;
    private Native.POINT _pressAt;
    private Vector2 _pressPos;
    private RectF _body; // the frame and picture without the title strip, window DIPs
    private int _pressed; // 1: full size, 2: close
    private long _lastClick, _nextSlow, _nextGlass;
    private string _title = "";
    private (Native.RECT, byte) _shown;

    public MiniView(TrackedWindow window)
    {
        Window = window;
        _title = TitleOf(window);
    }

    private static string TitleOf(TrackedWindow w) => Native.GetWindowText(w.Handle) is { Length: > 0 } t ? t : w.App.Name;

    /// <summary>Connects the live picture. False if Windows won't show this window.</summary>
    public bool Connect()
    {
        if (Native.DwmRegisterThumbnail(Panel.VisualHandle, Window.Handle, out _thumb) != 0) { _thumb = 0; return false; }
        ReadAspect();
        return true;
    }

    public void Disconnect()
    {
        if (_thumb != 0) Native.DwmUnregisterThumbnail(_thumb);
        _thumb = 0;
    }

    private bool ReadAspect()
    {
        if (_thumb == 0 || Native.DwmQueryThumbnailSourceSize(_thumb, out var size) != 0 || size.cx < 8 || size.cy < 8) return false;
        float a = Math.Clamp(size.cx / (float)size.cy, 0.25f, 5f);
        if (MathF.Abs(a - _aspect) < 0.002f) return false;
        _aspect = a;
        return true;
    }

    // ------------------------------------------------------------------ size and place

    private static float LimitWidth(float w, float aspect) =>
        Math.Clamp(w, MinWidth, Math.Clamp(MaxPicture * aspect + 2 * Rim, MinWidth, MaxWidth));

    /// <summary>Frame and picture (without the title strip) at this width, in pixels.</summary>
    private Vector2 SizeAt(float width) => new Vector2(width, (width - 2 * Rim) / _aspect + 2 * Rim) * Panel.Scale;

    private Vector2 CenterNow => new Vector2(_x, _y) + (new Vector2(0.5f) - new Vector2(_ax, _ay)) * SizeAt(_width);

    /// <summary>Where the tile is, or is heading.</summary>
    private RectF Goal
    {
        get
        {
            var s = SizeAt(_width.Target);
            return new RectF(_x.Target - _ax * s.X, _y.Target - _ay * s.Y, s.X, s.Y);
        }
    }

    private static Native.RECT MonitorAt(Vector2 p) =>
        Native.GetMonitorInfo(Native.MonitorFromPoint(new Native.POINT((int)p.X, (int)p.Y), Native.MONITOR_DEFAULTTONEAREST)).rcMonitor;

    /// <summary>Starts over the window's place and glides to a free spot at the bottom right of its monitor.</summary>
    public void StartFrom(Native.RECT window, IEnumerable<MiniView> others)
    {
        float s = Panel.Scale;
        var center = new Vector2((window.Left + window.Right) / 2f, (window.Top + window.Bottom) / 2f);
        var mon = MonitorAt(center);
        _width.Snap(LimitWidth(window.Width / s, _aspect));
        _width.Target = LimitWidth(StartWidth, _aspect);
        (_ax, _ay) = (1, 1);
        var from = center + SizeAt(_width) / 2;
        _x.Snap(from.X);
        _y.Snap(from.Y);
        var spot = FreeSpot(mon, SizeAt(_width.Target), others.Select(o => o.Goal).ToList());
        _x.Target = spot.X;
        _y.Target = spot.Y;
        Arrange();
    }

    /// <summary>The bottom right corner of the first spot that no other mini window takes: up the edge, then the next column.</summary>
    private Vector2 FreeSpot(Native.RECT mon, Vector2 size, List<RectF> taken)
    {
        float s = Panel.Scale, margin = ScreenMargin * s, gap = Gap * s;
        var corner = new Vector2(mon.Right - margin, mon.Bottom - margin);
        for (int column = 0; column < 4; column++)
        {
            var at = corner - new Vector2(column * (size.X + gap), 0);
            for (int i = 0; i <= taken.Count && at.Y - size.Y >= mon.Top + margin; i++)
            {
                var r = new RectF(at.X - size.X, at.Y - size.Y, size.X, size.Y);
                int hit = taken.FindIndex(o => o.X < r.Right && o.Right > r.X && o.Y < r.Bottom && o.Bottom > r.Y);
                if (hit < 0) return at;
                at.Y = taken[hit].Y - gap;
            }
        }
        return corner;
    }

    /// <summary>After a drag: hangs the tile by its nearest corner and draws it to an edge it is close to.</summary>
    private void Settle()
    {
        var center = CenterNow;
        var mon = MonitorAt(center);
        var half = SizeAt(_width) / 2;
        _ax = center.X > (mon.Left + mon.Right) / 2f ? 1 : 0;
        _ay = center.Y > (mon.Top + mon.Bottom) / 2f ? 1 : 0;
        _x.Snap(center.X + (_ax == 1 ? half.X : -half.X));
        _y.Snap(center.Y + (_ay == 1 ? half.Y : -half.Y));
        KeepInside(SnapDistance * Panel.Scale);
    }

    /// <summary>Keeps the tile on its monitor at the size it is heading for; edges within <paramref name="pull"/> pixels attract it.</summary>
    private void KeepInside(float pull = 0)
    {
        var goal = Goal;
        var mon = MonitorAt(goal.Center);
        var size = new Vector2(goal.W, goal.H);
        float x = goal.X, y = goal.Y, margin = ScreenMargin * Panel.Scale;
        float minX = mon.Left + margin, maxX = mon.Right - margin - size.X, minY = mon.Top + margin, maxY = mon.Bottom - margin - size.Y;
        if (x < minX + pull) x = minX;
        else if (x > maxX - pull) x = MathF.Max(minX, maxX);
        if (y < minY + pull) y = minY;
        else if (y > maxY - pull) y = MathF.Max(minY, maxY);
        _x.Target = x + _ax * size.X;
        _y.Target = y + _ay * size.Y;
    }

    /// <summary>Puts the panel's window and glass where the springs say.</summary>
    private void Arrange()
    {
        float s = Panel.Scale;
        var body = SizeAt(_width);
        float maxW = LimitWidth(MaxWidth, _aspect);
        // Room on both sides for the title strip, which opens toward the middle of the screen.
        int w = (int)MathF.Ceiling((maxW + 2 * Room) * s / 2) * 2;
        int h = (int)MathF.Ceiling(((maxW - 2 * Rim) / _aspect + 2 * Rim + 2 * HeadH + 2 * Room) * s / 2) * 2;
        var c = CenterNow;
        int left = (int)MathF.Round(c.X) - w / 2, top = (int)MathF.Round(c.Y) - h / 2;
        Panel.SetBounds(new Native.RECT(left, top, left + w, top + h));
        _body = RectF.FromCenter(w / 2f / s, h / 2f / s, body.X / s, body.Y / s);
        float head = HeadH * _head.Value;
        Panel.SetGlass(new RectF(_body.X, _ay == 1 ? _body.Y - head : _body.Y, _body.W, _body.H + head), Radius);
        Panel.ZoomOrigin = _body.Center;
    }

    private RectF Picture => _body.Inflate(-Rim);

    /// <summary>The title strip slides out from behind the picture, on the side away from the screen's edge.</summary>
    private RectF Head => _ay == 1 ? new RectF(Panel.Glass.X, Panel.Glass.Y, Panel.Glass.W, HeadH)
        : new RectF(Panel.Glass.X, Panel.Glass.Bottom - HeadH, Panel.Glass.W, HeadH);

    private RectF CloseRect => RectF.FromCenter(Head.Right - 21, Head.CenterY, 24, 24);
    private RectF FullRect => RectF.FromCenter(Head.Right - 49, Head.CenterY, 24, 24);

    // ------------------------------------------------------------------ every frame

    public override bool Update(float dt)
    {
        long now = Environment.TickCount64;
        if (now >= _nextSlow)
        {
            _nextSlow = now + 250;
            if (ReadAspect())
            {
                _width.Target = LimitWidth(_width.Target, _aspect);
                KeepInside();
            }
            string title = TitleOf(Window);
            if (title != _title) { _title = title; Invalidate(); }
            // The tile may have glided away from under a resting pointer.
            if (_hover && !_down && (!Native.GetCursorPos(out var pt) || !Panel.ContainsScreenPoint(pt.X, pt.Y))) _hover = false;
        }
        bool moving = _dragging;
        if (!_down) moving |= Glide(ref _x, dt) | Glide(ref _y, dt);
        moving |= Glide(ref _width, dt);
        _head.Target = (_hover || _dragging) && !Ending ? 1 : 0;
        moving |= _head.Step(dt);
        Arrange();
        ShowPicture();
        // The screen behind a tile on another monitor isn't watched as closely as the dock's.
        if (now >= _nextGlass && !App.Engine.BehindIsWatched(Panel))
        {
            _nextGlass = now + 150;
            Invalidate();
        }
        return moving;
    }

    /// <summary>
    /// A spring step that arrives once it is a fraction of a pixel away: at screen coordinates
    /// in the thousands the last thousandths are below what a float can count.
    /// </summary>
    private static bool Glide(ref Spring spring, float dt)
    {
        if (!spring.Step(dt)) return false;
        if (MathF.Abs(spring.Target - spring.Value) < 0.05f && MathF.Abs(spring.Velocity) < 1) spring.Snap(spring.Target);
        return true;
    }

    /// <summary>Windows draws the live picture itself, over the glass: it follows the panel's fade and zoom here.</summary>
    private void ShowPicture()
    {
        if (_thumb == 0) return;
        float s = Panel.Scale, z = Panel.Zoom.Value;
        var r = Picture;
        var c = _body.Center;
        float l = c.X + (r.X - c.X) * z, t = c.Y + (r.Y - c.Y) * z, w = r.W * z, h = r.H * z;
        int x = (int)MathF.Round(l * s), y = (int)MathF.Round(t * s);
        var dest = new Native.RECT(x, y, x + (int)MathF.Round(w * s), y + (int)MathF.Round(h * s));
        byte opacity = (byte)(255 * Math.Clamp(Panel.Opacity.Value, 0, 1));
        if (_shown.Item1.Equals(dest) && _shown.Item2 == opacity) return;
        var props = new Native.DWM_THUMBNAIL_PROPERTIES
        {
            dwFlags = Native.DWM_TNP_RECTDESTINATION | Native.DWM_TNP_VISIBLE | Native.DWM_TNP_OPACITY | Native.DWM_TNP_SOURCECLIENTAREAONLY,
            rcDestination = dest,
            opacity = opacity,
            fVisible = 1,
            fSourceClientAreaOnly = 0,
        };
        if (Native.DwmUpdateThumbnailProperties(_thumb, ref props) == 0) _shown = (dest, opacity);
    }

    public override void Draw(DrawContext dc)
    {
        // Under the live picture, in case Windows can't draw one.
        var icon = App.Icons.Get(Window.App.IconSource, 32);
        var picture = Picture;
        dc.FillRound(picture, 4, dc.InkColor(0.06f));
        if (icon is not null) dc.Image(icon, RectF.FromCenter(picture.CenterX, picture.CenterY, 40, 40), 0.6f);
        if (_head.Value < 0.02f) return;
        var head = Head;
        if (icon is not null) dc.Image(icon, new RectF(head.X + 11, head.CenterY - 8, 16, 16));
        dc.Text(_title, new RectF(head.X + 34, head.Y, FullRect.X - 8 - head.X - 34, head.H), 12, dc.InkColor(0.92f), weight: FontWeight.Medium);
        Ui.Disc(dc, FullRect, "\uE740", 0, 10, Over(FullRect), _pressed == 1);
        Ui.Disc(dc, CloseRect, Glyphs.Close, 0, 9, Over(CloseRect), _pressed == 2);
    }

    // ------------------------------------------------------------------ mouse

    private bool Over(RectF r) => _hover && !_dragging && _head.Value > 0.6f && r.Inflate(2).Contains(_mouse);

    public override void OnMouseMove(Vector2 p)
    {
        _mouse = p;
        _hover = true;
        if (_down)
        {
            // By the position on screen: the window under the pointer is moving along.
            Native.GetCursorPos(out var at);
            int dx = at.X - _pressAt.X, dy = at.Y - _pressAt.Y;
            if (!_dragging && dx * dx + dy * dy > 25) _dragging = true;
            if (_dragging)
            {
                _x.Snap(_pressPos.X + dx);
                _y.Snap(_pressPos.Y + dy);
            }
        }
        Invalidate();
    }

    public override void OnMouseLeave()
    {
        _hover = false;
        _mouse = new(-1000, -1000);
        Invalidate();
    }

    public override void OnMouseDown(Vector2 p, MouseButton button)
    {
        if (button != MouseButton.Left || Ending) return;
        _mouse = p;
        _hover = true;
        _pressed = Over(FullRect) ? 1 : Over(CloseRect) ? 2 : 0;
        if (_pressed == 0)
        {
            Native.GetCursorPos(out _pressAt);
            _pressPos = new Vector2(_x, _y);
            _down = true;
        }
        Panel.CaptureMouse();
        Invalidate();
    }

    public override void OnMouseUp(Vector2 p, MouseButton button)
    {
        if (button != MouseButton.Left) return;
        int pressed = _pressed;
        bool dragged = _dragging, down = _down;
        _mouse = p;
        Release();
        Panel.ReleaseMouse();
        if (Ending) return;
        if (pressed == 1 && Over(FullRect)) App.Post(() => App.EndMini(this));
        else if (pressed == 2 && Over(CloseRect)) App.Post(Window.Close);
        else if (dragged) Settle();
        else if (down)
        {
            long now = Environment.TickCount64;
            if (now - _lastClick <= GetDoubleClickTime()) App.Post(() => App.EndMini(this));
            _lastClick = now;
        }
    }

    private void Release()
    {
        _pressed = 0;
        _down = _dragging = false;
        Invalidate();
    }

    public override void OnMouseWheel(Vector2 p, float notches)
    {
        if (_down || Ending) return;
        _width.Target = LimitWidth(_width.Target * MathF.Pow(1.08f, notches), _aspect);
        KeepInside();
    }

    public override void OnHidden()
    {
        if (_dragging) Settle();
        Release();
        _hover = false;
    }

    [DllImport("user32.dll")] private static extern uint GetDoubleClickTime();
}
