using System.Numerics;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace Glar;

/// <summary>
/// The notch: a drop of glass hanging from the top of the screen while there is something to
/// see: the song playing, a timer running, a notification. Point at it and it opens.
/// </summary>
internal sealed class NotchView : PopupView
{
    private const float SmallH = 34, OpenW = 372, MediaH = 92, TimerH = 42, ChipH = 48, NoteH = 74;
    /// <summary>How much of it is above the edge of the screen, so only its lower corners show round.</summary>
    public const float Tuck = 16;
    public bool Tucked;
    public override float? OwnInk => 0;
    public override bool TakesAlbum => false;

    public Toasts.Note? Note;
    private long _noteUntil, _openAt, _closeAt, _peekUntil, _nextBeat;
    private bool _open;
    private string _track = "";
    private string? _pressed;
    private float? _seek;
    private int _version = -1, _second = -1;

    private float Top => Tucked ? Tuck : 0;
    /// <summary>What is playing, if the notch is on (a timer shows without that).</summary>
    public static SystemStatus.MediaInfo? Media => App.Settings.Notch && App.Status.Media is { } m && (m.Title.Length > 0 || m.Artist.Length > 0) ? m : null;
    private static Countdown? Next => Countdowns.All.OrderByDescending(c => c.Done).ThenBy(c => c.Seconds).FirstOrDefault();
    private static bool Ringing => Countdowns.All.Any(c => c.Done);
    private bool Peek => Environment.TickCount64 < _peekUntil && Media is not null;
    public bool Busy => _open || Note is not null || MouseInside;

    public override float CornerRadius => Math.Clamp((PlacedSize.Y - Top) / 2, 15, 26);

    public override Vector2 Measure()
    {
        if (Note is not null) return new(OpenW, Top + NoteH);
        if (_open || Ringing) return new(OpenW, Top + 6 + (Media is null || Ringing && !_open ? 0 : MediaH) + Countdowns.All.Count * TimerH + (_open ? ChipH : 4) + 4);
        float w = 28;
        if (Media is { } m) w += 24 + 10 + 27 + (Peek ? MathF.Min(230, Ui.Measure(Line(m), 12.5f, FontWeight.SemiBold)) + 12 : 0);
        if (Next is { } t) w += (Media is null ? 0 : 14) + 18 + 7 + Ui.Measure(new string(t.Text.Select(c => char.IsDigit(c) ? '0' : c).ToArray()), 13, FontWeight.SemiBold) + 2;
        return new(MathF.Max(w, 60), Top + SmallH);
    }

    private static string Line(SystemStatus.MediaInfo m) => m.Artist.Length > 0 ? $"{m.Title} · {m.Artist}" : m.Title;

    public void Show(Toasts.Note note)
    {
        Note = note;
        _noteUntil = Environment.TickCount64 + 5200;
        Invalidate();
    }

    private void CloseNote()
    {
        Note = null;
        Invalidate();
    }

    // ------------------------------------------------------------------ parts

    private RectF MediaRect => new(G.X, G.Y + Top + 6, G.W, MediaH);
    private RectF ArtRect => new(G.X + 16, MediaRect.Y + 10, 68, 68);
    private RectF PlayRect => new(G.Right - 16 - 36 - 38, ArtRect.Y + 1, 38, 38);
    private RectF NextRect => new(PlayRect.Right + 2, PlayRect.Y + 2, 34, 34);
    private RectF PrevRect => new(PlayRect.X - 36, PlayRect.Y + 2, 34, 34);
    private RectF SeekRect => new(ArtRect.Right + 14, ArtRect.Bottom - 16, G.Right - 20 - ArtRect.Right - 14, 14);
    private float TimersTop => G.Y + Top + 6 + (Media is null || Ringing && !_open ? 0 : MediaH);
    private RectF TimerRow(int i) => new(G.X + 10, TimersTop + i * TimerH, G.W - 20, TimerH - 4);
    private static RectF StopRect(RectF r) => new(r.Right - 34, r.CenterY - 14, 28, 28);
    private static RectF PauseRect(RectF r) => new(r.Right - 66, r.CenterY - 14, 28, 28);
    private RectF Chip(int i)
    {
        float w = (G.W - 32 - 34) / Countdowns.Usual.Length;
        return new RectF(G.X + 16 + 34 + i * w, TimersTop + Countdowns.All.Count * TimerH + 8, w - 6, 30);
    }

    // ------------------------------------------------------------------ every frame

    public override bool Update(float dt)
    {
        long t = Environment.TickCount64;
        if (Note is not null && t >= _noteUntil) { if (MouseInside) _noteUntil = t + 800; else CloseNote(); }
        if (Ringing) { _open = false; _openAt = 0; } // it stays put under the pointer that comes to dismiss it
        else if (MouseInside && !_open && Note is null)
        {
            if (_openAt == 0) _openAt = t + 110; // just passing by doesn't open it
            else if (t >= _openAt) { _open = true; _closeAt = 0; Invalidate(); }
        }
        else if (!MouseInside)
        {
            _openAt = 0;
            if (_open && _seek is null)
            {
                if (_closeAt == 0) _closeAt = t + 380;
                else if (t >= _closeAt) { _open = false; _closeAt = 0; Invalidate(); }
            }
        }
        else _closeAt = 0;

        if (App.Status.Version != _version) { _version = App.Status.Version; Invalidate(); }
        var m = Media;
        string track = m is null ? "" : m.Title + "\n" + m.Artist;
        if (track != _track)
        {
            if (m is { Playing: true }) _peekUntil = t + 3600; // a new song says its name
            _track = track;
        }
        else if (_peekUntil != 0 && t >= _peekUntil) { _peekUntil = 0; Invalidate(); }
        int sec = Environment.TickCount / (Ringing ? 500 : 1000);
        if (sec != _second && (m is { Playing: true } || Countdowns.All.Count > 0)) { _second = sec; Invalidate(); }
        Fx.Glows.Clear();
        if (m is { Colors.Length: 3 } && Note is null)
        {
            Fx.Glows.Add((new Vector2(G.X + 20, G.Y + G.H * 0.5f), _open ? 130 : 46, 1f, m.Colors[0]));
            Fx.Glows.Add((new Vector2(G.Right - 20, G.Y + G.H * 0.6f), _open ? 120 : 46, 0.8f, m.Colors[1]));
        }
        if (m is { Playing: true } && t >= _nextBeat) { _nextBeat = t + 33; Invalidate(); }
        return false;
    }

    public override void Draw(DrawContext dc)
    {
        var m = Media;
        Ui.Stain(dc, G, CornerRadius, Note is null ? m?.Colors : null, 0.58f);
        if (Note is { } note) { DrawNote(dc, note); return; }
        if (!_open && !Ringing)
        {
            float x = G.X + 14, cy = G.Y + Top + (G.H - Top) / 2;
            if (m is not null)
            {
                var art = new RectF(x, cy - 12, 24, 24);
                Ui.Cover(dc, art, 7, m.Art, 11);
                x = art.Right + 10;
                if (Peek)
                {
                    float w = MathF.Min(230, Ui.Measure(Line(m), 12.5f, FontWeight.SemiBold)) + 2;
                    dc.Text(Line(m), new RectF(x, cy - 12, w, 24), 12.5f, dc.InkColor(0.96f), weight: FontWeight.SemiBold);
                    x += w + 10;
                }
                Ui.Bars(dc, new RectF(x, cy - 9, 27, 18), 5, dc.InkColor(m.Playing ? 0.95f : 0.5f), m.Playing);
                x += 27 + 14;
            }
            if (Next is { } t)
            {
                Ring(dc, new Vector2(x + 9, cy), 7.5f, (float)(t.Seconds / t.Length), t.Paused);
                dc.Text(t.Text, new RectF(x + 25, cy - 12, 80, 24), 13, dc.InkColor(t.Paused ? 0.6f : 0.97f), weight: FontWeight.SemiBold);
            }
            return;
        }
        if (m is not null && _open) DrawMedia(dc, m);
        for (int i = 0; i < Countdowns.All.Count; i++)
        {
            var c = Countdowns.All[i];
            var r = TimerRow(i);
            if (c.Done)
            {
                bool lit = Environment.TickCount64 / 500 % 2 == 0;
                Ui.AccentSurface(dc, r, 16, lit ? 1 : 0.7f, Hover(r));
                dc.Glyph(Glyphs.Timer, new RectF(r.X + 8, r.Y, 30, r.H), 15, new Color4(1, 1, 1, 1));
                dc.Text($"{L.T("timer.done")} · {Countdown.Format(c.Length)}", new RectF(r.X + 44, r.Y, r.W - 90, r.H), 13.5f, new Color4(1, 1, 1, 1), weight: FontWeight.SemiBold);
                dc.Glyph(Glyphs.Close, StopRect(r), 10, new Color4(1, 1, 1, 0.9f));
                continue;
            }
            Ring(dc, new Vector2(r.X + 22, r.CenterY), 9.5f, (float)(c.Seconds / c.Length), c.Paused);
            dc.Text(c.Text, new RectF(r.X + 44, r.Y, 110, r.H), 17, dc.InkColor(c.Paused ? 0.6f : 0.97f), weight: FontWeight.SemiBold);
            dc.Text(Countdown.Format(c.Length), new RectF(r.X + 130, r.Y, r.W - 210, r.H), 12, dc.InkColor(0.5f), HAlign.Right);
            Ui.Disc(dc, PauseRect(r), c.Paused ? Glyphs.Play : Glyphs.Pause, 0, 10, Hover(PauseRect(r)), _pressed == "pause" + i);
            Ui.Disc(dc, StopRect(r), Glyphs.Close, 0, 9, Hover(StopRect(r)), _pressed == "stop" + i);
        }
        if (!_open) return;
        dc.Glyph(Glyphs.Timer, new RectF(G.X + 16, Chip(0).Y, 28, 30), 14, dc.InkColor(0.6f));
        for (int i = 0; i < Countdowns.Usual.Length; i++)
        {
            var r = Chip(i);
            Ui.Raised(dc, r, 15, 0.85f, Hover(r), _pressed == "chip" + i);
            dc.Text(L.T("timer.min", Countdowns.Usual[i]), r, 12, dc.InkColor(0.9f), HAlign.Center, FontWeight.Medium);
        }
    }

    private void DrawMedia(DrawContext dc, SystemStatus.MediaInfo m)
    {
        var art = ArtRect;
        Ui.Cover(dc, art, 14, m.Cover ?? m.Art, 24);
        if (Hover(art))
        {
            dc.FillRound(art, 14, new Color4(0, 0, 0, 0.42f));
            dc.Glyph(Glyphs.PopOut, art, 18, new Color4(1, 1, 1, 0.95f));
        }
        float x = art.Right + 14, w = PrevRect.X - 6 - x;
        dc.Text(m.Title, new RectF(x, art.Y - 1, w, 21), 14, dc.InkColor(0.97f), weight: FontWeight.SemiBold);
        dc.Text(m.Artist, new RectF(x, art.Y + 20, w, 18), 12, dc.InkColor(0.62f));
        Ui.RoundButton(dc, PrevRect, Glyphs.Previous, 12, Hover(PrevRect), _pressed == "prev");
        Ui.LightButton(dc, PlayRect, m.Playing ? Glyphs.Pause : Glyphs.Play, 14, Hover(PlayRect), _pressed == "play");
        Ui.RoundButton(dc, NextRect, Glyphs.Next, 12, Hover(NextRect), _pressed == "next");
        if (m.Duration <= 1) return;
        float p = _seek ?? m.Progress;
        var bar = new RectF(SeekRect.X, SeekRect.CenterY - 2, SeekRect.W, 4);
        dc.FillRound(bar, 2, dc.InkColor(0.18f));
        dc.FillRound(bar with { W = MathF.Max(4, bar.W * p) }, 2, dc.InkColor(0.92f));
        if ((Hover(SeekRect.Inflate(0, 5)) || _seek is not null) && App.Status.CanSeek) dc.FillCircle(new Vector2(bar.X + bar.W * p, bar.CenterY), 6, new Color4(1, 1, 1, 1));
    }

    private void DrawNote(DrawContext dc, Toasts.Note n)
    {
        float y = G.Y + Top;
        var app = App.Catalog.FindById(n.AppId);
        var box = new RectF(G.X + 18, y + 18, 38, 38);
        if (app is not null && (Pictures.Get(app.Id, 64) ?? App.Icons.Get(app.IconSource, 64)) is { } icon) dc.Image(icon, box);
        else Ui.Disc(dc, box, Glyphs.Bell, 1, 16);
        float x = box.Right + 14, w = G.Right - 40 - x;
        dc.Text(n.Title, new RectF(x, y + 13, w, 21), 13.5f, dc.InkColor(0.97f), weight: FontWeight.SemiBold);
        dc.Text(n.Body.Length > 0 ? n.Body : n.App, new RectF(x, y + 32, w, 35), 12, dc.InkColor(0.72f), wrap: true);
        var close = new RectF(G.Right - 36, y + 12, 24, 24);
        if (MouseInside) Ui.Disc(dc, close, Glyphs.Close, 0, 9, Hover(close));
    }

    /// <summary>How much of a timer is left, as a ring.</summary>
    private static void Ring(DrawContext dc, Vector2 c, float r, float left, bool paused)
    {
        dc.StrokeCircle(c, r, dc.InkColor(0.2f), 2.6f);
        int n = 40, on = (int)MathF.Ceiling(Math.Clamp(left, 0, 1) * n);
        var color = paused ? dc.InkColor(0.6f) : Ui.AccentInk;
        for (int i = 0; i < on; i++)
        {
            float a = -MathF.PI / 2 + i * 2 * MathF.PI / n, b = -MathF.PI / 2 + (i + 1.15f) * 2 * MathF.PI / n;
            dc.Line(c + new Vector2(MathF.Cos(a), MathF.Sin(a)) * r, c + new Vector2(MathF.Cos(b), MathF.Sin(b)) * r, color, 2.6f);
        }
    }

    // ------------------------------------------------------------------ mouse

    private string? Hit(Vector2 p)
    {
        if (Note is not null) return p.X > G.Right - 42 && p.Y < G.Y + Top + 42 ? "note.close" : "note";
        for (int i = 0; i < Countdowns.All.Count; i++)
        {
            var r = TimerRow(i);
            if (!(_open || Ringing) || !r.Contains(p)) continue;
            return Countdowns.All[i].Done || StopRect(r).Contains(p) ? "stop" + i : PauseRect(r).Contains(p) ? "pause" + i : null;
        }
        if (!_open) return null;
        for (int i = 0; i < Countdowns.Usual.Length; i++) if (Chip(i).Contains(p)) return "chip" + i;
        if (Media is null) return null;
        return ArtRect.Contains(p) ? "player" : PrevRect.Contains(p) ? "prev" : PlayRect.Contains(p) ? "play" : NextRect.Contains(p) ? "next" : null;
    }

    public override void OnMouseMove(Vector2 p)
    {
        base.OnMouseMove(p);
        if (_seek is not null) _seek = Math.Clamp((p.X - SeekRect.X) / SeekRect.W, 0, 1);
    }

    public override void OnMouseDown(Vector2 p, MouseButton button)
    {
        if (button != MouseButton.Left) return;
        _pressed = Hit(p);
        if (_pressed is null && _open && Media is { Duration: > 1 } && App.Status.CanSeek && SeekRect.Inflate(4, 6).Contains(p))
        {
            _seek = Math.Clamp((p.X - SeekRect.X) / SeekRect.W, 0, 1);
            Panel.CaptureMouse();
        }
        Invalidate();
    }

    public override void OnMouseUp(Vector2 p, MouseButton button)
    {
        if (button == MouseButton.Right) { App.ShowNotchMenu(Panel.ToScreen(p)); return; }
        if (_seek is { } to)
        {
            _seek = null;
            Panel.ReleaseMouse();
            App.Status.SeekMedia(to);
            return;
        }
        string? hit = Hit(p);
        bool same = hit is not null && hit == _pressed;
        _pressed = null;
        Invalidate();
        if (!same) return;
        int Index(string s) => hit![s.Length] - '0';
        if (hit == "note" || hit == "note.close")
        {
            var n = Note!;
            CloseNote();
            if (hit == "note") App.OpenNote(n);
        }
        else if (hit == "player") App.Post(() => App.OpenPlayer());
        else if (hit!.StartsWith("stop")) { if (Index("stop") < Countdowns.All.Count) Countdowns.All.RemoveAt(Index("stop")); }
        else if (hit.StartsWith("pause")) { if (Index("pause") < Countdowns.All.Count) Countdowns.Pause(Countdowns.All[Index("pause")]); }
        else if (hit.StartsWith("chip")) Countdowns.Start(Countdowns.Usual[Index("chip")] * 60);
        else App.Status.MediaCommand(hit);
    }

    public override void OnHidden()
    {
        base.OnHidden();
        _open = false;
        _openAt = _closeAt = 0;
        _seek = null;
    }
}
