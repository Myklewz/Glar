using System.Numerics;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace Glar;

/// <summary>
/// The music player, pulled off the dock: a piece of glass that floats wherever it is put, lit
/// in the colours of the cover, with the lyrics under it. Drag it anywhere, scroll to resize it.
/// </summary>
internal sealed class PlayerView : PanelView
{
    private const float W = 348, Pad = 16, Art = 92, HeadH = 156, LyricsH = 196, Room = 26, LineH = 31;
    public override float? OwnInk => 0;
    private Vector2 _at; // the glass's top left corner, screen px
    private Vector2 _mouse = new(-1000, -1000);
    private bool _hover, _down, _dragging;
    private Native.POINT _pressAt;
    private Vector2 _pressPos;
    private string? _pressed;
    private float? _seek;
    private Smooth _open = new(0, 13), _line = new(0, 9), _buttons = new(0, 15);
    private string _track = "";
    private SongLyrics.Song? _song;
    private bool _looking;
    private int _now = -2, _second = -1, _version = -1;
    private long _nextBeat;

    public Vector2 Position => _at;
    public bool Dragging => _dragging;

    private static SystemStatus.MediaInfo? Media => App.Status.Media is { } m && (m.Title.Length > 0 || m.Artist.Length > 0) ? m : null;
    private static double Zoom => App.Settings.PlayerZoom;

    // ------------------------------------------------------------------ place

    public void MoveTo(Vector2 at)
    {
        _at = at;
        Panel.Scale = App.ScaleAt(at) * (float)Zoom;
        Arrange();
    }

    private void Arrange()
    {
        float s = Panel.Scale;
        int l = (int)MathF.Round(_at.X - Room * s), t = (int)MathF.Round(_at.Y - Room * s);
        Panel.SetBounds(new Native.RECT(l, t, l + (int)MathF.Ceiling((W + 2 * Room) * s), t + (int)MathF.Ceiling((HeadH + LyricsH + 2 * Room) * s)));
        Panel.SetGlass(new RectF(Room, Room, W, HeadH + LyricsH * _open.Value), 26);
        Panel.ZoomOrigin = new Vector2(Room + W / 2, Room + HeadH / 2);
    }

    /// <summary>Inside its monitor, all of it that shows.</summary>
    public void KeepInside()
    {
        float s = Panel.Scale, m = 10 * s;
        var on = App.MonitorAt(_at + new Vector2(W, HeadH) * s / 2);
        float w = W * s, h = (HeadH + LyricsH * _open.Target) * s;
        MoveTo(new Vector2(Math.Clamp(_at.X, on.Left + m, MathF.Max(on.Left + m, on.Right - m - w)), Math.Clamp(_at.Y, on.Top + m, MathF.Max(on.Top + m, on.Bottom - m - h))));
    }

    /// <summary>Taken hold of while the button is down already: pulled out of the sound panel.</summary>
    public void Grab(Native.POINT pt)
    {
        MoveTo(new Vector2(pt.X, pt.Y));
        MoveTo(new Vector2(pt.X, pt.Y) - new Vector2(Pad + Art / 2, Pad + Art / 2) * Panel.Scale);
        _pressAt = pt;
        _pressPos = _at;
        _down = _dragging = _hover = true;
        Panel.CaptureMouse();
    }

    // ------------------------------------------------------------------ parts

    private RectF ArtRect => new(Room + Pad, Room + Pad, Art, Art);
    private float TextX => ArtRect.Right + 14;
    private RectF CloseRect => new(Room + W - 34, Room + 11, 24, 24);
    private RectF PrevRect => new(TextX - 5, Room + 71, 36, 36);
    private RectF PlayRect => new(PrevRect.Right + 5, Room + 68, 42, 42);
    private RectF NextRect => new(PlayRect.Right + 5, Room + 71, 36, 36);
    private RectF LyricsRect => new(Room + W - Pad - 34, Room + 72, 34, 34);
    private RectF SeekRect => new(Room + Pad + 40, Room + HeadH - 34, W - 2 * Pad - 80, 18);
    private RectF Words => new(Room + 14, Room + HeadH + 2, W - 28, LyricsH - 14);

    public override bool Update(float dt)
    {
        var m = Media;
        bool moving = _dragging;
        _open.Target = App.Settings.Lyrics ? 1 : 0;
        if (_open.Step(dt)) { moving = true; Arrange(); }
        _buttons.Target = _hover || _dragging ? 1 : 0;
        moving |= _buttons.Step(dt);
        if (App.Status.Version != _version) { _version = App.Status.Version; Invalidate(); }

        if (m is not null)
        {
            string track = m.Artist + "\n" + m.Title;
            if (track != _track) { _track = track; _song = null; _looking = true; _now = -2; Invalidate(); }
            if (App.Settings.Lyrics && _looking && SongLyrics.TryGet(m, out var song))
            {
                _looking = false;
                _song = song;
                _now = -2;
                _line.Snap(Math.Max(0, song?.At(m.Seconds) ?? 0));
                Invalidate();
            }
            if (_song is { Lines.Count: > 0 })
            {
                int now = _song.At(m.Seconds + 0.15); // a breath early: reading takes a moment
                if (now != _now) { _now = now; Invalidate(); }
                _line.Target = Math.Max(0, now);
                if (App.Settings.Lyrics) moving |= _line.Step(dt);
            }
            int sec = (int)m.Seconds;
            if (sec != _second) { _second = sec; Invalidate(); }
        }
        Glow(m);
        return moving;
    }

    /// <summary>The cover's colours in the glass, moving with the music if the dock does too.</summary>
    private void Glow(SystemStatus.MediaInfo? m)
    {
        var fx = Fx;
        fx.Glows.Clear();
        if (m is not { Colors.Length: 3 }) return;
        bool beat = App.Settings.AlbumColors && m.Playing;
        float b = beat ? Spectrum.Bass : 0;
        float h = HeadH + LyricsH * _open.Value;
        fx.Glows.Add((new Vector2(Room + 40, Room + 50), 150 + 40 * b, 1.1f + 0.9f * b, m.Colors[0]));
        fx.Glows.Add((new Vector2(Room + W - 30, Room + h * 0.35f), 140 + 30 * b, 0.9f + 0.5f * b, m.Colors[1]));
        fx.Glows.Add((new Vector2(Room + W * 0.45f, Room + h), 150, 0.9f, m.Colors[2]));
        long t = Environment.TickCount64;
        if (beat && t >= _nextBeat) { _nextBeat = t + 33; Invalidate(); }
    }

    // ------------------------------------------------------------------ drawing

    public override void Draw(DrawContext dc)
    {
        var m = Media;
        var art = ArtRect;
        Ui.Stain(dc, Panel.Glass, 26, m?.Colors, 0.54f);
        dc.Glow(art, 16, new Color4(0, 0, 0, 0.35f), 9, 5, 3);
        Ui.Cover(dc, art, 16, m?.Cover ?? m?.Art, 30);
        float tw = CloseRect.X - 6 - TextX;
        if (m is null)
        {
            dc.Text(L.T("music.none"), new RectF(TextX, Room + 16, tw, 44), 14.5f, dc.InkColor(0.8f), weight: FontWeight.SemiBold, wrap: true);
        }
        else
        {
            dc.Text(m.Title, new RectF(TextX, Room + 17, tw, 24), 15.5f, dc.InkColor(0.98f), weight: FontWeight.SemiBold);
            dc.Text(m.Artist, new RectF(TextX, Room + 41, W - Pad - (TextX - Room), 20), 12.5f, dc.InkColor(0.66f));
        }
        if (_buttons.Value > 0.02f) Ui.Disc(dc, CloseRect, Glyphs.Close, 0, 9, Over(CloseRect), _pressed == "close");

        Ui.RoundButton(dc, PrevRect, Glyphs.Previous, 13, Over(PrevRect), _pressed == "prev");
        Ui.LightButton(dc, PlayRect, m is { Playing: true } ? Glyphs.Pause : Glyphs.Play, 15, Over(PlayRect), _pressed == "play");
        Ui.RoundButton(dc, NextRect, Glyphs.Next, 13, Over(NextRect), _pressed == "next");
        Ui.Disc(dc, LyricsRect, Glyphs.Lyrics, _open.Value, 13, Over(LyricsRect), _pressed == "lyrics");

        if (m is { Duration: > 1 })
        {
            float p = _seek ?? m.Progress;
            var sk = SeekRect;
            bool over = Over(sk.Inflate(0, 5)) || _seek is not null;
            float th = over ? 5 : 4;
            var bar = new RectF(sk.X, sk.CenterY - th / 2, sk.W, th);
            dc.FillRound(bar, th / 2, dc.InkColor(0.18f));
            dc.FillRound(bar with { W = MathF.Max(th, bar.W * p) }, th / 2, dc.InkColor(0.92f));
            if (over && App.Status.CanSeek) dc.FillCircle(new Vector2(bar.X + bar.W * p, bar.CenterY), 6.5f, new Color4(1, 1, 1, 1));
            dc.Text(Countdown.Format((int)(p * m.Duration)), new RectF(Room + Pad - 4, sk.Y, 38, sk.H), 11, dc.InkColor(0.6f), HAlign.Center);
            dc.Text(Countdown.Format((int)m.Duration), new RectF(sk.Right + 4, sk.Y, 40, sk.H), 11, dc.InkColor(0.6f), HAlign.Center);
        }
        if (_open.Value > 0.02f) DrawWords(dc, m);
    }

    private void DrawWords(DrawContext dc, SystemStatus.MediaInfo? m)
    {
        var area = Words;
        var glass = Panel.Glass;
        dc.PushClip(area with { H = MathF.Max(0, MathF.Min(area.H, glass.Bottom - 12 - area.Y)) });
        if (m is null || _song is not { Lines.Count: > 0 } song)
        {
            dc.Text(m is null ? "" : _looking ? L.T("lyrics.looking") : L.T("lyrics.none"), area, 13, dc.InkColor(0.5f), HAlign.Center);
        }
        else
        {
            float mid = area.CenterY - 6;
            int from = Math.Max(0, (int)_line.Value - 4), to = Math.Min(song.Lines.Count - 1, (int)_line.Value + 5);
            for (int i = from; i <= to; i++)
            {
                float d = i - _line.Value, y = mid + d * LineH;
                float near = Math.Clamp(1 - MathF.Abs(d), 0, 1); // 1 on the line being sung
                float fade = Math.Clamp(1.15f - MathF.Abs(y - mid) / (area.H * 0.52f), 0, 1);
                if (fade <= 0) continue;
                string t = song.Lines[i].Text.Length == 0 ? "♪" : song.Lines[i].Text;
                float w = Ui.Measure(t, 16, FontWeight.SemiBold), size = MathF.Floor(Math.Clamp(16 * (area.W - 8) / MathF.Max(1, w), 11, 16) * 2) / 2;
                bool over = _hover && !_dragging && i != _now && App.Status.CanSeek && LineRect(i).Contains(_mouse) && area.Contains(_mouse);
                dc.Text(t, new RectF(area.X, y - LineH / 2, area.W, LineH), size, dc.InkColor((0.42f + 0.56f * (_now < 0 ? 0 : near) + (over ? 0.2f : 0)) * fade), HAlign.Center, FontWeight.SemiBold);
            }
        }
        dc.PopClip();
    }

    private RectF LineRect(int i) => new(Words.X, Words.CenterY - 6 + (i - _line.Value) * LineH - LineH / 2, Words.W, LineH);

    // ------------------------------------------------------------------ mouse

    private bool Over(RectF r) => _hover && !_dragging && r.Contains(_mouse);

    private string? Hit(Vector2 p)
    {
        if (CloseRect.Inflate(4).Contains(p)) return "close";
        if (PrevRect.Contains(p)) return "prev";
        if (PlayRect.Contains(p)) return "play";
        if (NextRect.Contains(p)) return "next";
        if (LyricsRect.Contains(p)) return "lyrics";
        return null;
    }

    public override void OnMouseMove(Vector2 p)
    {
        _mouse = p;
        _hover = true;
        if (_seek is not null) _seek = Math.Clamp((p.X - SeekRect.X) / SeekRect.W, 0, 1);
        if (_down)
        {
            // By the position on screen: the window under the pointer is moving along.
            Native.GetCursorPos(out var at);
            int dx = at.X - _pressAt.X, dy = at.Y - _pressAt.Y;
            if (!_dragging && dx * dx + dy * dy > 25) _dragging = true;
            if (_dragging)
            {
                _at = _pressPos + new Vector2(dx, dy);
                Arrange();
            }
        }
        Invalidate();
    }

    public override void OnMouseLeave()
    {
        if (_down || _seek is not null) return;
        _hover = false;
        _mouse = new(-1000, -1000);
        Invalidate();
    }

    public override void OnMouseDown(Vector2 p, MouseButton button)
    {
        if (button != MouseButton.Left) return;
        _mouse = p;
        _pressed = Hit(p);
        if (_pressed is null && Media is { Duration: > 1 } && App.Status.CanSeek && SeekRect.Inflate(4, 6).Contains(p)) _seek = Math.Clamp((p.X - SeekRect.X) / SeekRect.W, 0, 1);
        else if (_pressed is null)
        {
            Native.GetCursorPos(out _pressAt);
            _pressPos = _at;
            _down = true;
        }
        Panel.CaptureMouse();
        Invalidate();
    }

    public override void OnMouseUp(Vector2 p, MouseButton button)
    {
        if (button == MouseButton.Right) { App.ShowPlayerMenu(Panel.ToScreen(p)); return; }
        if (button != MouseButton.Left) return;
        string? pressed = _pressed;
        bool dragged = _dragging, down = _down;
        float? seek = _seek;
        _pressed = null;
        _seek = null;
        _down = _dragging = false;
        Panel.ReleaseMouse();
        Invalidate();
        if (seek is { } to) { App.Status.SeekMedia(to); return; }
        if (dragged)
        {
            KeepInside();
            App.SavePlayer();
            return;
        }
        if (pressed is not null)
        {
            if (Hit(p) != pressed) return;
            if (pressed == "close") App.Post(App.ClosePlayer);
            else if (pressed == "lyrics")
            {
                App.Settings.Lyrics = !App.Settings.Lyrics;
                App.SaveSettings();
                _open.Target = App.Settings.Lyrics ? 1 : 0;
                KeepInside();
            }
            else App.Status.MediaCommand(pressed);
            return;
        }
        // A click on a line of the song goes there.
        if (!down || !App.Settings.Lyrics || _song is null || !Words.Contains(p) || Media is not { Duration: > 1 } m || !App.Status.CanSeek) return;
        for (int i = 0; i < _song.Lines.Count; i++)
            if (LineRect(i).Contains(p)) { App.Status.SeekMedia((_song.Lines[i].At + 0.05) / m.Duration); return; }
    }

    public override void OnMouseWheel(Vector2 p, float notches)
    {
        if (_down) return;
        var under = _at + (p - new Vector2(Room, Room)) * Panel.Scale; // stays under the pointer
        App.Settings.PlayerZoom = Math.Clamp(Zoom * MathF.Pow(1.06f, notches), 0.7, 1.8);
        MoveTo(_at);
        _at = under - (p - new Vector2(Room, Room)) * Panel.Scale;
        KeepInside();
        App.SavePlayer();
    }

    public override void OnHidden() { _down = _dragging = _hover = false; _seek = null; }
}
