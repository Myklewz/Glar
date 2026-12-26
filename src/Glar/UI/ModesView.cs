using System.Numerics;
using Vortice.DirectWrite;

namespace Glar;

/// <summary>Modes: click one and sound, notifications, dark mode, apps and so on change together. Click it again and everything goes back.</summary>
internal sealed class ModesView : PopupView
{
    private const float Wd = 400, Pad = 18, HeadH = 58, TileH = 66, Gap = 10, RowH = 46;
    private static readonly string[] GlyphChoice = ["\uE7B3", "\uE8B2", "\uE7FC", "\uE708", "\uE734", "\uE80F", "\uE821", "\uE8D6", "\uE706", "\uE716"];
    private static readonly string[] Rows = ["dark", "quiet", "night", "music", "volume", "bright"];

    private Mode? _edit;
    private string? _pressed, _drag;
    private bool _naming;

    public override float CornerRadius => 28;

    private static List<Mode> All => ModeSwitch.All;
    private static int ListRows => (All.Count + 2) / 2; // the last tile adds one

    public override Vector2 Measure() => _edit is null
        ? new(Wd, HeadH + ListRows * (TileH + Gap) - Gap + Pad)
        : new(Wd, HeadH + 50 + 46 + 8 + Rows.Length * RowH + 78 + 52);

    public void Reset() { _edit = null; _naming = false; _drag = null; }

    // ------------------------------------------------------------------ the list

    private RectF TileRect(int i)
    {
        float w = (G.W - 2 * Pad - Gap) / 2;
        return new RectF(G.X + Pad + i % 2 * (w + Gap), G.Y + HeadH + i / 2 * (TileH + Gap), w, TileH);
    }
    private static RectF PenRect(RectF r) => new(r.Right - 32, r.Y + 10, 24, r.H - 20);

    /// <summary>What a mode does, in a few words.</summary>
    private static string Sub(Mode m)
    {
        var l = new List<string>();
        if (m.Quiet == true) l.Add(L.T("dnd"));
        if (m.Dark is { } d) l.Add(L.T(d ? "mode.dark" : "mode.light"));
        if (m.Night == true) l.Add(L.T("nightlight"));
        if (m.Volume is { } v) l.Add($"{L.T("volume")} {v} %");
        if (m.Apps.Count > 0) l.Add(L.T("mode.apps", m.Apps.Count));
        return l.Count == 0 ? L.T("mode.empty") : string.Join(", ", l);
    }

    public override void Draw(DrawContext dc)
    {
        if (_edit is not null) { DrawEditor(dc, _edit); return; }
        dc.Text(L.T("modes"), new RectF(G.X + Pad + 2, G.Y + 14, 300, 30), 19, dc.InkColor(0.97f), weight: FontWeight.SemiBold);
        for (int i = 0; i <= All.Count; i++)
        {
            var r = TileRect(i);
            bool more = i == All.Count;
            bool hover = Hover(r), pen = !more && Hover(PenRect(r));
            Ui.Raised(dc, r, 20, more ? 0.5f : 0.9f, hover && !pen, _pressed == "mode" + i && hover);
            var disc = new RectF(r.X + 12, r.CenterY - 19, 38, 38);
            if (more)
            {
                Ui.Disc(dc, disc, Glyphs.Add, 0, 14);
                dc.Text(L.T("mode.new"), new RectF(disc.Right + 10, r.Y, r.W - 70, r.H), 13, dc.InkColor(0.8f), weight: FontWeight.SemiBold);
                continue;
            }
            var m = All[i];
            Ui.Disc(dc, disc, m.Glyph, Anim("on." + m.Id, App.Settings.ActiveMode == m.Id ? 1 : 0), 15);
            float tx = disc.Right + 10, tw = r.Right - (hover ? 36 : 10) - tx;
            dc.Text(m.Name, new RectF(tx, r.CenterY - 18, tw, 19), 13, dc.InkColor(0.96f), weight: FontWeight.SemiBold);
            dc.Text(Sub(m), new RectF(tx, r.CenterY + 1, tw, 17), 11, dc.InkColor(0.56f));
            if (!hover) continue;
            Ui.HoverFill(dc, PenRect(r), 8, pen, _pressed == "edit" + i);
            dc.Glyph(Glyphs.Edit, PenRect(r), 11, dc.InkColor(pen ? 0.95f : 0.6f));
        }
    }

    // ------------------------------------------------------------------ changing one

    private RectF BackRect => new(G.X + 12, G.Y + 13, 34, 34);
    private RectF NameRect => new(G.X + Pad, G.Y + HeadH, G.W - 2 * Pad, 40);
    private RectF GlyphRect(int i)
    {
        float w = (G.W - 2 * Pad) / GlyphChoice.Length;
        return new RectF(G.X + Pad + i * w + (w - 32) / 2, NameRect.Bottom + 12, 32, 32);
    }
    private RectF Row(int i) => new(G.X + Pad, NameRect.Bottom + 12 + 46 + i * RowH, G.W - 2 * Pad, RowH);
    private static RectF Control(RectF r) => new(r.Right - 218, r.CenterY - 17, 218, 34);
    private static RectF Track(RectF r) => new(r.Right - 206, r.CenterY - 12, 150, 24);
    private static RectF Leave(RectF r) => new(r.Right - 46, r.CenterY - 13, 46, 26);
    private float AppsTop => Row(Rows.Length).Y + 4;
    private RectF AppRect(int i) => new(G.X + Pad + i * 44, AppsTop + 28, 38, 38);
    private RectF DeleteRect => new(G.X + Pad, G.Bottom - 50, 130, 34);
    private RectF DoneRect => new(G.Right - Pad - 110, G.Bottom - 50, 110, 34);

    private static string[] Options(string row) => row switch
    {
        "dark" => [L.T("mode.keep"), L.T("mode.dark"), L.T("mode.light")],
        "music" => [L.T("mode.keep"), L.T("mode.play"), L.T("mode.pause")],
        _ => [L.T("mode.keep"), L.T("on"), L.T("off")],
    };
    private static string Label(string row) => row switch
    {
        "dark" => L.T("mode.colors"), "quiet" => L.T("dnd"), "night" => L.T("nightlight"), "music" => L.T("mode.music"), "volume" => L.T("volume"), _ => L.T("display"),
    };
    private static bool? Value(Mode m, string row) => row switch { "dark" => m.Dark, "quiet" => m.Quiet, "night" => m.Night, _ => m.Music };
    private static void Set(Mode m, string row, bool? v)
    {
        switch (row) { case "dark": m.Dark = v; break; case "quiet": m.Quiet = v; break; case "night": m.Night = v; break; default: m.Music = v; break; }
    }
    private static int? Level(Mode m, string row) => row == "volume" ? m.Volume : m.Brightness;
    private static void SetLevel(Mode m, string row, int? v) { if (row == "volume") m.Volume = v; else m.Brightness = v; }

    private void DrawEditor(DrawContext dc, Mode m)
    {
        Ui.RoundButton(dc, BackRect, Glyphs.ChevronLeft, 12, Hover(BackRect), _pressed == "back");
        dc.Text(L.T("mode.edit"), new RectF(G.X + 54, G.Y + 14, 300, 32), 17, dc.InkColor(0.97f), weight: FontWeight.SemiBold);
        Ui.Inset(dc, NameRect, 14, _naming);
        dc.Text(m.Name.Length > 0 ? m.Name : L.T("mode.name"), NameRect.Inflate(-14, 0), 14, dc.InkColor(m.Name.Length > 0 ? 0.96f : 0.45f), weight: FontWeight.Medium);
        if (_naming && Environment.TickCount / 530 % 2 == 0)
            dc.FillRect(new RectF(NameRect.X + 15 + (m.Name.Length > 0 ? MathF.Min(dc.MeasureText(m.Name, 14, FontWeight.Medium), NameRect.W - 34) : 0), NameRect.CenterY - 9, 1.5f, 18), dc.InkColor(0.85f));
        for (int i = 0; i < GlyphChoice.Length; i++)
            Ui.Disc(dc, GlyphRect(i), GlyphChoice[i], Anim("g" + i, m.Glyph == GlyphChoice[i] ? 1 : 0), 13, Hover(GlyphRect(i)));
        for (int i = 0; i < Rows.Length; i++)
        {
            string row = Rows[i];
            var r = Row(i);
            dc.Text(Label(row), new RectF(r.X + 2, r.Y, r.W - 230, r.H), 13, dc.InkColor(0.92f), weight: FontWeight.SemiBold);
            if (row is "volume" or "bright")
            {
                int? v = Level(m, row);
                if (v is { } n)
                {
                    Ui.Slider(dc, Track(r), n / 100f, Hover(Track(r).Inflate(6, 4)) || _drag == row);
                    Ui.HoverFill(dc, Leave(r), 9, Hover(Leave(r)));
                    dc.Text($"{n} %", Leave(r), 12, dc.InkColor(0.8f), HAlign.Center);
                }
                else Ui.Button(dc, Control(r), null, L.T("mode.keep.set"), Hover(Control(r)), radius: 12);
                continue;
            }
            int at = Value(m, row) is { } b ? b ? 1 : 2 : 0;
            Ui.Segments(dc, Control(r), Options(row), at, Anim("seg." + row, at, 18), Hover);
        }
        dc.Text(L.T("mode.open"), new RectF(G.X + Pad + 2, AppsTop, 300, 26), 13, dc.InkColor(0.92f), weight: FontWeight.SemiBold);
        for (int i = 0; i <= Math.Min(m.Apps.Count, 7); i++)
        {
            var r = AppRect(i);
            if (i == m.Apps.Count) { Ui.Disc(dc, r, Glyphs.Add, 0, 13, Hover(r)); break; }
            var icon = App.Catalog.FindById(m.Apps[i]) is { } app ? App.Icons.Get(app.IconSource, 64) : null;
            bool over = Hover(r);
            if (icon is not null) dc.Image(icon, r.Inflate(-2), over ? 0.35f : 1);
            if (over) dc.Glyph(Glyphs.Close, r, 13, dc.InkColor(0.95f));
        }
        Ui.HoverFill(dc, DeleteRect, 17, Hover(DeleteRect));
        dc.Text(L.T("mode.delete"), DeleteRect, 12.5f, dc.InkColor(Hover(DeleteRect) ? 0.95f : 0.6f), HAlign.Center, FontWeight.Medium);
        Ui.Button(dc, DoneRect, null, L.T("done"), Hover(DoneRect), accent: true, radius: 17);
    }

    public override bool Update(float dt)
    {
        if (_naming) Invalidate();
        return false;
    }

    // ------------------------------------------------------------------ input

    private string? Hit(Vector2 p)
    {
        if (_edit is not { } m)
        {
            for (int i = 0; i <= All.Count; i++)
                if (TileRect(i).Contains(p)) return i < All.Count && PenRect(TileRect(i)).Contains(p) ? "edit" + i : "mode" + i;
            return null;
        }
        if (BackRect.Contains(p) || DoneRect.Contains(p)) return "back";
        if (DeleteRect.Contains(p)) return "delete";
        if (NameRect.Contains(p)) return "name";
        for (int i = 0; i < GlyphChoice.Length; i++) if (GlyphRect(i).Contains(p)) return "glyph" + i;
        for (int i = 0; i <= Math.Min(m.Apps.Count, 7); i++) if (AppRect(i).Contains(p)) return "app" + i;
        for (int i = 0; i < Rows.Length; i++)
        {
            var r = Row(i);
            if (!r.Contains(p)) continue;
            if (Rows[i] is "volume" or "bright") return Level(m, Rows[i]) is null ? Control(r).Contains(p) ? "level" + i : null : Leave(r).Contains(p) ? "keep" + i : null;
            for (int k = 0; k < 3; k++) if (Ui.Segment(Control(r), k, 3).Contains(p)) return $"seg{i}{k}";
        }
        return null;
    }

    public override void OnMouseDown(Vector2 p, MouseButton button)
    {
        if (_edit is { } m)
            for (int i = 0; i < Rows.Length; i++)
                if (Rows[i] is "volume" or "bright" && Level(m, Rows[i]) is not null && Track(Row(i)).Inflate(8, 6).Contains(p))
                {
                    _drag = Rows[i];
                    Panel.CaptureMouse();
                    DragTo(p);
                    return;
                }
        _pressed = Hit(p);
        Invalidate();
    }

    public override void OnMouseMove(Vector2 p)
    {
        base.OnMouseMove(p);
        if (_drag is not null) DragTo(p);
    }

    private void DragTo(Vector2 p)
    {
        if (_edit is null) return;
        var t = Track(Row(Array.IndexOf(Rows, _drag)));
        SetLevel(_edit, _drag!, (int)Math.Round(Math.Clamp((p.X - t.X) / t.W, 0, 1) * 100));
        Invalidate();
    }

    public override void OnMouseUp(Vector2 p, MouseButton button)
    {
        if (_drag is not null)
        {
            _drag = null;
            Panel.ReleaseMouse();
            App.SaveSettings();
            return;
        }
        string? hit = Hit(p);
        bool same = hit is not null && hit == _pressed;
        _pressed = null;
        _naming = same && hit == "name";
        Invalidate();
        if (!same) return;
        if (_edit is not { } m)
        {
            int i = int.Parse(hit![4..]);
            if (i == All.Count)
            {
                All.Add(_edit = new Mode());
                _naming = true;
                App.SaveSettings();
            }
            else if (hit.StartsWith("edit") || button == MouseButton.Right) _edit = All[i];
            else
            {
                App.ClosePopups(); // the confirmation takes its place
                ModeSwitch.Toggle(All[i]);
            }
            return;
        }
        if (hit == "back")
        {
            if (m.Name.Trim().Length == 0) m.Name = L.T("mode.new");
            _edit = null;
        }
        else if (hit == "delete")
        {
            if (App.Settings.ActiveMode == m.Id) ModeSwitch.Toggle(m);
            All.Remove(m);
            _edit = null;
        }
        else if (hit!.StartsWith("glyph")) m.Glyph = GlyphChoice[hit[5] - '0'];
        else if (hit.StartsWith("level")) SetLevel(m, Rows[hit[5] - '0'], hit[5] - '0' == 4 ? 50 : 60);
        else if (hit.StartsWith("keep")) SetLevel(m, Rows[hit[4] - '0'], null);
        else if (hit.StartsWith("seg")) Set(m, Rows[hit[3] - '0'], hit[4] switch { '1' => true, '2' => false, _ => null });
        else if (hit.StartsWith("app"))
        {
            int i = hit[3] - '0';
            if (i < m.Apps.Count) m.Apps.RemoveAt(i);
            else { ChooseApp(m, i); return; }
        }
        App.SaveSettings();
    }

    /// <summary>A menu of the apps on the dock.</summary>
    private void ChooseApp(Mode m, int at)
    {
        var apps = App.Settings.Pinned.Select(App.Catalog.FindById).OfType<AppEntry>().Concat(App.Windows.Windows.Select(w => w.App))
            .Where(a => a.Id != "exe:unknown" && !m.Apps.Contains(a.Id)).DistinctBy(a => a.Id).Take(14).ToList();
        if (apps.Count == 0) return;
        var items = new List<MenuItem> { new(L.T("mode.open"), Header: true) };
        items.AddRange(apps.Select(a => new MenuItem(a.Name, Glyphs.Apps, () => { m.Apps.Add(a.Id); App.SaveSettings(); Invalidate(); }, Icon: App.Icons.Get(a.IconSource, 32))));
        App.ShowMenuAt(items, Panel.ToScreen(new Vector2(AppRect(at).Right, AppRect(at).Y)));
    }

    public override void OnChar(char c)
    {
        if (!_naming || _edit is null || char.IsControl(c) || _edit.Name.Length >= 24) return;
        _edit.Name += c;
        Invalidate();
    }

    public override void OnKeyDown(int vk)
    {
        if (vk == Native.VK_ESCAPE) { App.ClosePopups(); return; }
        if (!_naming || _edit is null) return;
        if (vk == Native.VK_BACK && _edit.Name.Length > 0) _edit.Name = _edit.Name[..^1];
        else if (vk == Native.VK_RETURN) { _naming = false; App.SaveSettings(); }
        Invalidate();
    }

    public override void OnHidden()
    {
        base.OnHidden();
        if (_edit is { } m && m.Name.Trim().Length == 0) m.Name = L.T("mode.new");
        if (_edit is not null) App.SaveSettings();
        _naming = false;
    }

    public override void OnDeactivated() => App.PopupDeactivated();
}
