using System.Numerics;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace Glar;

/// <summary>
/// The launcher: a search box over a grid of every app in the Start menu, with
/// the user and power buttons at the bottom. Typing turns the grid into a ranked
/// list: a calculator answer, apps, open windows, Windows settings, recent and
/// nearby files, and a web search. Arrows move, Enter opens, right-click for more.
/// </summary>
internal sealed class LauncherView : PopupView
{
    private const float W = 680, H = 640, Cols = 6, CellH = 104, Side = 22;
    private const float SearchY = 22, SearchH = 48, GridTop = 86, BarH = 70, SectionH = 34;
    // The grid opens with the apps opened most recently, then every app.
    private int _recentCount;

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

    private enum ResultKind { Timer, Calc, App, Window, Setting, File, Web }
    private sealed record SearchResult(ResultKind Kind, string Title, string Sub, AppEntry? App = null,
        TrackedWindow? Window = null, string? Path = null, string? Uri = null);
    private List<SearchResult> _list = new();
    private int _listWindowsVersion = -1;
    private const float RowH = 52;

    /// <summary>Typing switches from the app grid to the result list.</summary>
    private bool ListMode => _query.Trim().Length > 0;

    public override float CornerRadius => 28;
    // As tall as there is room for above the dock (the grid scrolls), never over it.
    public override Vector2 Measure() => new(W, Math.Clamp(App.SpaceAboveDock, 360, H));

    private RectF SearchRect => new(G.X + Side, G.Y + SearchY, G.W - 2 * Side, SearchH);
    private RectF GridRect => new(G.X + Side - 6, G.Y + GridTop, G.W - 2 * Side + 12, G.H - GridTop - BarH - 4);
    private RectF BarRect => new(G.X, G.Bottom - BarH, G.W, BarH);
    private float CellW => (GridRect.W) / Cols;
    // The bottom bar is a card; everything in it sits on its centre line with even margins.
    private RectF BarCard => new(G.X + Side, BarRect.Y + 6, G.W - 2 * Side, 56);
    private RectF PowerRect => new(BarCard.Right - 10 - 40, BarCard.CenterY - 20, 40, 40);
    private RectF SettingsRect => new(PowerRect.X - 8 - 40, BarCard.CenterY - 20, 40, 40);
    private RectF UserRect => new(BarCard.X + 8, BarCard.CenterY - 20, 260, 40);

    public void Reset()
    {
        _query = "";
        _selected = -1;
        _scroll.Snap(0);
        _keyboardNav = false;
        _resultsQuery = "\u0000";
        FileIndex.Refresh();
        Invalidate();
    }

    private void RefreshResults()
    {
        bool filesChanged = FileIndex.Changed;
        if (filesChanged) FileIndex.Changed = false;
        bool windowsChanged = ListMode && _listWindowsVersion != App.Windows.Version;
        if (_resultsQuery == _query && _resultsVersion == App.Catalog.Version && !(ListMode && (filesChanged || windowsChanged))) return;
        bool queryChanged = _resultsQuery != _query;
        _resultsQuery = _query;
        _resultsVersion = App.Catalog.Version;
        _listWindowsVersion = App.Windows.Version;
        var apps = App.Catalog.Apps;
        if (_query.Length == 0)
        {
            var recent = App.Settings.RecentApps.Select(App.Catalog.FindById).OfType<AppEntry>().Distinct().Take((int)Cols).ToList();
            _recentCount = recent.Count;
            _results = recent.Concat(apps).ToList();
        }
        else
        {
            _recentCount = 0;
            string q = Ui.Fold(_query.Trim());
            _results = apps
                .Select(a => (App: a, Score: Math.Max(Score(Ui.Fold(a.Name), q), ProgramScore(a, q))))
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.App.Name.Length)
                .Select(x => x.App)
                .ToList();
        }
        if (ListMode)
        {
            BuildList();
            if (queryChanged || _selected >= _list.Count) { _selected = _list.Count > 0 ? 0 : -1; _scroll.Target = 0; }
            Invalidate();
            return;
        }
        _selected = _query.Length > 0 && _results.Count > 0 ? 0 : (_keyboardNav ? Math.Min(_selected, _results.Count - 1) : -1);
        _scroll.Target = 0;
        Invalidate();
    }

    private void BuildList()
    {
        string raw = _query.Trim();
        string q = Ui.Fold(raw);
        var list = new List<SearchResult>();

        if (Countdowns.Parse(raw) is > 0 and var seconds)
            list.Add(new SearchResult(ResultKind.Timer, L.T("timer.start", Countdown.Format(seconds)), L.T("timer"), Uri: seconds.ToString()));
        if (Calculator.TryEvaluate(raw, out double v))
        {
            list.Add(new SearchResult(ResultKind.Calc, "= " + Calculator.Format(v), L.T("calc.copy")));
        }
        foreach (var app in _results.Take(6))
        {
            list.Add(new SearchResult(ResultKind.App, app.Name, L.T("kind.app"), App: app));
        }
        var windows = App.Windows.Windows
            .Select(w => (W: w, Score: Math.Max(Score(Ui.Fold(w.Title ?? ""), q), Score(Ui.Fold(w.App.Name), q) - 10)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .Take(4);
        foreach (var (w, _) in windows)
        {
            list.Add(new SearchResult(ResultKind.Window, string.IsNullOrWhiteSpace(w.Title) ? w.App.Name : w.Title, L.T("kind.window", w.App.Name), App: w.App, Window: w));
        }
        // Settings pages and Windows tools, by name or by what people type ("gpu", "hz").
        // A tool that is also a Start menu app (listed above) isn't shown twice.
        var shown = new HashSet<string>(list.Select(r => Ui.Fold(r.Title)));
        var programs = _results.Take(6).Select(a => Path.GetFileNameWithoutExtension(a.TargetPath)).ToHashSet();
        var pages = SettingsCatalog.Pages
            .Where(pg => !programs.Contains(pg.Uri))
            .Select(pg => (P: pg, Score: Math.Max(Score(Ui.Fold(SettingsCatalog.Name(pg)), q),
                Math.Max(Score(Ui.Fold(pg.En), q) - 5, KeywordScore(pg, q)))))
            .Where(x => x.Score > 0 && !shown.Contains(Ui.Fold(SettingsCatalog.Name(x.P))))
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.P.IsTool)
            .Take(5);
        foreach (var (pg, _) in pages)
        {
            list.Add(new SearchResult(ResultKind.Setting, SettingsCatalog.Name(pg), L.T(pg.IsTool ? "kind.tool" : "kind.setting"), Uri: pg.Uri));
        }
        if (q.Length >= 2)
        {
            var files = FileIndex.Items
                .Select(f => (F: f, Score: Score(f.Folded, q) + (f.Recent ? 15 : 0)))
                .Where(x => x.Score > 15 || (x.Score > 0 && !x.F.Recent))
                .OrderByDescending(x => x.Score)
                .Take(8);
            foreach (var (f, _) in files)
            {
                list.Add(new SearchResult(ResultKind.File, f.Name, ShortFolder(f.Path), Path: f.Path));
            }
        }
        list.Add(new SearchResult(ResultKind.Web, L.T("search.web", raw), "Bing"));
        _list = list;
    }

    private static readonly Dictionary<SettingsCatalog.Page, string[]> _words = new();

    /// <summary>
    /// Matches what someone types against a page's search words (in every language): each
    /// word of the query has to start one of them ("graph card" finds Graphics). Two-letter
    /// words count only when they match a whole word ("ip").
    /// </summary>
    private static int KeywordScore(SettingsCatalog.Page page, string q)
    {
        if (q.Length < 2) return 0;
        if (!_words.TryGetValue(page, out var words))
        {
            string text = string.Join(' ', page.Keywords, page.En, page.Fr, page.Es, page.Pt, page.De);
            words = Ui.Fold(text).Split(new[] { ' ', '-', '(', ')', '&', ',' }, StringSplitOptions.RemoveEmptyEntries).Distinct().ToArray();
            _words[page] = words;
        }
        var parts = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool all = parts.All(p => words.Any(w => p.Length >= 3 ? w.StartsWith(p, StringComparison.Ordinal) : w == p));
        if (!all) return 0;
        return parts.Any(p => words.Contains(p)) ? 55 : 50;
    }

    private static string ShortFolder(string path)
    {
        string dir = Path.GetDirectoryName(path) ?? "";
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (dir.StartsWith(home, StringComparison.OrdinalIgnoreCase)) dir = "~" + dir[home.Length..];
        return dir;
    }

    internal static int Score(string name, string q)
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

    /// <summary>
    /// Finds an app by its program too: "cmd" is Command Prompt, "regedit" is Registry Editor.
    /// Only for the program itself, not for the shortcuts that run something else through it.
    /// </summary>
    private static int ProgramScore(AppEntry app, string q)
    {
        if (q.Length < 2 || app.TargetPath is null) return 0;
        string file = Path.GetFileName(app.TargetPath), typed = q.EndsWith(".exe", StringComparison.Ordinal) ? q : q + ".exe";
        if (!app.Id.EndsWith(file, StringComparison.OrdinalIgnoreCase) || file is "update.exe" or "setup.exe" or "launcher.exe") return 0;
        if (file == typed) return 110;
        return q.Length >= 3 && file.StartsWith(q, StringComparison.Ordinal) ? 45 : 0;
    }

    /// <summary>For tools/try.ps1: what the launcher shows, and where.</summary>
    public IEnumerable<string> Trace()
    {
        for (int i = 0; i < Count && i < 40; i++)
        {
            var r = ListMode ? RowRect(i) : CellRect(i);
            if (!GridRect.Contains(new Vector2(r.CenterX, r.CenterY))) continue;
            var p = Panel.ToScreen(new Vector2(r.CenterX, r.CenterY));
            yield return $"Found{i} {(ListMode ? _list[i].Title : _results[i].Name)}\t{(ListMode ? _list[i].Kind : ResultKind.App)}\t{p.X}\t{p.Y}";
        }
    }

    private int Rows => (int)Math.Ceiling(_results.Count / Cols);
    private float ContentHeight => ListMode ? _list.Count * RowH
        : _query.Length == 0 ? AllAppsTop + SectionH + (int)Math.Ceiling((_results.Count - _recentCount) / Cols) * CellH + 8 : Rows * CellH;

    private RectF RowRect(int i)
    {
        var gr = GridRect;
        return new RectF(gr.X + 6, gr.Y + 4 + i * RowH - _scroll.Value, gr.W - 12, RowH - 4);
    }
    private float MaxScroll => MathF.Max(0, ContentHeight - GridRect.H + 8);

    /// <summary>Where a cell sits in the scrolled content (0 = top of the grid area).</summary>
    private Vector2 CellPos(int i)
    {
        bool sections = _query.Length == 0;
        if (!sections) return new(i % (int)Cols * CellW, 4 + i / (int)Cols * CellH);
        float y = 0;
        if (i < _recentCount) return new(i * CellW, SectionH + y);
        if (_recentCount > 0) y += SectionH + CellH + 10;
        int j = i - _recentCount;
        return new(j % (int)Cols * CellW, y + SectionH + j / (int)Cols * CellH);
    }

    private float AllAppsTop => _recentCount > 0 ? SectionH + CellH + 10 : 0;

    private RectF CellRect(int i)
    {
        var gr = GridRect;
        var pos = CellPos(i);
        return new RectF(gr.X + pos.X, gr.Y + pos.Y - _scroll.Value, CellW, CellH);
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
        Ui.Inset(dc, sr, sr.H / 2, _query.Length > 0);
        dc.Glyph(Glyphs.Search, new RectF(sr.X + 10, sr.Y, 40, sr.H), 16, _query.Length > 0 ? Ui.AccentInk : dc.InkColor(0.6f));
        var textRect = new RectF(sr.X + 50, sr.Y, sr.W - 66, sr.H);
        if (_query.Length == 0)
        {
            dc.Text(L.T("search.hint"), textRect, 15, dc.InkColor(0.45f));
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
        else if (ListMode)
        {
            DrawList(dc, gr);
        }
        else if (_results.Count == 0)
        {
            dc.Text(L.T("no.results"), new RectF(gr.X, gr.Y + 30, gr.W, 30), 14, dc.InkColor(0.6f), HAlign.Center);
            var web = WebRect;
            Ui.Button(dc, web, Glyphs.Globe, L.T("search.web", _query), Hover(web) || _keyboardNav, accent: false, radius: 12);
        }

        // Grid
        dc.PushClip(gr);
        if (!ListMode && _query.Length == 0 && _results.Count > 0)
        {
            float sy = gr.Y - _scroll.Value;
            if (_recentCount > 0)
            {
                SectionTitle(dc, L.T("recent"), sy);
                Ui.Divider(dc, gr.X + 12, gr.Right - 12, sy + SectionH + CellH + 4);
            }
            SectionTitle(dc, L.T("all.apps"), sy + AllAppsTop);
        }
        int px = (int)(MathF.Ceiling(48 * Panel.Scale / 16f) * 16);
        for (int i = 0; i < (ListMode ? 0 : _results.Count); i++)
        {
            var c = CellRect(i);
            if (c.Bottom < gr.Y || c.Y > gr.Bottom) continue;
            var app = _results[i];
            var cell = c.Inflate(-4, -3);
            bool hover = Hover(cell) && gr.Contains(Mouse);
            bool selected = i == _selected;
            // Same look as the tiles: a soft lift on hover, the accent when chosen with the keyboard.
            bool chosen = selected && (_keyboardNav || _query.Length > 0);
            if (hover || selected)
            {
                Ui.Raised(dc, cell, Ui.CardRadius, hover ? 1f : 0.7f, hover, _pressedCell == i);
                if (chosen)
                {
                    dc.FillRound(cell, Ui.CardRadius, Ui.WithAlpha(Ui.Accent, 0.14f));
                    dc.StrokeRound(cell.Inflate(-0.5f), Ui.CardRadius, Ui.WithAlpha(Ui.Accent, 0.7f), 1.2f);
                }
            }
            var iconRect = RectF.FromCenter(c.CenterX, c.Y + 36, 48, 48);
            var icon = App.Icons.Get(app.IconSource, px);
            if (icon is not null) dc.Image(icon, iconRect, _pressedCell == i ? 0.75f : 1f);
            else dc.FillRound(iconRect.Inflate(-3), 11, dc.InkColor(0.12f));
            dc.Text(app.Name, new RectF(c.X + 6, c.Y + 65, c.W - 12, 32), 12, dc.InkColor(hover || selected ? 0.98f : 0.86f), HAlign.Center, wrap: true);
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
        Ui.Divider(dc, G.X + Side, G.Right - Side, BarRect.Y);
        var ur = UserRect;
        Ui.HoverFill(dc, ur, 20, Hover(ur), _pressedButton == "user");
        var avatar = new RectF(ur.X + 4, ur.CenterY - 17, 34, 34);
        Ui.AccentSurface(dc, avatar, 17, glow: false);
        string initial = UserName.Length > 0 ? UserName[..1].ToUpper(L.Culture) : "";
        if (initial.Length > 0) dc.Text(initial, avatar, 15, new Color4(1, 1, 1, 1), HAlign.Center, FontWeight.SemiBold);
        else dc.Glyph(Glyphs.User, avatar, 14, new Color4(1, 1, 1, 1));
        dc.Text(UserName, new RectF(ur.X + 48, ur.Y, ur.W - 54, ur.H), 13.5f, dc.InkColor(0.94f), weight: FontWeight.SemiBold);
        var set = SettingsRect;
        Ui.Raised(dc, set.Inflate(-2), set.H / 2 - 2, 0.9f, Hover(set), _pressedButton == "settings");
        dc.Glyph(Glyphs.Settings, set, 15, dc.InkColor(0.9f));
        var pow = PowerRect;
        Ui.Raised(dc, pow.Inflate(-2), pow.H / 2 - 2, 0.9f, Hover(pow), _pressedButton == "power");
        dc.Glyph(Glyphs.Power, pow, 15, dc.InkColor(0.9f));
    }

    private void SectionTitle(DrawContext dc, string text, float y) =>
        dc.Text(text, new RectF(GridRect.X + 14, y + 4, GridRect.W - 28, SectionH - 8), 12, dc.InkColor(0.5f), weight: FontWeight.SemiBold);

    private void DrawList(DrawContext dc, RectF gr)
    {
        dc.PushClip(gr);
        int px = (int)(MathF.Ceiling(32 * Panel.Scale / 16f) * 16);
        for (int i = 0; i < _list.Count; i++)
        {
            var r = RowRect(i);
            if (r.Bottom < gr.Y || r.Y > gr.Bottom) continue;
            var res = _list[i];
            bool hover = Hover(r) && gr.Contains(Mouse);
            bool selected = i == _selected;
            if (hover || selected)
            {
                Ui.Raised(dc, r, 14, hover ? 1f : 0.8f, hover, _pressedCell == i);
                if (selected)
                {
                    dc.FillRound(r, 14, Ui.WithAlpha(Ui.Accent, 0.14f));
                    dc.StrokeRound(r.Inflate(-0.5f), 14, Ui.WithAlpha(Ui.Accent, 0.7f), 1.2f);
                }
            }

            var iconBox = new RectF(r.X + 12, r.CenterY - 15, 30, 30);
            IconImage? icon = res.Kind switch
            {
                ResultKind.App or ResultKind.Window => App.Icons.Get(res.App!.IconSource, px),
                ResultKind.File => App.Icons.Get(res.Path!, px),
                _ => null,
            };
            if (icon is not null) dc.Image(icon, iconBox);
            else
            {
                if (res.Kind == ResultKind.Calc) Ui.AccentSurface(dc, iconBox, 9, glow: false);
                else Ui.Raised(dc, iconBox, 9, 0.9f);
                string glyph = res.Kind switch
                {
                    ResultKind.Setting => Glyphs.Settings,
                    ResultKind.Web => Glyphs.Globe,
                    ResultKind.Timer => Glyphs.Timer,
                    _ => "",
                };
                if (res.Kind == ResultKind.Calc) dc.Text("=", iconBox, 17, new Color4(1, 1, 1, 1), HAlign.Center, FontWeight.SemiBold);
                else if (glyph.Length > 0) dc.Glyph(glyph, iconBox, 15, dc.InkColor(0.9f));
            }
            float tx = r.X + 54;
            if (res.Kind == ResultKind.Calc)
            {
                dc.Text(res.Title, new RectF(tx, r.Y, r.W - 70, r.H), 19, dc.InkColor(0.97f), HAlign.Left, FontWeight.SemiBold);
                dc.Text(res.Sub, new RectF(r.X, r.Y, r.W - 16, r.H), 11.5f, dc.InkColor(0.55f), HAlign.Right);
                continue;
            }
            dc.Text(res.Title, new RectF(tx, r.Y + 6, r.W - 70, 22), 13.5f, dc.InkColor(0.95f));
            dc.Text(res.Sub, new RectF(tx, r.Y + 25, r.W - 70, 18), 11.5f, dc.InkColor(0.55f));
        }
        dc.PopClip();
    }

    private void Execute(SearchResult res)
    {
        switch (res.Kind)
        {
            case ResultKind.Calc:
            {
                string value = res.Title[2..];
                if (Calculator.CopyText(value)) App.ShowToast(L.T("copied", value));
                break;
            }
            case ResultKind.Timer:
                App.ClosePopups();
                Countdowns.Start(int.Parse(res.Uri!));
                break;
            case ResultKind.App:
                LaunchApp(res.App!);
                break;
            case ResultKind.Window:
                App.ClosePopups();
                res.Window!.Activate();
                break;
            case ResultKind.Setting:
                App.ClosePopups();
                SystemStatus.OpenUri(res.Uri!);
                break;
            case ResultKind.File:
                App.ClosePopups();
                ShellFiles.Open(res.Path!);
                break;
            case ResultKind.Web:
                SearchWeb();
                break;
        }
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
        if (ListMode)
        {
            for (int i = 0; i < _list.Count; i++) if (RowRect(i).Contains(p)) return i;
            return -1;
        }
        for (int i = 0; i < _results.Count; i++)
        {
            if (CellRect(i).Inflate(-4, -3).Contains(p)) return i;
        }
        return -1;
    }

    private Vector2 _pressPos;
    private bool _canDrag;

    public override void OnMouseMove(Vector2 p)
    {
        if (Vector2.DistanceSquared(p, Mouse) > 4) _keyboardNav = false;
        if (App.DraggingApp)
        {
            base.OnMouseMove(new Vector2(-1000, -1000)); // nothing lights up on the way
            App.MoveAppDrag();
            return;
        }
        base.OnMouseMove(p);
        if (!_canDrag || _pressedCell < 0 || Vector2.Distance(p, _pressPos) < 7 || Native.GetKeyState(0x01) >= 0) return;
        // Dragged: an app goes onto the dock, a file anywhere.
        int cell = _pressedCell;
        _canDrag = false;
        _pressedCell = -1;
        Invalidate();
        var app = ListMode ? cell < _list.Count && _list[cell].Kind == ResultKind.App ? _list[cell].App : null : cell < _results.Count ? _results[cell] : null;
        if (app is not null) App.BeginAppDrag(app);
        else if (ListMode && cell < _list.Count && _list[cell].Path is { } path)
        {
            Panel.ReleaseMouse();
            ShellFiles.DragOut(Panel.InputHandle, path);
        }
    }

    public override void OnMouseDown(Vector2 p, MouseButton button)
    {
        _pressedCell = CellAt(p);
        _pressPos = p;
        _canDrag = button == MouseButton.Left && _pressedCell >= 0;
        if (_canDrag) Panel.CaptureMouse(); // a quick pull leaves the launcher at once
        _pressedButton = PowerRect.Contains(p) ? "power" : SettingsRect.Contains(p) ? "settings" : UserRect.Contains(p) ? "user" : null;
        Invalidate();
    }

    public override void OnMouseUp(Vector2 p, MouseButton button)
    {
        if (button == MouseButton.Left)
        {
            Panel.ReleaseMouse();
            _canDrag = false;
            if (App.DraggingApp) { App.DropApp(); return; }
        }
        int cell = CellAt(p);
        string? btn = PowerRect.Contains(p) ? "power" : SettingsRect.Contains(p) ? "settings" : UserRect.Contains(p) ? "user" : null;
        bool sameCell = cell >= 0 && cell == _pressedCell;
        bool sameBtn = btn is not null && btn == _pressedButton;
        _pressedCell = -1;
        _pressedButton = null;
        Invalidate();

        if (sameCell && ListMode)
        {
            var res = _list[cell];
            if (button == MouseButton.Left) Execute(res);
            else if (button == MouseButton.Right && res.App is not null && res.Kind == ResultKind.App) ShowAppMenu(res.App, p);
            else if (button == MouseButton.Right && res.Path is not null) ShowFileMenu(res.Path, p);
            return;
        }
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
        if (!ListMode && _results.Count == 0 && _query.Length > 0 && WebRect.Contains(p) && button == MouseButton.Left)
        {
            SearchWeb();
        }
    }

    public override void OnMouseWheel(Vector2 p, float notches)
    {
        _scroll.Target = Math.Clamp(_scroll.Target - notches * (ListMode ? RowH * 2 : CellH * 0.9f), 0, MaxScroll);
        Invalidate();
    }

    public override void OnKeyDown(int vk)
    {
        int cols = ListMode ? 1 : (int)Cols;
        if (ListMode && vk is Native.VK_LEFT or Native.VK_RIGHT) return;
        switch (vk)
        {
            case Native.VK_ESCAPE when App.DraggingApp:
                App.CancelAppDrag();
                return;
            case Native.VK_ESCAPE:
                if (_query.Length > 0) { _query = ""; Invalidate(); }
                else App.ClosePopups();
                return;
            case Native.VK_RETURN:
                if (ListMode) { if (_selected >= 0 && _selected < _list.Count) Execute(_list[_selected]); }
                else if (_selected >= 0 && _selected < _results.Count) LaunchApp(_results[_selected]);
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
            case Native.VK_END: if (Native.GetKeyState(Native.VK_CONTROL) < 0) Select(Count - 1); return;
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

    private int Count => ListMode ? _list.Count : _results.Count;

    private void Move(int delta)
    {
        if (Count == 0) return;
        _keyboardNav = true;
        int next = _selected < 0 ? 0 : Math.Clamp(_selected + delta, 0, Count - 1);
        Select(next);
    }

    private void Select(int i)
    {
        if (Count == 0) return;
        _keyboardNav = true;
        _selected = Math.Clamp(i, 0, Count - 1);
        // Keep the selection in view.
        var gr = GridRect;
        float h = ListMode ? RowH : CellH;
        float top = ListMode ? _selected * RowH : CellPos(_selected).Y - (_selected < _recentCount || _selected - _recentCount < Cols ? SectionH : 0);
        if (top < _scroll.Target) _scroll.Target = top;
        else if (top + h > _scroll.Target + gr.H - 8) _scroll.Target = top + h - gr.H + 8;
        _scroll.Target = Math.Clamp(_scroll.Target, 0, MaxScroll);
        Invalidate();
    }

    private void LaunchApp(AppEntry app)
    {
        // Ctrl+Shift+click or Ctrl+Shift+Enter runs it as administrator, as in Start.
        bool admin = Native.GetKeyState(Native.VK_CONTROL) < 0 && Native.GetKeyState(Native.VK_SHIFT) < 0;
        App.ClosePopups();
        app.Launch(admin);
        App.BounceApp(app);
        var recent = App.Settings.RecentApps;
        recent.RemoveAll(id => id.Equals(app.Id, StringComparison.OrdinalIgnoreCase));
        recent.Insert(0, app.Id);
        if (recent.Count > 12) recent.RemoveRange(12, recent.Count - 12);
        App.SaveSettings();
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
        if (app.FilePath is not null && app.FilePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            items.Add(new(L.T("run.admin"), Glyphs.Shield, () => { App.ClosePopups(); app.Launch(admin: true); }));
        }
        if (app.FilePath is not null)
        {
            items.Add(new(L.T("open.location"), Glyphs.Folder, () => { App.ClosePopups(); app.OpenFileLocation(); }));
        }
        App.ShowMenuAt(items, Panel.ToScreen(p));
    }

    private void ShowFileMenu(string path, Vector2 p)
    {
        var items = new List<MenuItem>
        {
            new(L.T("open"), Glyphs.Open, () => { App.ClosePopups(); ShellFiles.Open(path); }),
            new(L.T("show.in.folder"), Glyphs.Folder, () => { App.ClosePopups(); ShellFiles.ShowInFolder(path); }),
        };
        App.ShowMenuAt(items, Panel.ToScreen(p));
    }

    private void ShowPowerMenu()
    {
        var items = new List<MenuItem>
        {
            new(L.T("lock"), Glyphs.Lock, () => App.PowerOff(App.Power.Lock)),
            new(L.T("sleep"), Glyphs.Sleep, () => { App.ClosePopups(); SystemStatus.Sleep(); }),
            new(L.T("sign.out"), Glyphs.SignOut, () => { App.ClosePopups(); SystemStatus.SignOut(); }),
            MenuItem.Sep,
            new(L.T("restart"), Glyphs.Restart, () => App.PowerOff(App.Power.Restart)),
            new(L.T("shut.down"), Glyphs.Power, () => App.PowerOff(App.Power.ShutDown), Danger: true),
        };
        var pr = PowerRect;
        App.ShowMenuAt(items, Panel.ToScreen(new Vector2(pr.X, pr.Y)));
    }

    public override nint CursorAt(Vector2 p) => SearchRect.Contains(p) ? Native.LoadCursorW(0, Native.IDC_IBEAM) : 0;

    public override void OnDeactivated() => App.PopupDeactivated();
}
