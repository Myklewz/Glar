using System.Numerics;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace GlassDock;

/// <summary>
/// The launcher: a search box over a grid of every app in the Start menu, with
/// the user and power buttons at the bottom. Type to search, arrows to move,
/// Enter to start, right-click for more.
/// </summary>
internal sealed class LauncherView : PopupView
{
    private const float W = 680, H = 620, Cols = 6, CellH = 104, Side = 22;
    private const float SearchY = 22, SearchH = 46, GridTop = 88, BarH = 60;

    private string _query = "";
    private List<AppEntry> _results = new();
    private int _resultsVersion = -1;
    private string _resultsQuery = "\u0000";
    private int _selected = -1;
    private Smooth _scroll = new(0, 18);
    private float _caretTime;
    private bool _caretOn = true;
    private int _pressedCell = -1;
    private string? _pressedButton;
    private bool _keyboardNav;

    public override float CornerRadius => 28;
    public override Vector2 Measure() => new(W, H);

    private RectF SearchRect => new(G.X + Side, G.Y + SearchY, G.W - 2 * Side, SearchH);
    private RectF GridRect => new(G.X + Side - 6, G.Y + GridTop, G.W - 2 * Side + 12, G.H - GridTop - BarH - 4);
    private RectF BarRect => new(G.X, G.Bottom - BarH, G.W, BarH);
    private float CellW => (GridRect.W) / Cols;
    private RectF PowerRect => new(BarRect.Right - Side - 40, BarRect.Y + 10, 40, 40);
    private RectF SettingsRect => new(BarRect.Right - Side - 88, BarRect.Y + 10, 40, 40);
    private RectF UserRect => new(BarRect.X + Side - 6, BarRect.Y + 10, 260, 40);

    public void Reset()
    {
        _query = "";
        _selected = -1;
        _scroll.Snap(0);
        _keyboardNav = false;
        _resultsQuery = "\u0000";
        Invalidate();
    }

    private void RefreshResults()
    {
        if (_resultsQuery == _query && _resultsVersion == App.Catalog.Version) return;
        _resultsQuery = _query;
        _resultsVersion = App.Catalog.Version;
        var apps = App.Catalog.Apps;
        if (_query.Length == 0)
        {
            _results = apps.ToList();
        }
        else
        {
            string q = Ui.Fold(_query.Trim());
            _results = apps
                .Select(a => (App: a, Score: Score(Ui.Fold(a.Name), q)))
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.App.Name.Length)
                .Select(x => x.App)
                .ToList();
        }
        _selected = _query.Length > 0 && _results.Count > 0 ? 0 : (_keyboardNav ? Math.Min(_selected, _results.Count - 1) : -1);
        _scroll.Target = 0;
        Invalidate();
    }

    private static int Score(string name, string q)
    {
        if (q.Length == 0) return 1;
        if (name.StartsWith(q, StringComparison.Ordinal)) return 100;
        var words = name.Split(new[] { ' ', '-', '.', '_', '(' }, StringSplitOptions.RemoveEmptyEntries);
        if (words.Any(w => w.StartsWith(q, StringComparison.Ordinal))) return 80;
        // Initials: "vsc" → "Visual Studio Code"
        if (q.Length >= 2 && string.Concat(words.Select(w => w[0])).StartsWith(q, StringComparison.Ordinal)) return 60;
        if (name.Contains(q, StringComparison.Ordinal)) return 40;
        // Every word of the query somewhere in the name.
        var parts = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 1 && parts.All(p => name.Contains(p, StringComparison.Ordinal))) return 30;
        return 0;
    }

    private int Rows => (int)Math.Ceiling(_results.Count / Cols);
    private float ContentHeight => Rows * CellH;
    private float MaxScroll => MathF.Max(0, ContentHeight - GridRect.H + 8);

    private RectF CellRect(int i)
    {
        int row = i / (int)Cols, col = i % (int)Cols;
        var gr = GridRect;
        return new RectF(gr.X + col * CellW, gr.Y + 4 + row * CellH - _scroll.Value, CellW, CellH);
    }

    public override bool Update(float dt)
    {
        RefreshResults();
        _caretTime += dt;
        if (_caretTime > 0.53f)
        {
            _caretTime = 0;
            _caretOn = !_caretOn;
            Invalidate();
        }
        _scroll.Target = Math.Clamp(_scroll.Target, 0, MaxScroll);
        return _scroll.Step(dt);
    }

    // ------------------------------------------------------------------ drawing

    public override void Draw(DrawContext dc)
    {
        // Search box
        var sr = SearchRect;
        dc.FillRound(sr, 16, dc.InkColor(0.09f));
        dc.StrokeRound(sr.Inflate(-0.5f), 16, dc.InkColor(_query.Length > 0 ? 0.22f : 0.12f), 1f);
        dc.Glyph(Glyphs.Search, new RectF(sr.X + 6, sr.Y, 40, sr.H), 16, dc.InkColor(0.7f));
        var textRect = new RectF(sr.X + 46, sr.Y, sr.W - 60, sr.H);
        if (_query.Length == 0)
        {
            dc.Text(L.T("search"), textRect, 15, dc.InkColor(0.5f));
            if (_caretOn) dc.FillRect(new RectF(textRect.X, sr.CenterY - 10, 1.5f, 20), dc.InkColor(0.85f));
        }
        else
        {
            dc.Text(_query, textRect, 15, dc.InkColor(0.95f));
            float tw = MathF.Min(dc.MeasureText(_query, 15), textRect.W - 4);
            if (_caretOn) dc.FillRect(new RectF(textRect.X + tw + 1, sr.CenterY - 10, 1.5f, 20), dc.InkColor(0.85f));
        }

        // Section title
        var gr = GridRect;
        if (!App.Catalog.Loaded)
        {
            dc.Text("…", gr, 20, dc.InkColor(0.5f), HAlign.Center);
        }
        else if (_results.Count == 0)
        {
            dc.Text(L.T("no.results"), new RectF(gr.X, gr.Y + 30, gr.W, 30), 14, dc.InkColor(0.6f), HAlign.Center);
            var web = WebRect;
            Ui.Button(dc, web, Glyphs.Globe, L.T("search.web", _query), Hover(web) || _keyboardNav, accent: false, radius: 12);
        }

        // Grid
        dc.PushClip(gr);
        int px = (int)(MathF.Ceiling(48 * Panel.Scale / 16f) * 16);
        for (int i = 0; i < _results.Count; i++)
        {
            var c = CellRect(i);
            if (c.Bottom < gr.Y || c.Y > gr.Bottom) continue;
            var app = _results[i];
            var cell = c.Inflate(-4, -3);
            bool hover = Hover(cell) && gr.Contains(Mouse);
            bool selected = i == _selected;
            if (selected) dc.FillRound(cell, 16, dc.InkColor(_keyboardNav || _query.Length > 0 ? 0.14f : 0.10f));
            else if (hover) dc.FillRound(cell, 16, dc.InkColor(_pressedCell == i ? 0.16f : 0.09f));
            if (selected && (_keyboardNav || _query.Length > 0)) dc.StrokeRound(cell.Inflate(-0.5f), 16, Ui.WithAlpha(Ui.Accent, 0.9f), 1.5f);
            var iconRect = RectF.FromCenter(c.CenterX, c.Y + 36, 46, 46);
            var icon = App.Icons.Get(app.IconSource, px);
            if (icon is not null) dc.Image(icon, iconRect, _pressedCell == i ? 0.75f : 1f);
            else dc.FillRound(iconRect.Inflate(-3), 11, dc.InkColor(0.12f));
            dc.Text(app.Name, new RectF(c.X + 6, c.Y + 64, c.W - 12, 32), 12, dc.InkColor(0.92f), HAlign.Center, wrap: true);
        }
        dc.PopClip();

        // Scroll bar
        if (MaxScroll > 0)
        {
            float trackH = gr.H - 16;
            float thumbH = MathF.Max(36, trackH * gr.H / ContentHeight);
            float t = _scroll.Value / MaxScroll;
            var thumb = new RectF(G.Right - 9, gr.Y + 8 + (trackH - thumbH) * t, 3.5f, thumbH);
            dc.FillRound(thumb, 2, dc.InkColor(MouseInside ? 0.35f : 0.18f));
        }

        // Bottom bar
        var bar = BarRect;
        Ui.Divider(dc, bar.X + Side, bar.Right - Side, bar.Y);
        var ur = UserRect;
        Ui.HoverFill(dc, ur, 12, Hover(ur), _pressedButton == "user");
        dc.FillCircle(new Vector2(ur.X + 20, ur.CenterY), 15, dc.InkColor(0.14f));
        dc.Glyph(Glyphs.User, new RectF(ur.X + 5, ur.Y, 30, ur.H), 14, dc.InkColor(0.9f));
        dc.Text(UserName, new RectF(ur.X + 44, ur.Y, ur.W - 50, ur.H), 13, dc.InkColor(0.92f), weight: FontWeight.SemiBold);
        var set = SettingsRect;
        Ui.HoverFill(dc, set, 12, Hover(set), _pressedButton == "settings");
        dc.Glyph(Glyphs.Settings, set, 16, dc.InkColor(0.9f));
        var pow = PowerRect;
        Ui.HoverFill(dc, pow, 12, Hover(pow), _pressedButton == "power");
        dc.Glyph(Glyphs.Power, pow, 16, dc.InkColor(0.9f));
    }

    private static string? _userName;
    private static string UserName => _userName ??= SystemStatus.UserDisplayName();

    private RectF WebRect
    {
        get
        {
            var gr = GridRect;
            float w = MathF.Min(gr.W - 60, Ui.Measure(L.T("search.web", _query), 13) + 64);
            return RectF.FromCenter(gr.CenterX, gr.Y + 90, w, 42);
        }
    }

    // ------------------------------------------------------------------ input

    private int CellAt(Vector2 p)
    {
        if (!GridRect.Contains(p)) return -1;
        for (int i = 0; i < _results.Count; i++)
        {
            if (CellRect(i).Inflate(-4, -3).Contains(p)) return i;
        }
        return -1;
    }

    public override void OnMouseMove(Vector2 p)
    {
        if (Vector2.DistanceSquared(p, Mouse) > 4) _keyboardNav = false;
        base.OnMouseMove(p);
    }

    public override void OnMouseDown(Vector2 p, MouseButton button)
    {
        _pressedCell = CellAt(p);
        _pressedButton = PowerRect.Contains(p) ? "power" : SettingsRect.Contains(p) ? "settings" : UserRect.Contains(p) ? "user" : null;
        Invalidate();
    }

    public override void OnMouseUp(Vector2 p, MouseButton button)
    {
        int cell = CellAt(p);
        string? btn = PowerRect.Contains(p) ? "power" : SettingsRect.Contains(p) ? "settings" : UserRect.Contains(p) ? "user" : null;
        bool sameCell = cell >= 0 && cell == _pressedCell;
        bool sameBtn = btn is not null && btn == _pressedButton;
        _pressedCell = -1;
        _pressedButton = null;
        Invalidate();

        if (sameCell)
        {
            var app = _results[cell];
            if (button == MouseButton.Left) LaunchApp(app);
            else if (button == MouseButton.Right) ShowAppMenu(app, p);
            return;
        }
        if (sameBtn && button == MouseButton.Left)
        {
            switch (btn)
            {
                case "power": ShowPowerMenu(); break;
                case "settings": App.ClosePopups(); App.OpenSettings(); break;
                case "user": App.ClosePopups(); SystemStatus.OpenUri("ms-settings:accounts"); break;
            }
            return;
        }
        if (_results.Count == 0 && _query.Length > 0 && WebRect.Contains(p) && button == MouseButton.Left)
        {
            SearchWeb();
        }
    }

    public override void OnMouseWheel(Vector2 p, float notches)
    {
        _scroll.Target = Math.Clamp(_scroll.Target - notches * CellH * 0.9f, 0, MaxScroll);
        Invalidate();
    }

    public override void OnKeyDown(int vk)
    {
        int cols = (int)Cols;
        switch (vk)
        {
            case Native.VK_ESCAPE:
                if (_query.Length > 0) { _query = ""; Invalidate(); }
                else App.ClosePopups();
                return;
            case Native.VK_RETURN:
                if (_selected >= 0 && _selected < _results.Count) LaunchApp(_results[_selected]);
                else if (_results.Count == 0 && _query.Length > 0) SearchWeb();
                return;
            case Native.VK_BACK:
                if (_query.Length > 0)
                {
                    bool ctrl = Native.GetKeyState(Native.VK_CONTROL) < 0;
                    if (ctrl)
                    {
                        string t = _query.TrimEnd();
                        int cut = t.LastIndexOf(' ');
                        _query = cut < 0 ? "" : t[..(cut + 1)];
                    }
                    else _query = _query[..^1];
                    ResetCaret();
                }
                return;
            case Native.VK_LEFT: Move(-1); return;
            case Native.VK_RIGHT: Move(1); return;
            case Native.VK_UP: Move(-cols); return;
            case Native.VK_DOWN: Move(_selected < 0 ? 1 : cols); return;
            case Native.VK_NEXT: Move(cols * 4); return;
            case Native.VK_PRIOR: Move(-cols * 4); return;
            case Native.VK_HOME: if (Native.GetKeyState(Native.VK_CONTROL) < 0) Select(0); return;
            case Native.VK_END: if (Native.GetKeyState(Native.VK_CONTROL) < 0) Select(_results.Count - 1); return;
            case Native.VK_TAB: Move(Native.GetKeyState(Native.VK_SHIFT) < 0 ? -1 : 1); return;
        }
    }

    public override void OnChar(char c)
    {
        if (c < ' ' || c == 127) return; // control characters are handled in OnKeyDown
        if (_query.Length >= 80) return;
        _query += c;
        ResetCaret();
    }

    private void ResetCaret()
    {
        _caretOn = true;
        _caretTime = 0;
        Invalidate();
    }

    private void Move(int delta)
    {
        if (_results.Count == 0) return;
        _keyboardNav = true;
        int next = _selected < 0 ? 0 : Math.Clamp(_selected + delta, 0, _results.Count - 1);
        Select(next);
    }

    private void Select(int i)
    {
        if (_results.Count == 0) return;
        _keyboardNav = true;
        _selected = Math.Clamp(i, 0, _results.Count - 1);
        // Keep the selection in view.
        var gr = GridRect;
        float top = (_selected / (int)Cols) * CellH;
        if (top < _scroll.Target) _scroll.Target = top;
        else if (top + CellH > _scroll.Target + gr.H - 8) _scroll.Target = top + CellH - gr.H + 8;
        _scroll.Target = Math.Clamp(_scroll.Target, 0, MaxScroll);
        Invalidate();
    }

    private void LaunchApp(AppEntry app)
    {
        App.ClosePopups();
        app.Launch();
        App.BounceApp(app);
    }

    private void SearchWeb()
    {
        App.ClosePopups();
        SystemStatus.OpenUri("https://www.bing.com/search?q=" + Uri.EscapeDataString(_query));
    }

    private void ShowAppMenu(AppEntry app, Vector2 p)
    {
        var items = new List<MenuItem>
        {
            new(L.T("open"), Glyphs.Open, () => LaunchApp(app)),
            App.IsPinned(app) ? new(L.T("unpin"), Glyphs.Unpin, () => App.Unpin(app)) : new(L.T("pin"), Glyphs.Pin, () => App.Pin(app)),
        };
        if (app.FilePath is not null)
        {
            items.Add(new(L.T("run.admin"), Glyphs.Shield, () => { App.ClosePopups(); app.Launch(admin: true); }));
        }
        if (app.FilePath is not null)
        {
            items.Add(new(L.T("open.location"), Glyphs.Folder, () => { App.ClosePopups(); app.OpenFileLocation(); }));
        }
        App.ShowMenuAt(items, Panel.ToScreen(p));
    }

    private void ShowPowerMenu()
    {
        var items = new List<MenuItem>
        {
            new(L.T("lock"), Glyphs.Lock, () => { App.ClosePopups(); SystemStatus.Lock(); }),
            new(L.T("sleep"), Glyphs.Sleep, () => { App.ClosePopups(); SystemStatus.Sleep(); }),
            new(L.T("sign.out"), Glyphs.SignOut, () => { App.ClosePopups(); SystemStatus.SignOut(); }),
            MenuItem.Sep,
            new(L.T("restart"), Glyphs.Restart, () => { App.ClosePopups(); SystemStatus.Restart(); }),
            new(L.T("shut.down"), Glyphs.Power, () => { App.ClosePopups(); SystemStatus.ShutDown(); }, Danger: true),
        };
        var pr = PowerRect;
        App.ShowMenuAt(items, Panel.ToScreen(new Vector2(pr.X, pr.Y)));
    }

    public override nint CursorAt(Vector2 p) => SearchRect.Contains(p) ? Native.LoadCursorW(0, Native.IDC_IBEAM) : 0;

    public override void OnDeactivated() => App.PopupDeactivated();
}
