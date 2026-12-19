using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace GlassDock;

// ====================================================================== background apps

/// <summary>"Background apps": the tray icons Explorer would show, as a grid of glass tiles.</summary>
internal sealed class TrayView : PopupView
{
    private const float Cols = 4, TileW = 78, TileH = 82, Gap = 8, Pad = 14, HeaderH = 52;
    private int _pressed = -1;

    private List<TrayIcon> Icons => App.Tray?.Snapshot().Take(16).ToList() ?? new();

    private static float Wd => Cols * TileW + (Cols - 1) * Gap + 2 * Pad;
    private static int RowsFor(int n) => Math.Max(1, (int)Math.Ceiling(n / Cols));

    public override Vector2 Measure() => new(Wd, HeaderH + RowsFor(Icons.Count) * (TileH + Gap) - Gap + Pad);

    private RectF Row(int i)
    {
        int row = i / (int)Cols, col = i % (int)Cols;
        return new RectF(G.X + Pad + col * (TileW + Gap), G.Y + HeaderH + row * (TileH + Gap), TileW, TileH);
    }

    private int _version = -1;
    public override bool Update(float dt)
    {
        int v = App.Tray?.Version ?? 0;
        if (v != _version) { _version = v; Invalidate(); }
        return false;
    }

    public override void Draw(DrawContext dc)
    {
        var icons = Icons;
        int hover = MouseInside ? Hit(Mouse) : -1;
        float hx = G.X + Pad + 4;
        dc.Text(L.T("bg.apps"), new RectF(hx, G.Y + 10, G.W * 0.5f, 22), 15, dc.InkColor(0.96f), weight: FontWeight.SemiBold);
        if (icons.Count > 0)
        {
            // A count badge, or the full name of the tile under the mouse (names on tiles are short).
            string right = hover >= 0 && hover < icons.Count ? icons[hover].Name : icons.Count.ToString(CultureInfo.CurrentCulture);
            dc.Text(right, new RectF(G.X + G.W * 0.42f, G.Y + 10, G.W * 0.58f - Pad - 4, 22), 12, dc.InkColor(0.6f), HAlign.Right);
        }
        if (icons.Count == 0)
        {
            dc.Text(L.T("bg.none"), new RectF(G.X + Pad, G.Y + HeaderH, G.W - 2 * Pad, TileH), 13, dc.InkColor(0.55f), HAlign.Center);
            return;
        }
        for (int i = 0; i < icons.Count; i++)
        {
            var r = Row(i);
            bool over = i == hover;
            dc.FillRound(r, 18, dc.InkColor(over ? (_pressed == i ? 0.16f : 0.12f) : 0.055f));
            if (over) dc.StrokeRound(r.Inflate(-0.5f), 18, dc.InkColor(0.12f), 1f);
            var ic = icons[i];
            var big = AppIcon(ic);
            if (big is not null)
            {
                dc.Image(big, RectF.FromCenter(r.CenterX, r.Y + 31, 32, 32));
            }
            else
            {
                // A system icon (speakers, microphone…): drawn at its own pixel size on a soft disc,
                // never stretched, so it stays sharp.
                var disc = RectF.FromCenter(r.CenterX, r.Y + 31, 34, 34);
                dc.FillRound(disc, 17, dc.InkColor(0.10f));
                float px = ic.Icon is null ? 20 : MathF.Min(24, ic.Icon.Width / Panel.Scale);
                if (ic.Icon is not null) dc.Image(ic.Icon, RectF.FromCenter(r.CenterX, r.Y + 31, px, px));
            }
            dc.Text(ShortName(ic.Name), new RectF(r.X + 6, r.Bottom - 28, r.W - 12, 20), 11.5f, dc.InkColor(0.86f), HAlign.Center);
        }
    }

    private readonly Dictionary<uint, string?> _exeByPid = new();

    /// <summary>
    /// The app's own full-size icon, from its program file: tray icons are 16-pixel images
    /// that blur when enlarged. Null for Windows' own icons, which keep the tray image.
    /// </summary>
    private IconImage? AppIcon(TrayIcon ic)
    {
        if (!_exeByPid.TryGetValue(ic.ProcessId, out var exe))
        {
            exe = Native.GetProcessPath(ic.ProcessId);
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (exe is not null && exe.StartsWith(win, StringComparison.OrdinalIgnoreCase)) exe = null;
            _exeByPid[ic.ProcessId] = exe;
        }
        if (exe is null) return null;
        int px = (int)(MathF.Ceiling(32 * Panel.Scale / 16f) * 16);
        return App.Icons.Get(exe, px);
    }

    /// <summary>Tray tooltips can be sentences ("Discord is using your microphone"): the first words fit a tile.</summary>
    private static string ShortName(string name)
    {
        string n = name.Split('\n')[0].Trim();
        int colon = n.IndexOf(':');
        if (colon > 2) n = n[..colon];
        return n;
    }

    private int Hit(Vector2 p)
    {
        int n = Icons.Count;
        for (int i = 0; i < n; i++) if (Row(i).Contains(p)) return i;
        return -1;
    }

    public override void OnMouseDown(Vector2 p, MouseButton button)
    {
        _pressed = Hit(p);
        Invalidate();
    }

    public override void OnMouseUp(Vector2 p, MouseButton button)
    {
        int i = Hit(p);
        bool same = i >= 0 && i == _pressed;
        _pressed = -1;
        Invalidate();
        if (!same || App.Tray is null) return;
        var icon = Icons[i];
        var tray = App.Tray;
        if (button == MouseButton.Left)
        {
            App.ClosePopups();
            Native.AllowSetForegroundWindow((int)icon.ProcessId);
            tray.LeftClick(icon);
        }
        else if (button == MouseButton.Right)
        {
            var items = new List<MenuItem>
            {
                new(icon.Name, Header: true, Icon: icon.Icon),
                new(L.T("open"), Glyphs.Open, () => { App.ClosePopups(); Native.AllowSetForegroundWindow((int)icon.ProcessId); tray.DoubleClick(icon); }),
                new(L.T("app.menu"), Glyphs.More, () => { App.ClosePopups(); Native.AllowSetForegroundWindow((int)icon.ProcessId); tray.RightClick(icon); }),
                MenuItem.Sep,
                new(L.T("quit.app", icon.Name), Glyphs.Close, () => { App.ClosePopups(); TrayHost.QuitApp(icon.ProcessId); }, Danger: true),
            };
            App.ShowMenuAt(items, Panel.ToScreen(p));
        }
    }
}

// ====================================================================== volume & media

internal sealed class VolumeView : PopupView
{
    private const float Wd = 350, Pad = 18;
    private bool _dragging;
    private string? _pressed;
    private int _version = -1;

    private bool HasMedia => App.Status.Media is { } m && (m.Title.Length > 0 || m.Artist.Length > 0);

    public override Vector2 Measure() => new(Wd, Pad + 40 + 48 + (HasMedia ? 112 : 0) + 12 + 40 + 10);

    private RectF MuteRect => new(G.X + Pad - 4, G.Y + Pad + 40 + 4, 40, 40);
    private RectF SliderRect => new(G.X + Pad + 50, G.Y + Pad + 40 + 4, G.W - 2 * Pad - 50 - 48, 40);
    private RectF MediaRect => new(G.X + Pad - 6, G.Y + Pad + 40 + 48 + 8, G.W - 2 * Pad + 12, 100);
    private RectF PrevRect => new(MediaRect.X + 92, MediaRect.Bottom - 44, 40, 36);
    private RectF PlayRect => new(PrevRect.Right + 6, PrevRect.Y, 40, 36);
    private RectF NextRect => new(PlayRect.Right + 6, PrevRect.Y, 40, 36);
    private RectF SettingsRect => new(G.X + Pad - 6, G.Bottom - 50, G.W - 2 * Pad + 12, 40);

    public override bool Update(float dt)
    {
        if (App.Status.Version != _version) { _version = App.Status.Version; Invalidate(); }
        return false;
    }

    public override void Draw(DrawContext dc)
    {
        var s = App.Status;
        dc.Text(L.T("volume"), new RectF(G.X + Pad, G.Y + Pad - 4, 120, 26), 14, dc.InkColor(0.95f), weight: FontWeight.SemiBold);
        dc.Text(s.AudioDevice, new RectF(G.X + Pad + 100, G.Y + Pad - 4, G.W - 2 * Pad - 100, 26), 12, dc.InkColor(0.55f), HAlign.Right);

        var mr = MuteRect;
        Ui.HoverFill(dc, mr, 12, Hover(mr), _pressed == "mute");
        dc.Glyph(s.VolumeGlyph, mr, 17, dc.InkColor(0.95f));
        var sr = SliderRect;
        Ui.Slider(dc, sr, s.Muted ? 0 : s.Volume, Hover(sr.Inflate(0, 6)) || _dragging);
        dc.Text($"{(int)Math.Round(s.Volume * 100)}", new RectF(sr.Right + 8, sr.Y, 40, sr.H), 13, dc.InkColor(s.Muted ? 0.45f : 0.9f), HAlign.Right, FontWeight.SemiBold);

        if (HasMedia)
        {
            var m = s.Media!;
            var card = MediaRect;
            dc.FillRound(card, 18, dc.InkColor(0.07f));
            dc.StrokeRound(card.Inflate(-0.5f), 18, dc.InkColor(0.10f), 1f);
            var art = new RectF(card.X + 12, card.Y + 12, 72, 72);
            if (m.Art is not null) dc.Image(m.Art, art);
            else
            {
                dc.FillRound(art, 12, dc.InkColor(0.12f));
                dc.Glyph(Glyphs.Music, art, 22, dc.InkColor(0.7f));
            }
            dc.Text(m.Title, new RectF(card.X + 96, card.Y + 12, card.W - 108, 22), 13.5f, dc.InkColor(0.95f), weight: FontWeight.SemiBold);
            dc.Text(m.Artist, new RectF(card.X + 96, card.Y + 33, card.W - 108, 20), 12, dc.InkColor(0.62f));
            Ui.HoverFill(dc, PrevRect, 10, Hover(PrevRect), _pressed == "prev");
            dc.Glyph(Glyphs.Previous, PrevRect, 14, dc.InkColor(0.9f));
            Ui.HoverFill(dc, PlayRect, 10, Hover(PlayRect), _pressed == "play");
            dc.Glyph(m.Playing ? Glyphs.Pause : Glyphs.Play, PlayRect, 16, dc.InkColor(0.95f));
            Ui.HoverFill(dc, NextRect, 10, Hover(NextRect), _pressed == "next");
            dc.Glyph(Glyphs.Next, NextRect, 14, dc.InkColor(0.9f));
        }

        var set = SettingsRect;
        Ui.Divider(dc, G.X + Pad, G.Right - Pad, set.Y - 4);
        Ui.HoverFill(dc, set, 12, Hover(set), _pressed == "settings");
        dc.Glyph(Glyphs.Settings, new RectF(set.X + 6, set.Y, 30, set.H), 14, dc.InkColor(0.8f));
        dc.Text(L.T("sound.settings"), new RectF(set.X + 40, set.Y, set.W - 50, set.H), 13, dc.InkColor(0.85f));
    }

    private string? HitButton(Vector2 p)
    {
        if (MuteRect.Contains(p)) return "mute";
        if (SettingsRect.Contains(p)) return "settings";
        if (HasMedia)
        {
            if (PrevRect.Contains(p)) return "prev";
            if (PlayRect.Contains(p)) return "play";
            if (NextRect.Contains(p)) return "next";
        }
        return null;
    }

    public override void OnMouseDown(Vector2 p, MouseButton button)
    {
        if (button != MouseButton.Left) return;
        if (SliderRect.Inflate(4, 6).Contains(p))
        {
            _dragging = true;
            Panel.CaptureMouse();
            SetFrom(p);
            return;
        }
        _pressed = HitButton(p);
        Invalidate();
    }

    public override void OnMouseMove(Vector2 p)
    {
        base.OnMouseMove(p);
        if (_dragging) SetFrom(p);
    }

    public override void OnMouseUp(Vector2 p, MouseButton button)
    {
        if (_dragging)
        {
            _dragging = false;
            Panel.ReleaseMouse();
            return;
        }
        string? hit = HitButton(p);
        bool same = hit is not null && hit == _pressed;
        _pressed = null;
        Invalidate();
        if (!same) return;
        switch (hit)
        {
            case "mute": App.Status.ToggleMute(); break;
            case "prev": App.Status.MediaCommand("prev"); break;
            case "play": App.Status.MediaCommand("play"); break;
            case "next": App.Status.MediaCommand("next"); break;
            case "settings": App.ClosePopups(); SystemStatus.OpenUri("ms-settings:sound"); break;
        }
    }

    public override void OnMouseWheel(Vector2 p, float notches)
    {
        App.Status.SetVolume(App.Status.Volume + notches * 0.02f);
        Invalidate();
    }

    private void SetFrom(Vector2 p)
    {
        var sr = SliderRect;
        App.Status.SetVolume((p.X - sr.X) / sr.W);
        Invalidate();
    }
}

// ====================================================================== network

internal sealed class NetworkView : PopupView
{
    private const float Wd = 330, Pad = 18;
    private string? _pressed;
    private int _version = -1;

    private List<(string Key, string Glyph, string Text)> Buttons
    {
        get
        {
            var list = new List<(string, string, string)> { ("net", Glyphs.Globe, L.T("network.settings")) };
            if (App.Status.Network == SystemStatus.NetKind.Wifi || App.Status.Network == SystemStatus.NetKind.None)
                list.Add(("wifi", Glyphs.Wifi, L.T("wifi.settings")));
            list.Add(("quick", Glyphs.Settings, L.T("quick.settings")));
            return list;
        }
    }

    public override Vector2 Measure() => new(Wd, Pad + 72 + 10 + Buttons.Count * 42 + Pad - 4);

    private RectF ButtonRect(int i) => new(G.X + Pad - 6, G.Y + Pad + 82 + i * 42, G.W - 2 * Pad + 12, 40);

    public override bool Update(float dt)
    {
        if (App.Status.Version != _version) { _version = App.Status.Version; Invalidate(); }
        return false;
    }

    public override void Draw(DrawContext dc)
    {
        var s = App.Status;
        var circle = new Vector2(G.X + Pad + 28, G.Y + Pad + 32);
        bool ok = s.Network != SystemStatus.NetKind.None;
        dc.FillCircle(circle, 27, ok ? Ui.Accent : dc.InkColor(0.14f));
        dc.Glyph(s.NetworkGlyph, RectF.FromCenter(circle.X, circle.Y, 54, 54), 22, ok ? new Color4(1, 1, 1, 1) : dc.InkColor(0.9f));

        string title = s.Network switch
        {
            SystemStatus.NetKind.Wifi => s.Ssid.Length > 0 ? s.Ssid : "Wi‑Fi",
            SystemStatus.NetKind.Ethernet => L.T("ethernet"),
            _ => L.T("not.connected"),
        };
        string sub = !ok ? L.T("network") : !s.Internet ? L.T("no.internet")
            : s.Network == SystemStatus.NetKind.Wifi ? L.T("signal", s.SignalBars) : L.T("connected.to", s.Ssid);
        float tx = circle.X + 42;
        dc.Text(title, new RectF(tx, G.Y + Pad + 8, G.Right - tx - Pad - 40, 24), 15, dc.InkColor(0.95f), weight: FontWeight.SemiBold);
        dc.Text(sub, new RectF(tx, G.Y + Pad + 32, G.Right - tx - Pad - 40, 20), 12, dc.InkColor(0.6f));

        if (s.Network == SystemStatus.NetKind.Wifi)
        {
            // Signal bars
            float bx = G.Right - Pad - 30, by = G.Y + Pad + 46;
            for (int i = 0; i < 5; i++)
            {
                float h = 6 + i * 4;
                dc.FillRound(new RectF(bx + i * 6, by - h, 4, h), 1.5f, i < s.SignalBars ? dc.InkColor(0.9f) : dc.InkColor(0.2f));
            }
        }

        Ui.Divider(dc, G.X + Pad, G.Right - Pad, G.Y + Pad + 76);
        var buttons = Buttons;
        for (int i = 0; i < buttons.Count; i++)
        {
            var r = ButtonRect(i);
            Ui.HoverFill(dc, r, 12, Hover(r), _pressed == buttons[i].Key);
            dc.Glyph(buttons[i].Glyph, new RectF(r.X + 6, r.Y, 30, r.H), 14, dc.InkColor(0.8f));
            dc.Text(buttons[i].Text, new RectF(r.X + 40, r.Y, r.W - 50, r.H), 13, dc.InkColor(0.88f));
        }
    }

    private string? Hit(Vector2 p)
    {
        var b = Buttons;
        for (int i = 0; i < b.Count; i++) if (ButtonRect(i).Contains(p)) return b[i].Key;
        return null;
    }

    public override void OnMouseDown(Vector2 p, MouseButton button)
    {
        _pressed = Hit(p);
        Invalidate();
    }

    public override void OnMouseUp(Vector2 p, MouseButton button)
    {
        string? hit = Hit(p);
        bool same = hit is not null && hit == _pressed;
        _pressed = null;
        Invalidate();
        if (!same) return;
        App.ClosePopups();
        switch (hit)
        {
            case "net": SystemStatus.OpenUri("ms-settings:network"); break;
            case "wifi": SystemStatus.OpenUri("ms-settings:network-wifi"); break;
            case "quick":
                // Win+A opens Windows' quick settings.
                Native.SendKeys((Native.VK_LWIN, false), (Native.VK_A, false), (Native.VK_A, true), (Native.VK_LWIN, true));
                break;
        }
    }
}

// ====================================================================== calendar

internal sealed class CalendarView : PopupView
{
    private const float Wd = 340, Pad = 18, CellW = 43, CellH = 38;
    private DateTime _month = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private int _second = -1;
    private string? _pressed;

    public override Vector2 Measure() => new(Wd, Pad + 78 + 40 + 26 + 6 * CellH + 10 + 44 + 8);

    public override void OnHidden()
    {
        base.OnHidden();
        _month = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    }

    public override bool Update(float dt)
    {
        int s = DateTime.Now.Second;
        if (s != _second) { _second = s; Invalidate(); }
        return false;
    }

    private float GridX => G.X + (G.W - 7 * CellW) / 2;
    private float NavY => G.Y + Pad + 78;
    private RectF PrevRect => new(G.Right - Pad - 78, NavY + 2, 36, 34);
    private RectF NextRect => new(G.Right - Pad - 38, NavY + 2, 36, 34);
    private RectF TitleRect => new(G.X + Pad - 6, NavY + 2, 200, 34);
    private RectF SettingsRect => new(G.X + Pad - 6, G.Bottom - 52, G.W - 2 * Pad + 12, 40);

    public override void Draw(DrawContext dc)
    {
        var now = DateTime.Now;
        var c = L.Culture;
        dc.Text(now.ToString("T", c), new RectF(G.X + Pad, G.Y + Pad - 4, G.W - 2 * Pad, 44), 32, dc.InkColor(0.97f), weight: FontWeight.SemiLight);
        string longDate = now.ToString("D", c);
        if (longDate.Length > 0) longDate = char.ToUpper(longDate[0], c) + longDate[1..];
        dc.Text(longDate, new RectF(G.X + Pad, G.Y + Pad + 42, G.W - 2 * Pad, 24), 13, Ui.Accent);
        Ui.Divider(dc, G.X + Pad, G.Right - Pad, NavY - 6);

        string month = _month.ToString("Y", c);
        if (month.Length > 0) month = char.ToUpper(month[0], c) + month[1..];
        Ui.HoverFill(dc, TitleRect, 10, Hover(TitleRect), _pressed == "title");
        dc.Text(month, TitleRect.Offset(8, 0), 14, dc.InkColor(0.95f), weight: FontWeight.SemiBold);
        Ui.HoverFill(dc, PrevRect, 10, Hover(PrevRect), _pressed == "prev");
        dc.Glyph(Glyphs.ChevronUp, PrevRect, 12, dc.InkColor(0.85f));
        Ui.HoverFill(dc, NextRect, 10, Hover(NextRect), _pressed == "next");
        dc.Glyph("\uE70D", NextRect, 12, dc.InkColor(0.85f));

        // Weekday header, starting on the culture's first day.
        var first = c.DateTimeFormat.FirstDayOfWeek;
        float y = NavY + 42;
        for (int i = 0; i < 7; i++)
        {
            var day = (DayOfWeek)(((int)first + i) % 7);
            string name = c.DateTimeFormat.GetShortestDayName(day);
            dc.Text(name, new RectF(GridX + i * CellW, y, CellW, 22), 11.5f, dc.InkColor(0.55f), HAlign.Center, FontWeight.SemiBold);
        }
        y += 26;
        int offset = ((int)_month.DayOfWeek - (int)first + 7) % 7;
        var start = _month.AddDays(-offset);
        for (int i = 0; i < 42; i++)
        {
            var d = start.AddDays(i);
            var cell = new RectF(GridX + (i % 7) * CellW, y + (i / 7) * CellH, CellW, CellH);
            bool inMonth = d.Month == _month.Month;
            bool today = d.Date == DateTime.Today;
            var center = cell.Center;
            if (today)
            {
                dc.FillCircle(center, 16, Ui.Accent);
            }
            else if (Hover(cell))
            {
                dc.FillCircle(center, 16, dc.InkColor(0.09f));
            }
            var ink = today ? new Color4(1, 1, 1, 1) : dc.InkColor(inMonth ? 0.92f : 0.35f);
            dc.Text(d.Day.ToString(c), cell, 13, ink, HAlign.Center, today ? FontWeight.SemiBold : FontWeight.Normal);
        }

        var set = SettingsRect;
        Ui.Divider(dc, G.X + Pad, G.Right - Pad, set.Y - 4);
        Ui.HoverFill(dc, set, 12, Hover(set), _pressed == "settings");
        dc.Glyph(Glyphs.Calendar, new RectF(set.X + 6, set.Y, 30, set.H), 14, dc.InkColor(0.8f));
        dc.Text(L.T("date.settings"), new RectF(set.X + 40, set.Y, set.W - 50, set.H), 13, dc.InkColor(0.85f));
    }

    private string? Hit(Vector2 p) =>
        PrevRect.Contains(p) ? "prev" : NextRect.Contains(p) ? "next" : TitleRect.Contains(p) ? "title" : SettingsRect.Contains(p) ? "settings" : null;

    public override void OnMouseDown(Vector2 p, MouseButton button)
    {
        _pressed = Hit(p);
        Invalidate();
    }

    public override void OnMouseUp(Vector2 p, MouseButton button)
    {
        string? hit = Hit(p);
        bool same = hit is not null && hit == _pressed;
        _pressed = null;
        Invalidate();
        if (!same) return;
        switch (hit)
        {
            case "prev": _month = _month.AddMonths(-1); break;
            case "next": _month = _month.AddMonths(1); break;
            case "title": _month = new(DateTime.Today.Year, DateTime.Today.Month, 1); break;
            case "settings": App.ClosePopups(); SystemStatus.OpenUri("ms-settings:dateandtime"); break;
        }
    }

    public override void OnMouseWheel(Vector2 p, float notches)
    {
        _month = _month.AddMonths(notches > 0 ? -1 : 1);
        Invalidate();
    }
}

// ====================================================================== window previews

/// <summary>Live thumbnails of an app's windows (DWM thumbnails), shown when an app with several windows is clicked.</summary>
internal sealed class PreviewView : PopupView
{
    private const float CardW = 236, CardH = 170, Gap = 10, Pad = 12, ThumbH = 124;
    private AppEntry? _app;
    private readonly List<(TrackedWindow Window, nint Thumb)> _cards = new();
    private int _version = -1;
    private int _pressed = -1;
    private bool _thumbsVisible;

    public AppEntry? CurrentApp => _app;

    public void SetApp(AppEntry app)
    {
        _app = app;
        _version = -1;
        Sync();
    }

    private int PerRow => Math.Min(_cards.Count, 4);
    private int RowsCount => (int)Math.Ceiling(_cards.Count / (double)Math.Max(1, PerRow));

    // The player's previews start with a now-playing strip: art, track and controls.
    private const float MediaH = 76;
    private SystemStatus.MediaInfo? Media => _app is not null && App.Status.Media is { } m && m.IsFrom(_app)
        && (m.Title.Length > 0 || m.Artist.Length > 0) ? m : null;
    private float Top => Media is null ? 0 : MediaH + Gap;
    private string? _pressedButton;
    private int _progressPx = -1;

    public override Vector2 Measure() =>
        new(Math.Max(1, PerRow) * CardW + (Math.Max(1, PerRow) - 1) * Gap + 2 * Pad,
            Top + Math.Max(1, RowsCount) * CardH + (Math.Max(1, RowsCount) - 1) * Gap + 2 * Pad);

    private RectF Card(int i)
    {
        int row = i / Math.Max(1, PerRow), col = i % Math.Max(1, PerRow);
        return new RectF(G.X + Pad + col * (CardW + Gap), G.Y + Pad + Top + row * (CardH + Gap), CardW, CardH);
    }

    private RectF MediaRect => new(G.X + Pad, G.Y + Pad, G.W - 2 * Pad, MediaH);
    private RectF NextRect => new(MediaRect.Right - 44, MediaRect.Y + 18, 36, 36);
    private RectF PlayRect => new(NextRect.X - 42, MediaRect.Y + 16, 40, 40);
    private RectF PrevRect => new(PlayRect.X - 40, MediaRect.Y + 18, 36, 36);

    private void DrawMedia(DrawContext dc, SystemStatus.MediaInfo m)
    {
        var card = MediaRect;
        dc.FillRound(card, 16, dc.InkColor(0.07f));
        var art = new RectF(card.X + 10, card.Y + 10, card.H - 20, card.H - 20);
        if (m.Art is not null) dc.ImageRound(m.Art, art, 10);
        else
        {
            dc.FillRound(art, 10, dc.InkColor(0.12f));
            dc.Glyph(Glyphs.Music, art, 20, dc.InkColor(0.7f));
        }
        float tx = art.Right + 12, tw = PrevRect.X - 8 - tx;
        dc.Text(m.Title, new RectF(tx, card.Y + 12, tw, 20), 13, dc.InkColor(0.95f), weight: FontWeight.SemiBold);
        dc.Text(m.Artist, new RectF(tx, card.Y + 32, tw, 18), 12, dc.InkColor(0.62f));
        float p = m.Progress;
        if (p >= 0)
        {
            var bar = new RectF(tx, card.Bottom - 17, tw, 3);
            dc.FillRound(bar, 1.5f, dc.InkColor(0.16f));
            dc.FillRound(new RectF(bar.X, bar.Y, MathF.Max(3, bar.W * p), bar.H), 1.5f, dc.InkColor(0.85f));
        }
        Ui.HoverFill(dc, PrevRect, 10, Hover(PrevRect), _pressedButton == "prev");
        dc.Glyph(Glyphs.Previous, PrevRect, 13, dc.InkColor(0.9f));
        Ui.HoverFill(dc, PlayRect, 12, Hover(PlayRect), _pressedButton == "play");
        dc.Glyph(m.Playing ? Glyphs.Pause : Glyphs.Play, PlayRect, 16, dc.InkColor(0.95f));
        Ui.HoverFill(dc, NextRect, 10, Hover(NextRect), _pressedButton == "next");
        dc.Glyph(Glyphs.Next, NextRect, 13, dc.InkColor(0.9f));
    }

    private string? MediaButton(Vector2 p)
    {
        if (Media is null) return null;
        if (PrevRect.Contains(p)) return "prev";
        if (PlayRect.Contains(p)) return "play";
        if (NextRect.Contains(p)) return "next";
        return null;
    }

    private RectF CloseRect(int i)
    {
        var c = Card(i);
        return new RectF(c.Right - 34, c.Y + 4, 30, 28);
    }

    private void Sync()
    {
        if (_app is null) return;
        var wins = App.Windows.WindowsOf(_app).Take(12).ToList();
        // Drop thumbnails of windows that closed.
        for (int i = _cards.Count - 1; i >= 0; i--)
        {
            if (!wins.Any(w => w.Handle == _cards[i].Window.Handle))
            {
                if (_cards[i].Thumb != 0) Native.DwmUnregisterThumbnail(_cards[i].Thumb);
                _cards.RemoveAt(i);
            }
        }
        foreach (var w in wins)
        {
            if (_cards.Any(c => c.Window.Handle == w.Handle)) continue;
            nint thumb = 0;
            if (Native.DwmRegisterThumbnail(Panel.VisualHandle, w.Handle, out var t) == 0) thumb = t;
            _cards.Add((w, thumb));
        }
        _thumbsVisible = false;
        Invalidate();
    }

    public override bool Update(float dt)
    {
        if (App.Windows.Version != _version)
        {
            _version = App.Windows.Version;
            Sync();
            if (_cards.Count == 0) App.ClosePopups();
        }
        if (Media is { Playing: true } m && m.Progress >= 0)
        {
            int px = (int)(m.Progress * 400);
            if (px != _progressPx) { _progressPx = px; Invalidate(); }
        }
        // Thumbnails don't fade with the glass, so show them once the panel has opened.
        bool show = Panel.Wanted && Panel.Opacity.Value > 0.92f && Panel.Zoom.Value > 0.985f;
        if (show != _thumbsVisible)
        {
            _thumbsVisible = show;
            PlaceThumbnails(show);
        }
        return false;
    }

    private void PlaceThumbnails(bool visible)
    {
        float s = Panel.Scale;
        for (int i = 0; i < _cards.Count; i++)
        {
            var (_, thumb) = _cards[i];
            if (thumb == 0) continue;
            var area = Card(i);
            var dest = new RectF(area.X + 8, area.Y + 38, area.W - 16, ThumbH);
            if (Native.DwmQueryThumbnailSourceSize(thumb, out var src) == 0 && src.cx > 0 && src.cy > 0)
            {
                float k = MathF.Min(dest.W / src.cx, dest.H / src.cy);
                float w = src.cx * k, h = src.cy * k;
                dest = RectF.FromCenter(dest.CenterX, dest.CenterY, w, h);
            }
            var props = new Native.DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = Native.DWM_TNP_RECTDESTINATION | Native.DWM_TNP_VISIBLE | Native.DWM_TNP_OPACITY | Native.DWM_TNP_SOURCECLIENTAREAONLY,
                rcDestination = new Native.RECT((int)(dest.X * s), (int)(dest.Y * s), (int)(dest.Right * s), (int)(dest.Bottom * s)),
                opacity = 255,
                fVisible = visible ? 1 : 0,
                fSourceClientAreaOnly = 0,
            };
            Native.DwmUpdateThumbnailProperties(thumb, ref props);
        }
    }

    public override void OnHidden()
    {
        base.OnHidden();
        foreach (var (_, thumb) in _cards)
        {
            if (thumb != 0) Native.DwmUnregisterThumbnail(thumb);
        }
        _cards.Clear();
        _thumbsVisible = false;
    }

    public override void Draw(DrawContext dc)
    {
        if (Media is { } media) DrawMedia(dc, media);
        for (int i = 0; i < _cards.Count; i++)
        {
            var c = Card(i);
            var w = _cards[i].Window;
            bool hover = Hover(c);
            dc.FillRound(c, 14, dc.InkColor(hover ? 0.13f : 0.06f));
            if (w.Handle == App.Windows.Foreground) dc.StrokeRound(c.Inflate(-0.75f), 14, Ui.WithAlpha(Ui.Accent, 0.9f), 1.5f);
            var icon = App.Icons.Get(w.App.IconSource, 32);
            if (icon is not null) dc.Image(icon, new RectF(c.X + 10, c.Y + 9, 18, 18));
            dc.Text(string.IsNullOrWhiteSpace(w.Title) ? w.App.Name : w.Title, new RectF(c.X + 34, c.Y + 4, c.W - 72, 28), 12, dc.InkColor(0.92f));
            // Under the live thumbnail, in case DWM can't draw one (minimised UWP apps, for example).
            var thumbArea = new RectF(c.X + 8, c.Y + 38, c.W - 16, ThumbH);
            dc.FillRound(thumbArea, 8, dc.InkColor(0.05f));
            if (icon is not null) dc.Image(icon, RectF.FromCenter(thumbArea.CenterX, thumbArea.CenterY, 40, 40), 0.6f);
            if (hover)
            {
                var cr = CloseRect(i);
                dc.FillRound(cr, 8, Hover(cr) ? new Color4(0.86f, 0.2f, 0.18f, 0.95f) : dc.InkColor(0.1f));
                dc.Glyph(Glyphs.Close, cr, 10, Hover(cr) ? new Color4(1, 1, 1, 1) : dc.InkColor(0.9f));
            }
        }
    }

    private int Hit(Vector2 p)
    {
        for (int i = 0; i < _cards.Count; i++) if (Card(i).Contains(p)) return i;
        return -1;
    }

    public override void OnMouseDown(Vector2 p, MouseButton button)
    {
        _pressedButton = button == MouseButton.Left ? MediaButton(p) : null;
        _pressed = Hit(p);
        Invalidate();
    }

    public override void OnMouseUp(Vector2 p, MouseButton button)
    {
        if (_pressedButton is not null)
        {
            string? b = MediaButton(p);
            if (b == _pressedButton) App.Status.MediaCommand(b);
            _pressedButton = null;
            Invalidate();
            return;
        }
        int i = Hit(p);
        bool same = i >= 0 && i == _pressed;
        _pressed = -1;
        if (!same) return;
        var w = _cards[i].Window;
        if (button == MouseButton.Middle || (button == MouseButton.Left && CloseRect(i).Contains(p)))
        {
            w.Close();
            return;
        }
        if (button == MouseButton.Left)
        {
            App.ClosePopups();
            if (!(Native.IsIconic(w.Handle) && App.GenieRestore(w))) w.Activate();
        }
    }
}

// ====================================================================== settings

internal sealed class SettingsView : PopupView
{
    // Two columns, General and Look, so it fits on any screen.
    private const float ColW = 470, ColGap = 28, Pad = 24, RowH = 44, TitleH = 64, SectionH = 30;
    private const float Wd = 2 * ColW + ColGap + 2 * Pad;
    private enum RowKind { Language, Toggle, Slider, Button, Choice }
    private sealed record Row(string Key, RowKind Kind, string Label, string? Hint = null, int Col = 0);

    private readonly Dictionary<string, Smooth> _anim = new();
    private string? _pressed;
    private string? _dragging;

    private static List<Row> Rows =>
    [
        new("language", RowKind.Language, L.T("language")),
        new("startup", RowKind.Toggle, L.T("start.with.windows")),
        new("taskbar", RowKind.Toggle, L.T("replace.taskbar")),
        new("winkey", RowKind.Toggle, L.T("win.key")),
        new("tray", RowKind.Toggle, L.T("host.tray"), L.T("restart.needed")),
        new("capture", RowKind.Toggle, L.T("capture.visible"), L.T("capture.hint")),
        new("monitor", RowKind.Choice, L.T("monitor")),
        new("autohide", RowKind.Choice, L.T("autohide")),
        new("updates", RowKind.Button, L.T("updates"), UpdateHint()),
        new("icons", RowKind.Slider, L.T("icon.size"), Col: 1),
        new("magnify", RowKind.Slider, L.T("magnify"), Col: 1),
        new("glass", RowKind.Choice, L.T("glass.style"), Col: 1),
        new("living", RowKind.Toggle, L.T("living"), L.T("living.hint"), Col: 1),
        new("genie", RowKind.Toggle, L.T("genie"), L.T("genie.hint"), Col: 1),
        new("refraction", RowKind.Slider, L.T("refraction"), Col: 1),
        new("advanced", RowKind.Button, L.T("advanced.look"), Col: 1),
    ];

    public override float CornerRadius => 26;
    public override Vector2 Measure()
    {
        var rows = Rows;
        int most = Math.Max(rows.Count(r => r.Col == 0), rows.Count(r => r.Col == 1));
        return new(Wd, TitleH + SectionH + most * RowH + 56);
    }

    private RectF RowRect(int i)
    {
        var rows = Rows;
        int col = rows[i].Col;
        int idx = rows.Take(i).Count(r => r.Col == col);
        float x = G.X + Pad + col * (ColW + ColGap);
        return new(x - 8, G.Y + TitleH + SectionH + idx * RowH, ColW + 16, RowH - 4);
    }
    private RectF CloseRect => new(G.Right - Pad - 28, G.Y + 18, 34, 32);
    private RectF ControlRect(int i, RowKind kind)
    {
        var r = RowRect(i);
        return kind switch
        {
            RowKind.Toggle => new RectF(r.Right - 12 - 46, r.CenterY - 12, 46, 24),
            RowKind.Slider => new RectF(r.Right - 16 - 190, r.Y, 190, r.H),
            RowKind.Language or RowKind.Choice => new RectF(r.Right - 8 - 190, r.Y + 6, 190, r.H - 12),
            _ => new RectF(r.Right - 8 - 44, r.Y + 6, 44, r.H - 12),
        };
    }

    private static string UpdateHint() => Updater.State switch
    {
        Updater.UpdateState.Checking => L.T("update.checking"),
        Updater.UpdateState.Downloading => L.T("update.downloading"),
        Updater.UpdateState.Ready => L.T("update.restart", Updater.ReadyVersion ?? ""),
        Updater.UpdateState.UpToDate => L.T("update.latest", Installer.VersionText),
        Updater.UpdateState.Failed => L.T("update.error"),
        _ => L.T("update.check", Installer.VersionText),
    };

    private Updater.UpdateState _shownUpdateState;

    private static bool ToggleValue(string key) => key switch
    {
        "startup" => App.Settings.StartWithWindows,
        "taskbar" => App.Settings.ReplaceTaskbar,
        "winkey" => App.Settings.WinKeyOpensLauncher,
        "tray" => App.Settings.HostTrayIcons,
        "capture" => App.Settings.VisibleInCapture,
        "living" => App.Settings.LivingGlass,
        "genie" => App.Settings.GenieMinimize,
        _ => false,
    };

    private static float SliderValue(string key) => key switch
    {
        "icons" => (float)((App.Settings.IconSizeDip - 34) / (64 - 34)),
        "magnify" => (float)(App.Settings.MagnifyPercent / 36.0),
        "refraction" => (float)(App.Look.Refraction / 2.0),
        _ => 0,
    };

    public override bool Update(float dt)
    {
        bool moving = false;
        if (Updater.State != _shownUpdateState)
        {
            _shownUpdateState = Updater.State;
            Invalidate();
        }
        foreach (var row in Rows.Where(r => r.Kind == RowKind.Toggle))
        {
            if (!_anim.TryGetValue(row.Key, out var a)) a = new Smooth(ToggleValue(row.Key) ? 1 : 0, 16);
            a.Target = ToggleValue(row.Key) ? 1 : 0;
            moving |= a.Step(dt);
            _anim[row.Key] = a;
        }
        return moving;
    }

    public override void Draw(DrawContext dc)
    {
        dc.Text(L.T("glass.settings"), new RectF(G.X + Pad, G.Y + 14, G.W - 2 * Pad - 40, 40), 18, dc.InkColor(0.96f), weight: FontWeight.SemiBold);
        Ui.HoverFill(dc, CloseRect, 10, Hover(CloseRect), _pressed == "close");
        dc.Glyph(Glyphs.Close, CloseRect, 11, dc.InkColor(0.85f));

        var rows = Rows;
        for (int col = 0; col < 2; col++)
        {
            float x = G.X + Pad + col * (ColW + ColGap);
            dc.Text(L.T(col == 0 ? "settings.general" : "settings.look").ToUpperInvariant(), new RectF(x + 2, G.Y + TitleH - 2, ColW, SectionH - 6),
                11, dc.InkColor(0.5f), weight: FontWeight.SemiBold);
        }
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var r = RowRect(i);
            if (i > 0 && rows[i - 1].Col == row.Col) Ui.Divider(dc, r.X + 8, r.Right - 8, r.Y - 2);
            bool clickable = row.Kind is RowKind.Toggle or RowKind.Button;
            if (clickable) Ui.HoverFill(dc, r, 12, Hover(r), _pressed == row.Key);
            float labelW = row.Kind == RowKind.Slider ? r.W - 230 : r.W - 200;
            if (row.Hint is not null)
            {
                dc.Text(row.Label, new RectF(r.X + 10, r.Y + 3, labelW, 24), 13.5f, dc.InkColor(0.93f));
                dc.Text(row.Hint, new RectF(r.X + 10, r.Y + 24, labelW + 120, 18), 11, dc.InkColor(0.5f));
            }
            else
            {
                dc.Text(row.Label, new RectF(r.X + 10, r.Y, labelW, r.H), 13.5f, dc.InkColor(0.93f));
            }
            var ctl = ControlRect(i, row.Kind);
            switch (row.Kind)
            {
                case RowKind.Toggle:
                    Ui.Toggle(dc, ctl, ToggleValue(row.Key), _anim.TryGetValue(row.Key, out var a) ? a.Value : 0);
                    break;
                case RowKind.Slider:
                    Ui.Slider(dc, ctl.Inflate(-10, 0), SliderValue(row.Key), Hover(ctl) || _dragging == row.Key);
                    break;
                case RowKind.Language:
                case RowKind.Choice:
                {
                    bool hover = Hover(ctl);
                    dc.FillRound(ctl, 10, dc.InkColor(hover ? 0.14f : 0.08f));
                    dc.Glyph(Glyphs.ChevronLeft, new RectF(ctl.X, ctl.Y, 30, ctl.H), 10, dc.InkColor(0.7f));
                    dc.Glyph(Glyphs.ChevronRight, new RectF(ctl.Right - 30, ctl.Y, 30, ctl.H), 10, dc.InkColor(0.7f));
                    string value = row.Kind == RowKind.Language ? L.LanguageName(App.Settings.Language) : ChoiceText(row.Key);
                    dc.Text(value, ctl.Inflate(-30, 0), 13, dc.InkColor(0.95f), HAlign.Center);
                    break;
                }
                case RowKind.Button:
                    dc.Glyph(Glyphs.Open, ctl, 14, dc.InkColor(0.8f));
                    break;
            }
        }
        var ver = typeof(App).Assembly.GetName().Version;
        dc.Text($"Glass Dock {ver?.Major}.{ver?.Minor}.{ver?.Build}  ·  Ctrl+Alt+S = {L.T("screenshot")}",
            new RectF(G.X + Pad, G.Bottom - 44, G.W - 2 * Pad, 30), 11, dc.InkColor(0.45f), HAlign.Center);
    }

    private (Row Row, int Index)? HitRow(Vector2 p)
    {
        var rows = Rows;
        for (int i = 0; i < rows.Count; i++) if (RowRect(i).Contains(p)) return (rows[i], i);
        return null;
    }

    public override void OnMouseDown(Vector2 p, MouseButton button)
    {
        if (button != MouseButton.Left) return;
        if (CloseRect.Contains(p)) { _pressed = "close"; Invalidate(); return; }
        var hit = HitRow(p);
        if (hit is null) return;
        var (row, i) = hit.Value;
        if (row.Kind == RowKind.Slider && ControlRect(i, row.Kind).Contains(p))
        {
            _dragging = row.Key;
            Panel.CaptureMouse();
            SetSlider(row.Key, i, p);
            return;
        }
        _pressed = row.Key;
        Invalidate();
    }

    public override void OnMouseMove(Vector2 p)
    {
        base.OnMouseMove(p);
        if (_dragging is not null)
        {
            int i = Rows.FindIndex(r => r.Key == _dragging);
            SetSlider(_dragging, i, p);
        }
    }

    public override void OnMouseUp(Vector2 p, MouseButton button)
    {
        if (_dragging is not null)
        {
            _dragging = null;
            Panel.ReleaseMouse();
            App.SaveLook();
            App.SaveSettings();
            return;
        }
        string? pressed = _pressed;
        _pressed = null;
        Invalidate();
        if (pressed == "close" && CloseRect.Contains(p)) { App.ClosePopups(); return; }
        var hit = HitRow(p);
        if (hit is null || hit.Value.Row.Key != pressed) return;
        var (row, i) = hit.Value;
        var s = App.Settings;
        switch (row.Key)
        {
            case "language":
            {
                var ctl = ControlRect(i, row.Kind);
                int idx = Array.FindIndex(L.Languages, l => l.Code == s.Language);
                int dir = p.X < ctl.CenterX && ctl.Contains(p) ? -1 : 1;
                idx = (idx + dir + L.Languages.Length) % L.Languages.Length;
                s.Language = L.Languages[idx].Code;
                break;
            }
            case "autohide":
            case "glass":
            case "monitor":
            {
                var ctl = ControlRect(i, row.Kind);
                CycleChoice(row.Key, p.X < ctl.CenterX && ctl.Contains(p) ? -1 : 1);
                break;
            }
            case "startup": s.StartWithWindows = !s.StartWithWindows; break;
            case "taskbar": s.ReplaceTaskbar = !s.ReplaceTaskbar; break;
            case "winkey": s.WinKeyOpensLauncher = !s.WinKeyOpensLauncher; break;
            case "tray": s.HostTrayIcons = !s.HostTrayIcons; break;
            case "capture": s.VisibleInCapture = !s.VisibleInCapture; break;
            case "living": s.LivingGlass = !s.LivingGlass; App.MarkAllDirty(); break;
            case "genie": s.GenieMinimize = !s.GenieMinimize; break;
            case "updates":
                if (Updater.State == Updater.UpdateState.Ready) App.RestartToUpdate();
                else Updater.CheckAsync();
                Invalidate();
                return;
            case "advanced":
                App.SaveLook();
                SystemStatus.Run("notepad.exe", $"\"{GlassLook.FilePath}\"");
                return;
        }
        App.ApplySettings();
        App.SaveSettings();
    }

    private static readonly string[] AutoHideModes = ["never", "maximized", "always"];

    /// <summary>Glass styles: how much the dock frosts and how milky it is.</summary>
    private static readonly (string Key, double Frost, double Tint)[] GlassStyles =
    [
        ("glass.clear", 0.4, 0.02),
        ("glass.frosted", 2.0, 0.07),
        ("glass.tinted", 3.0, 0.18),
    ];

    private static int CurrentStyle()
    {
        var look = App.Look;
        for (int i = 0; i < GlassStyles.Length; i++)
            if (Math.Abs(look.DockFrost - GlassStyles[i].Frost) < 0.05 && Math.Abs(look.DockTint - GlassStyles[i].Tint) < 0.005) return i;
        return -1; // tuned by hand
    }

    private static string ChoiceText(string key) => key switch
    {
        "autohide" => L.T("autohide." + App.Settings.AutoHide),
        "monitor" => L.T("monitor." + App.Settings.DockMonitor),
        "glass" => CurrentStyle() is int i and >= 0 ? L.T(GlassStyles[i].Key) : L.T("glass.custom"),
        _ => "",
    };

    private static void CycleChoice(string key, int dir)
    {
        switch (key)
        {
            case "autohide":
            {
                int idx = Array.IndexOf(AutoHideModes, App.Settings.AutoHide);
                if (idx < 0) idx = 1;
                App.Settings.AutoHide = AutoHideModes[(idx + dir + AutoHideModes.Length) % AutoHideModes.Length];
                break;
            }
            case "monitor":
                App.Settings.DockMonitor = App.Settings.DockMonitor == "follow" ? "primary" : "follow";
                App.DockMonitorChanged();
                break;
            case "glass":
            {
                int idx = CurrentStyle();
                idx = idx < 0 ? 0 : (idx + dir + GlassStyles.Length) % GlassStyles.Length;
                var st = GlassStyles[idx];
                App.Look = App.Look with { DockFrost = st.Frost, DockTint = st.Tint };
                App.SaveLook();
                App.MarkAllDirty();
                break;
            }
        }
    }

    private void SetSlider(string key, int i, Vector2 p)
    {
        var track = ControlRect(i, RowKind.Slider).Inflate(-10, 0);
        float v = Math.Clamp((p.X - track.X) / track.W, 0, 1);
        switch (key)
        {
            case "icons":
                App.Settings.IconSizeDip = Math.Round(34 + v * 30);
                App.RelayoutDock();
                break;
            case "magnify":
                App.Settings.MagnifyPercent = Math.Round(v * 36);
                App.MarkAllDirty();
                break;
            case "refraction":
                App.Look = App.Look with { Refraction = Math.Round(v * 2.0, 2) };
                App.MarkAllDirty();
                break;
        }
        Invalidate();
    }

    public override void OnKeyDown(int vk)
    {
        if (vk == Native.VK_ESCAPE) App.ClosePopups();
    }

    public override void OnDeactivated() => App.PopupDeactivated();
}
