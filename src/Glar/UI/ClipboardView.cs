using System.Numerics;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace Glar;

/// <summary>What was copied lately: click (or Enter) puts it where you were typing.</summary>
internal sealed class ClipboardView : PopupView
{
    private const float Wd = 420, Pad = 16, SearchH = 44, FootH = 44, Gap = 6;
    private string _query = "";
    private List<Clip> _list = new();
    private int _version = -1, _selected;
    private string _listed = "\0";
    private Smooth _scroll = new(0, 18);
    private string? _pressed;
    private float _caret;
    private bool _caretOn = true;

    public override float CornerRadius => 28;
    private static bool On => App.Settings.ClipboardHistory;

    public override Vector2 Measure()
    {
        if (!On) return new(Wd, 210);
        float list = _list.Count == 0 ? 90 : _list.Sum(RowH) + (_list.Count - 1) * Gap;
        return new(Wd, Math.Clamp(Pad + SearchH + 10 + list + FootH, 240, Math.Clamp(App.SpaceAboveDock, 260, 600)));
    }

    private static float RowH(Clip c) => c.Picture is not null ? 104 : c.Text is { } t && (t.Contains('\n') || t.Length > 52) ? 64 : 50;

    private RectF SearchRect => new(G.X + Pad, G.Y + Pad, G.W - 2 * Pad, SearchH);
    private RectF ListRect => new(G.X + 6, SearchRect.Bottom + 10, G.W - 12, G.Bottom - FootH - SearchRect.Bottom - 10);
    private RectF ClearRect => new(G.Right - Pad - 110, G.Bottom - FootH + 7, 110, 30);
    private RectF TurnOnRect => new(G.X + Pad + 6, G.Bottom - 62, 150, 38);
    private float MaxScroll => MathF.Max(0, _list.Sum(RowH) + Math.Max(0, _list.Count - 1) * Gap + 4 - ListRect.H);

    private RectF Row(int i)
    {
        float y = ListRect.Y + 2 - _scroll.Value;
        for (int k = 0; k < i; k++) y += RowH(_list[k]) + Gap;
        return new RectF(G.X + Pad, y, G.W - 2 * Pad, RowH(_list[i]));
    }
    private static RectF PinRect(RectF r) => new(r.Right - 62, r.Y + 11, 26, 26);
    private static RectF TrashRect(RectF r) => new(r.Right - 33, r.Y + 11, 26, 26);

    public void Reset()
    {
        _query = "";
        _listed = "\0";
        _selected = 0;
        _scroll.Snap(0);
        Sync();
    }

    private void Sync()
    {
        int v = ClipHistory.Version;
        if (v == _version && _listed == _query) return;
        bool typed = _listed != _query;
        _version = v;
        _listed = _query;
        string q = Ui.Fold(_query.Trim());
        var all = ClipHistory.Clips.Where(c => q.Length == 0 || c.Folded.Contains(q, StringComparison.Ordinal));
        _list = all.OrderByDescending(c => c.Pinned).ToList(); // a stable sort: the newest stay first
        _selected = typed ? 0 : Math.Clamp(_selected, 0, Math.Max(0, _list.Count - 1));
        if (typed) _scroll.Target = 0;
        Invalidate();
    }

    public override bool Update(float dt)
    {
        if (On) Sync();
        _caret += dt;
        if (_caret > 0.53f) { _caret = 0; _caretOn = !_caretOn; Invalidate(); }
        _scroll.Target = Math.Clamp(_scroll.Target, 0, MaxScroll);
        return _scroll.Step(dt);
    }

    public override void Draw(DrawContext dc)
    {
        if (!On)
        {
            Ui.Disc(dc, new RectF(G.X + Pad + 6, G.Y + 22, 40, 40), Glyphs.Clipboard, 0, 16);
            dc.Text(L.T("clip"), new RectF(G.X + Pad + 58, G.Y + 22, G.W - 90, 40), 17, dc.InkColor(0.97f), weight: FontWeight.SemiBold);
            dc.Text(L.T("clip.about"), new RectF(G.X + Pad + 6, G.Y + 72, G.W - 2 * Pad - 12, 68), 13, dc.InkColor(0.75f), wrap: true);
            Ui.Button(dc, TurnOnRect, null, L.T("turn.on"), Hover(TurnOnRect), accent: true, radius: 19);
            return;
        }
        var sr = SearchRect;
        Ui.Inset(dc, sr, sr.H / 2, _query.Length > 0);
        dc.Glyph(Glyphs.Search, new RectF(sr.X + 8, sr.Y, 36, sr.H), 14, _query.Length > 0 ? Ui.AccentInk : dc.InkColor(0.6f));
        var tr = new RectF(sr.X + 46, sr.Y, sr.W - 60, sr.H);
        dc.Text(_query.Length > 0 ? _query : L.T("clip.search"), tr, 14, dc.InkColor(_query.Length > 0 ? 0.95f : 0.45f));
        if (_caretOn) dc.FillRect(new RectF(tr.X + (_query.Length > 0 ? MathF.Min(dc.MeasureText(_query, 14), tr.W - 4) + 1 : 0), sr.CenterY - 9, 1.5f, 18), dc.InkColor(0.85f));

        var lr = ListRect;
        if (_list.Count == 0) dc.Text(L.T(_query.Length > 0 ? "no.results" : "clip.none"), lr, 13, dc.InkColor(0.55f), HAlign.Center);
        dc.PushClip(lr);
        for (int i = 0; i < _list.Count; i++)
        {
            var r = Row(i);
            if (r.Bottom < lr.Y || r.Y > lr.Bottom) continue;
            var c = _list[i];
            bool over = Hover(r) && lr.Contains(Mouse), sel = i == _selected;
            if (over || sel)
            {
                Ui.Raised(dc, r, 16, over ? 1 : 0.8f, over, _pressed == "row" + i);
                if (sel) dc.StrokeRound(r.Inflate(-0.5f), 16, Ui.WithAlpha(Ui.Accent, 0.65f), 1.2f);
            }
            float right = over || c.Pinned ? r.Right - 70 : r.Right - 12;
            var from = c.From is null ? null : App.Icons.Get(c.From, 32);
            var lead = new RectF(r.X + 13, r.Y + 13, 24, 24);
            if (c.Files is { } files)
            {
                if (App.Icons.Get(files[0], 32) is { } fi) dc.Image(fi, lead);
                string name = Path.GetFileName(files[0].TrimEnd('\\'));
                dc.Text(files.Length == 1 ? name : L.T("clip.files", name, files.Length - 1), new RectF(r.X + 50, r.Y, right - r.X - 50, r.H), 13, dc.InkColor(0.94f), weight: FontWeight.Medium);
            }
            else if (c.Picture is { } pic)
            {
                float h = r.H - 20, w = MathF.Min(h * pic.Width / pic.Height, r.W - 170);
                h = MathF.Min(h, w * pic.Height / pic.Width);
                dc.ImageRound(pic, new RectF(r.X + 50, r.CenterY - h / 2, w, h), 8);
                if (from is not null) dc.Image(from, lead); else dc.Glyph(Pictures.Glyph, lead, 15, dc.InkColor(0.7f));
                if (!over && !c.Pinned) dc.Text($"{c.Width} × {c.Height}", new RectF(r.Right - 104, r.Bottom - 28, 92, 18), 11, dc.InkColor(0.5f), HAlign.Right);
            }
            else
            {
                if (from is not null) dc.Image(from, lead); else dc.Glyph(Glyphs.Document, lead, 14, dc.InkColor(0.7f));
                dc.Text(Shown(c.Text!), new RectF(r.X + 50, r.Y + 6, right - r.X - 50, r.H - 12), 13, dc.InkColor(0.94f), wrap: RowH(c) > 50);
            }
            if (over || c.Pinned)
            {
                var p = PinRect(r);
                Ui.Disc(dc, p, c.Pinned ? Glyphs.Unpin : Glyphs.Pin, c.Pinned ? 1 : 0, 11, Hover(p));
            }
            if (over) Ui.Disc(dc, TrashRect(r), Glyphs.Trash, 0, 11, Hover(TrashRect(r)));
        }
        dc.PopClip();
        Ui.Divider(dc, G.X + Pad, G.Right - Pad, G.Bottom - FootH);
        dc.Text(L.T("clip.foot"), new RectF(G.X + Pad + 6, G.Bottom - FootH, G.W - 160, FootH), 11.5f, dc.InkColor(0.5f));
        Ui.HoverFill(dc, ClearRect, 15, Hover(ClearRect), _pressed == "clear");
        dc.Text(L.T("clip.clear"), ClearRect, 12, dc.InkColor(Hover(ClearRect) ? 0.95f : 0.7f), HAlign.Center, FontWeight.Medium);
    }

    /// <summary>The first lines, without the indentation and empty lines of code.</summary>
    private static string Shown(string t)
    {
        var lines = (t.Length > 600 ? t[..600] : t).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);
        return string.Join('\n', lines.Take(2));
    }

    private string? Hit(Vector2 p)
    {
        if (!On) return TurnOnRect.Contains(p) ? "on" : null;
        if (ClearRect.Contains(p)) return "clear";
        if (!ListRect.Contains(p)) return null;
        for (int i = 0; i < _list.Count; i++)
        {
            var r = Row(i);
            if (!r.Contains(p)) continue;
            return (PinRect(r).Contains(p) ? "pin" : TrashRect(r).Contains(p) ? "del" : "row") + i;
        }
        return null;
    }

    public override void OnMouseDown(Vector2 p, MouseButton button) { _pressed = Hit(p); Invalidate(); }

    public override void OnMouseUp(Vector2 p, MouseButton button)
    {
        string? hit = Hit(p);
        bool same = hit is not null && hit == _pressed;
        _pressed = null;
        Invalidate();
        if (!same) return;
        if (hit == "on")
        {
            App.Settings.ClipboardHistory = true;
            App.ApplySettings();
            App.SaveSettings();
            return;
        }
        if (hit == "clear") { ClipHistory.Clear(); return; }
        var c = _list[int.Parse(hit![3..])];
        if (hit.StartsWith("pin")) ClipHistory.TogglePin(c);
        else if (hit.StartsWith("del")) ClipHistory.Remove(c);
        else App.PasteClip(c);
    }

    public override void OnMouseWheel(Vector2 p, float notches)
    {
        _scroll.Target = Math.Clamp(_scroll.Target - notches * 90, 0, MaxScroll);
        Invalidate();
    }

    public override void OnChar(char c)
    {
        if (!On || char.IsControl(c)) return;
        _query += c;
        Invalidate();
    }

    public override void OnKeyDown(int vk)
    {
        switch (vk)
        {
            case Native.VK_ESCAPE: App.ClosePopups(); return;
            case Native.VK_BACK when _query.Length > 0: _query = _query[..^1]; break;
            case Native.VK_DOWN: _selected = Math.Min(_selected + 1, _list.Count - 1); Reveal(); break;
            case Native.VK_UP: _selected = Math.Max(_selected - 1, 0); Reveal(); break;
            case Native.VK_DELETE when _selected < _list.Count: ClipHistory.Remove(_list[_selected]); break;
            case Native.VK_RETURN when _selected < _list.Count && _selected >= 0: App.PasteClip(_list[_selected]); return;
        }
        Invalidate();
    }

    private void Reveal()
    {
        if (_selected < 0 || _selected >= _list.Count) return;
        var r = Row(_selected);
        float top = r.Y + _scroll.Value - _scroll.Target, bottom = top + r.H;
        if (top < ListRect.Y) _scroll.Target -= ListRect.Y - top + 4;
        else if (bottom > ListRect.Bottom) _scroll.Target += bottom - ListRect.Bottom + 4;
    }

    public override void OnDeactivated() => App.PopupDeactivated();
}
