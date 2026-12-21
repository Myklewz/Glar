using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace Glar;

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
        dc.Text(L.T("bg.apps"), new RectF(hx, G.Y + 12, G.W * 0.5f, 24), 17, dc.InkColor(0.97f), weight: FontWeight.SemiBold);
        if (icons.Count > 0)
        {
            // A count badge, or the full name of the tile under the mouse (names on tiles are short).
            string right = hover >= 0 && hover < icons.Count ? icons[hover].Name : icons.Count.ToString(CultureInfo.CurrentCulture);
            dc.Text(right, new RectF(G.X + G.W * 0.42f, G.Y + 13, G.W * 0.58f - Pad - 4, 22), 12, dc.InkColor(0.55f), HAlign.Right);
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
            // Icons sit on the glass; the tile under the mouse rises.
            if (over) Ui.Raised(dc, r, 18, 1f, true, _pressed == i);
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
                var disc = RectF.FromCenter(r.CenterX, r.Y + 31, 36, 36);
                Ui.Raised(dc, disc, 18, 0.9f);
                float px = ic.Icon is null ? 20 : MathF.Min(24, ic.Icon.Width / Panel.Scale);
                if (ic.Icon is not null) dc.Image(ic.Icon, RectF.FromCenter(r.CenterX, r.Y + 31, px, px));
            }
            dc.Text(ShortName(ic.Name), new RectF(r.X + 6, r.Bottom - 28, r.W - 12, 20), 11.5f, dc.InkColor(over ? 0.96f : 0.78f), HAlign.Center);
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
    private const float Wd = 360, Pad = 18, HeadH = 54, CapH = 50, OutH = 46, DevH = 40, MediaH = 108, LinkH = 40, Gap = 12;
    private bool _dragging;
    private string? _pressed;
    private int _version = -1;
    // The output list folds open under the output row.
    private bool _outputsOpen;
    private List<SystemStatus.AudioOutput> _outputs = new();

    private float OutputsH => _outputsOpen ? _outputs.Count * DevH + 6 : 0;

    public override void OnHidden()
    {
        base.OnHidden();
        _outputsOpen = false;
    }

    private static string DeviceGlyph(string name)
    {
        string n = name.ToLowerInvariant();
        return n.Contains("headphone") || n.Contains("headset") || n.Contains("kopfh") || n.Contains("casque") || n.Contains("auricular") || n.Contains("fone")
            ? "\uE7F6" : Glyphs.Volume3;
    }

    private bool HasMedia => App.Status.Media is { } m && (m.Title.Length > 0 || m.Artist.Length > 0);

    public override float CornerRadius => 28;
    public override Vector2 Measure() => new(Wd, HeadH + CapH + 8 + OutH + OutputsH + Gap + (HasMedia ? MediaH + Gap : 0) + LinkH + 10);

    private RectF SliderRect => new(G.X + Pad, G.Y + HeadH, G.W - 2 * Pad, CapH);
    private RectF MuteRect => new(SliderRect.X, SliderRect.Y, CapH + 4, CapH);
    private RectF OutputRect => new(G.X + Pad, SliderRect.Bottom + 8, G.W - 2 * Pad, OutH);
    private RectF DeviceRect(int i) => new(OutputRect.X + 4, OutputRect.Bottom + 4 + i * DevH, OutputRect.W - 8, DevH);
    private RectF MediaRect => new(G.X + Pad, OutputRect.Bottom + OutputsH + Gap, G.W - 2 * Pad, MediaH);
    private RectF PrevRect => new(MediaRect.X + 98, MediaRect.Bottom - 46, 34, 34);
    private RectF PlayRect => new(PrevRect.Right + 6, PrevRect.Y - 3, 40, 40);
    private RectF NextRect => new(PlayRect.Right + 6, PrevRect.Y, 34, 34);
    private RectF SettingsRect => new(G.X + 10, G.Bottom - 10 - LinkH, G.W - 20, LinkH);

    public override bool Update(float dt)
    {
        if (App.Status.Version != _version) { _version = App.Status.Version; Invalidate(); }
        return false;
    }

    public override void Draw(DrawContext dc)
    {
        var s = App.Status;
        dc.Text(L.T("volume"), new RectF(G.X + Pad + 2, G.Y + 16, G.W - 2 * Pad, 26), 17, dc.InkColor(0.97f), weight: FontWeight.SemiBold);

        var sr = SliderRect;
        Ui.Capsule(dc, sr, s.Muted ? 0 : s.Volume, s.VolumeGlyph, s.Muted ? "—" : $"{(int)Math.Round(s.Volume * 100)}",
            Hover(sr) || _dragging, s.Muted);

        // Where the sound goes: the current output; click to choose another.
        var or = OutputRect;
        bool oh = Hover(or);
        Ui.Raised(dc, or, 16, 0.75f, oh, _pressed == "output");
        Ui.Disc(dc, new RectF(or.X + 8, or.CenterY - 15, 30, 30), DeviceGlyph(s.AudioDevice), 0, 13);
        dc.Text(s.AudioDevice, new RectF(or.X + 48, or.Y, or.W - 84, or.H), 13, dc.InkColor(0.94f), weight: FontWeight.Medium);
        dc.Glyph(_outputsOpen ? Glyphs.ChevronUp : "\uE70D", new RectF(or.Right - 34, or.Y, 26, or.H), 10, dc.InkColor(oh ? 0.9f : 0.55f));
        if (_outputsOpen)
        {
            for (int i = 0; i < _outputs.Count; i++)
            {
                var o = _outputs[i];
                var r = DeviceRect(i);
                bool cur = o.Id == s.AudioDeviceId;
                Ui.HoverFill(dc, r, 12, Hover(r), _pressed == "dev" + i);
                dc.Glyph(DeviceGlyph(o.Name), new RectF(r.X + 8, r.Y, 30, r.H), 13, cur ? Ui.Accent : dc.InkColor(0.65f));
                dc.Text(o.Name, new RectF(r.X + 44, r.Y, r.W - 80, r.H), 12.5f, dc.InkColor(cur ? 0.97f : 0.78f), weight: cur ? FontWeight.SemiBold : FontWeight.Normal);
                if (cur) dc.Glyph("\uE73E", new RectF(r.Right - 34, r.Y, 26, r.H), 12, Ui.Accent);
            }
        }

        if (HasMedia)
        {
            var m = s.Media!;
            var card = MediaRect;
            Ui.Card(dc, card, 20);
            var art = new RectF(card.X + 14, card.Y + 14, 72, 72);
            dc.Glow(art, 14, new Color4(0, 0, 0, 0.35f), 8, 5, 3);
            if (m.Art is not null) dc.ImageRound(m.Art, art, 14);
            else
            {
                dc.FillRoundGradient(art, 14, (0, Ui.WithAlpha(Ui.Accent, 0.9f)), (1, Ui.WithAlpha(Ui.Accent, 0.55f)));
                dc.Glyph(Glyphs.Music, art, 26, new Color4(1, 1, 1, 0.95f));
            }
            Ui.RaisedRim(dc, art, 14, 0.8f);
            float tx = card.X + 100, tw = card.W - 114;
            dc.Text(m.Title, new RectF(tx, card.Y + 14, tw, 22), 14.5f, dc.InkColor(0.97f), weight: FontWeight.SemiBold);
            dc.Text(m.Artist, new RectF(tx, card.Y + 35, tw, 20), 12, dc.InkColor(0.6f));
            if (m.Duration > 0)
            {
                var bar = new RectF(tx + 132, PrevRect.CenterY - 2, card.Right - 14 - (tx + 132), 4);
                if (bar.W > 20)
                {
                    dc.FillRound(bar, 2, dc.InkColor(0.16f));
                    dc.FillRound(bar with { W = Math.Max(4, bar.W * (float)m.Progress) }, 2, dc.InkColor(0.85f));
                }
            }
            Ui.RoundButton(dc, PrevRect, Glyphs.Previous, 13, Hover(PrevRect), _pressed == "prev");
            Ui.RoundButton(dc, PlayRect, m.Playing ? Glyphs.Pause : Glyphs.Play, 15, Hover(PlayRect), _pressed == "play", accent: true);
            Ui.RoundButton(dc, NextRect, Glyphs.Next, 13, Hover(NextRect), _pressed == "next");
        }

        Ui.LinkRow(dc, SettingsRect, Glyphs.Settings, L.T("sound.settings"), Hover(SettingsRect), _pressed == "settings");
    }

    private string? HitButton(Vector2 p)
    {
        if (MuteRect.Contains(p)) return "mute";
        if (OutputRect.Contains(p)) return "output";
        if (_outputsOpen)
            for (int i = 0; i < _outputs.Count; i++) if (DeviceRect(i).Contains(p)) return "dev" + i;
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
        if (SliderRect.Contains(p) && !MuteRect.Contains(p))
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
            case "output":
                _outputsOpen = !_outputsOpen;
                if (_outputsOpen) _outputs = App.Status.Outputs();
                break;
            case { } d when d.StartsWith("dev", StringComparison.Ordinal) && int.TryParse(d[3..], out int k) && k < _outputs.Count:
                App.Status.SetOutput(_outputs[k].Id);
                _outputsOpen = false;
                break;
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
    private const float Wd = 360, Pad = 18, StatusH = 92, DiscD = 52;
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

    public override float CornerRadius => 28;
    public override Vector2 Measure() => new(Wd, StatusH + 18 + DiscD + 46 + Pad);

    private RectF ButtonRect(int i)
    {
        int n = Buttons.Count;
        float slot = (G.W - 2 * Pad) / n;
        float cx = G.X + Pad + slot * (i + 0.5f);
        return new RectF(cx - DiscD / 2, G.Y + StatusH + 18, DiscD, DiscD);
    }

    private float LabelW => (G.W - 2 * Pad) / Buttons.Count - 6;

    public override bool Update(float dt)
    {
        if (App.Status.Version != _version) { _version = App.Status.Version; Invalidate(); }
        return false;
    }

    public override void Draw(DrawContext dc)
    {
        var s = App.Status;
        bool ok = s.Network != SystemStatus.NetKind.None;
        var disc = new RectF(G.X + Pad, G.Y + 20, 52, 52);
        Ui.Disc(dc, disc, s.NetworkGlyph, ok ? 1 : 0, 21);

        string title = s.Network switch
        {
            SystemStatus.NetKind.Wifi => s.Ssid.Length > 0 ? s.Ssid : "Wi‑Fi",
            SystemStatus.NetKind.Ethernet => L.T("ethernet"),
            _ => L.T("not.connected"),
        };
        string sub = !ok ? L.T("network") : !s.Internet ? L.T("no.internet")
            : s.Network == SystemStatus.NetKind.Wifi ? L.T("signal", s.SignalBars) : L.T("connected.to", s.Ssid);
        float tx = disc.Right + 14, tw = G.Right - Pad - tx - (s.Network == SystemStatus.NetKind.Wifi ? 40 : 0);
        dc.Text(title, new RectF(tx, disc.Y + 4, tw, 24), 16.5f, dc.InkColor(0.97f), weight: FontWeight.SemiBold);
        // A status light: green when online, amber without internet.
        float sx = tx + 4;
        if (ok)
        {
            var light = s.Internet ? new Color4(0.24f, 0.86f, 0.52f, 1) : new Color4(1f, 0.72f, 0.25f, 1);
            var dot = RectF.FromCenter(sx, disc.Y + 38, 7, 7);
            dc.Glow(dot, 3.5f, Ui.WithAlpha(light, 0.8f), 5, 4);
            dc.FillRound(dot, 3.5f, light);
            sx += 9;
        }
        else sx -= 4;
        dc.Text(sub, new RectF(sx, disc.Y + 28, G.Right - Pad - sx, 20), 12, dc.InkColor(0.6f));

        if (s.Network == SystemStatus.NetKind.Wifi)
        {
            float bx = G.Right - Pad - 28, by = disc.CenterY + 10;
            for (int i = 0; i < 5; i++)
            {
                float h = 5 + i * 4;
                dc.FillRound(new RectF(bx + i * 6, by - h, 4, h), 2, i < s.SignalBars ? dc.InkColor(0.92f) : dc.InkColor(0.18f));
            }
        }

        Ui.Divider(dc, G.X + Pad, G.Right - Pad, G.Y + StatusH + 2);

        var buttons = Buttons;
        for (int i = 0; i < buttons.Count; i++)
        {
            var r = ButtonRect(i);
            bool hover = Hover(r.Inflate(6, 4) with { H = r.H + 44 });
            Ui.DiscAction(dc, r, buttons[i].Glyph, buttons[i].Text, 0, hover, _pressed == buttons[i].Key && hover, LabelW);
        }
    }

    private string? Hit(Vector2 p)
    {
        var b = Buttons;
        for (int i = 0; i < b.Count; i++)
        {
            var r = ButtonRect(i);
            if ((r.Inflate(6, 4) with { H = r.H + 44 }).Contains(p)) return b[i].Key;
        }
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
    private const float Wd = 360, Pad = 18, ClockH = 104, CellW = 46, CellH = 38, LinkH = 40;
    private DateTime _month = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private int _second = -1;
    private string? _pressed;

    public override float CornerRadius => 28;
    public override Vector2 Measure() => new(Wd, ClockH + 8 + 36 + 8 + 24 + 6 * CellH + 8 + LinkH + 10);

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
    private float NavY => G.Y + ClockH + 8;
    private RectF PrevRect => new(G.Right - Pad - 70, NavY, 34, 34);
    private RectF NextRect => new(G.Right - Pad - 34, NavY, 34, 34);
    private RectF TitleRect => new(GridX - 2, NavY, 200, 34);
    private RectF SettingsRect => new(G.X + 10, G.Bottom - 10 - LinkH, G.W - 20, LinkH);

    public override void Draw(DrawContext dc)
    {
        var now = DateTime.Now;
        var c = L.Culture;

        // The time, large and light, straight on the glass; the date under it in the accent.
        string time = now.ToString("t", c);
        // Seconds trail the time, quieter; 12-hour clocks end in AM/PM, so they go without.
        string secs = c.DateTimeFormat.ShortTimePattern.Contains('t') ? "" : now.ToString(":ss", c);
        float tw = dc.MeasureText(time, 44, FontWeight.SemiLight);
        dc.Text(time, new RectF(G.X + Pad, G.Y + 12, tw + 4, 58), 44, dc.InkColor(0.97f), weight: FontWeight.SemiLight);
        dc.Text(secs, new RectF(G.X + Pad + tw + 2, G.Y + 32, 60, 30), 17, dc.InkColor(0.42f), weight: FontWeight.Normal);
        string longDate = now.ToString("D", c);
        if (longDate.Length > 0) longDate = char.ToUpper(longDate[0], c) + longDate[1..];
        dc.Text(longDate, new RectF(G.X + Pad + 2, G.Y + 68, G.W - 2 * Pad, 22), 13.5f, Ui.Accent, weight: FontWeight.SemiBold);
        Ui.Divider(dc, G.X + Pad, G.Right - Pad, G.Y + ClockH);

        string month = _month.ToString("Y", c);
        if (month.Length > 0) month = char.ToUpper(month[0], c) + month[1..];
        Ui.HoverFill(dc, TitleRect, 10, Hover(TitleRect), _pressed == "title");
        dc.Text(month, TitleRect.Offset(10, 0), 14.5f, dc.InkColor(0.96f), weight: FontWeight.SemiBold);
        Ui.RoundButton(dc, PrevRect, Glyphs.ChevronUp, 11, Hover(PrevRect), _pressed == "prev");
        Ui.RoundButton(dc, NextRect, "\uE70D", 11, Hover(NextRect), _pressed == "next");

        // Weekday header, starting on the culture's first day.
        var first = c.DateTimeFormat.FirstDayOfWeek;
        float y = NavY + 40;
        for (int i = 0; i < 7; i++)
        {
            var day = (DayOfWeek)(((int)first + i) % 7);
            string name = c.DateTimeFormat.GetShortestDayName(day).ToUpper(c);
            dc.Text(name, new RectF(GridX + i * CellW, y, CellW, 22), 10.5f, dc.InkColor(0.42f), HAlign.Center, FontWeight.SemiBold);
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
            bool weekend = d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
            var dot = RectF.FromCenter(cell.CenterX, cell.CenterY, 32, 32);
            if (today) Ui.AccentSurface(dc, dot, 16);
            else if (Hover(cell)) Ui.Raised(dc, dot, 16, 0.8f);
            var ink = today ? new Color4(1, 1, 1, 1) : dc.InkColor(!inMonth ? 0.24f : weekend ? 0.58f : 0.92f);
            dc.Text(d.Day.ToString(c), cell, 13, ink, HAlign.Center, today ? FontWeight.Bold : FontWeight.Normal);
        }

        Ui.LinkRow(dc, SettingsRect, Glyphs.Calendar, L.T("date.settings"), Hover(SettingsRect), _pressed == "settings");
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

    private float RowW => Math.Max(1, PerRow) * CardW + (Math.Max(1, PerRow) - 1) * Gap;

    // With a now-playing strip the panel is at least wide enough for the track and artist.
    public override Vector2 Measure() =>
        new(Math.Max(RowW, Media is null ? 0 : 340) + 2 * Pad,
            Top + Math.Max(1, RowsCount) * CardH + (Math.Max(1, RowsCount) - 1) * Gap + 2 * Pad);

    private RectF Card(int i)
    {
        int row = i / Math.Max(1, PerRow), col = i % Math.Max(1, PerRow);
        float x0 = G.X + (G.W - RowW) / 2;
        return new RectF(x0 + col * (CardW + Gap), G.Y + Pad + Top + row * (CardH + Gap), CardW, CardH);
    }

    /// <summary>The kept picture of a minimised window, where Windows has no live preview.</summary>
    private static IconImage? Still(TrackedWindow w) => Native.IsIconic(w.Handle) ? App.Engine.GeniePreview(w.Handle, 440) : null;

    private RectF MediaRect => new(G.X + Pad, G.Y + Pad, G.W - 2 * Pad, MediaH);
    private RectF NextRect => new(MediaRect.Right - 44, MediaRect.Y + 18, 36, 36);
    private RectF PlayRect => new(NextRect.X - 42, MediaRect.Y + 16, 40, 40);
    private RectF PrevRect => new(PlayRect.X - 40, MediaRect.Y + 18, 36, 36);

    private void DrawMedia(DrawContext dc, SystemStatus.MediaInfo m)
    {
        var card = MediaRect;
        Ui.Card(dc, card, 16);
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
            var (win, thumb) = _cards[i];
            if (thumb == 0) continue;
            bool still = Still(win) is not null;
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
                fVisible = visible && !still ? 1 : 0,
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
            Ui.Raised(dc, c, 16, hover ? 1f : 0.7f, hover);
            if (w.Handle == App.Windows.Foreground) dc.StrokeRound(c.Inflate(-0.75f), 16, Ui.WithAlpha(Ui.Accent, 0.9f), 1.5f);
            var icon = App.Icons.Get(w.App.IconSource, 32);
            if (icon is not null) dc.Image(icon, new RectF(c.X + 10, c.Y + 9, 18, 18));
            dc.Text(string.IsNullOrWhiteSpace(w.Title) ? w.App.Name : w.Title, new RectF(c.X + 34, c.Y + 4, c.W - 72, 28), 12, dc.InkColor(0.92f));
            // Under the live thumbnail, in case DWM can't draw one (minimised UWP apps, for example).
            var thumbArea = new RectF(c.X + 8, c.Y + 38, c.W - 16, ThumbH);
            Ui.Inset(dc, thumbArea, 10, false);
            if (Still(w) is { } still)
            {
                float k = MathF.Min(thumbArea.W / still.Width, thumbArea.H / still.Height);
                dc.ImageRound(still, RectF.FromCenter(thumbArea.CenterX, thumbArea.CenterY, still.Width * k, still.Height * k), 6);
            }
            else if (icon is not null) dc.Image(icon, RectF.FromCenter(thumbArea.CenterX, thumbArea.CenterY, 40, 40), 0.6f);
            if (hover)
            {
                var cr = CloseRect(i);
                if (Hover(cr)) dc.FillRoundGradient(cr, 9, (0, new Color4(0.95f, 0.32f, 0.28f, 1)), (1, new Color4(0.80f, 0.16f, 0.14f, 1)));
                else Ui.Raised(dc, cr, 9, 1f);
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
    // Two columns, General and Look. Each starts with on/off tiles (like the Background
    // apps tiles), then a card with the pickers and sliders.
    private const float ColW = 470, ColGap = 26, Pad = 24, TitleH = 60, SectionH = 28;
    private const float TileGap = 10, TileH = 96, CardPad = 6, RowInline = 52, RowStacked = 78, RowSlider = 66, FooterH = 44;
    private const float Wd = 2 * ColW + ColGap + 2 * Pad;
    private static float TileW => (ColW - 2 * TileGap) / 3;

    private enum Kind { Toggle, Action, Language, Segments, Slider }
    private sealed record Elem(string Key, Kind Kind, RectF Rect, string Label, string? Glyph = null, string? Hint = null, string[]? Options = null);

    private readonly Dictionary<string, Smooth> _anim = new();
    private string? _pressed;
    private string? _dragging;

    private static string[] Tiles(int col) => col == 0
        ? ["startup", "taskbar", "winkey", "tray", "capture", "updates"]
        : ["living", "genie", "advanced"];

    private static string[] CardRows(int col) => col == 0
        ? ["language", "monitor", "autohide"]
        : ["glass", "icons", "magnify", "refraction"];

    private static (string Label, string Glyph, string? Hint, Kind Kind) TileInfo(string key) => key switch
    {
        "startup" => (L.T("start.with.windows"), Glyphs.Power, null, Kind.Toggle),
        "taskbar" => (L.T("replace.taskbar"), Glyphs.Apps, null, Kind.Toggle),
        "winkey" => (L.T("win.key"), Glyphs.Search, null, Kind.Toggle),
        "tray" => (L.T("host.tray"), Glyphs.More, L.T("restart.needed"), Kind.Toggle),
        "capture" => (L.T("capture.visible"), Glyphs.Camera, L.T("capture.hint"), Kind.Toggle),
        "updates" => (L.T("updates"), Glyphs.Restart, UpdateHint(), Kind.Action),
        "living" => (L.T("living"), Glyphs.Color, L.T("living.hint"), Kind.Toggle),
        "genie" => (L.T("genie"), Glyphs.Genie, L.T("genie.hint"), Kind.Toggle),
        _ => (L.T("advanced.look").TrimEnd('…', '.'), Glyphs.Settings, null, Kind.Action),
    };

    private static float RowHeight(string key) => key switch
    {
        "language" => RowInline,
        "monitor" or "autohide" or "glass" => RowStacked,
        _ => RowSlider,
    };

    private static float ColumnHeight(int col)
    {
        int tileRows = (int)Math.Ceiling(Tiles(col).Length / 3.0);
        return SectionH + tileRows * (TileH + TileGap) + 2 * CardPad + CardRows(col).Sum(RowHeight);
    }

    public override float CornerRadius => 26;
    public override Vector2 Measure() => new(Wd, TitleH + Math.Max(ColumnHeight(0), ColumnHeight(1)) + FooterH + 8);

    private RectF CloseRect => new(G.Right - Pad - 30, G.Y + 16, 34, 32);

    /// <summary>Where everything is, worked out from the glass rectangle.</summary>
    private List<Elem> Layout()
    {
        var list = new List<Elem>();
        for (int col = 0; col < 2; col++)
        {
            float x = G.X + Pad + col * (ColW + ColGap);
            float y = G.Y + TitleH + SectionH;
            var tiles = Tiles(col);
            for (int i = 0; i < tiles.Length; i++)
            {
                var (label, glyph, hint, kind) = TileInfo(tiles[i]);
                var r = new RectF(x + (i % 3) * (TileW + TileGap), y + (i / 3) * (TileH + TileGap), TileW, TileH);
                list.Add(new Elem(tiles[i], kind, r, label, glyph, hint));
            }
            y += (int)Math.Ceiling(tiles.Length / 3.0) * (TileH + TileGap) + CardPad;
            foreach (var key in CardRows(col))
            {
                float h = RowHeight(key);
                var r = new RectF(x, y, ColW, h);
                list.Add(key switch
                {
                    "language" => new Elem(key, Kind.Language, r, L.T("language"), Glyphs.Globe),
                    "monitor" => new Elem(key, Kind.Segments, r, L.T("monitor"), Glyphs.Monitor, Options: ["monitor.follow", "monitor.primary"]),
                    "autohide" => new Elem(key, Kind.Segments, r, L.T("autohide"), Glyphs.Apps, Options: AutoHideModes.Select(m => "autohide." + m).ToArray()),
                    "glass" => new Elem(key, Kind.Segments, r, L.T("glass.style"), Glyphs.Color, Options: GlassStyles.Select(g => g.Key).ToArray()),
                    "icons" => new Elem(key, Kind.Slider, r, L.T("icon.size")),
                    "magnify" => new Elem(key, Kind.Slider, r, L.T("magnify")),
                    _ => new Elem(key, Kind.Slider, r, L.T("refraction")),
                });
                y += h;
            }
        }
        return list;
    }

    private static RectF CardRect(List<Elem> els, int col)
    {
        var rows = els.Where(e => e.Kind is Kind.Language or Kind.Segments or Kind.Slider && CardRows(col).Contains(e.Key)).ToList();
        float top = rows.Min(e => e.Rect.Y) - CardPad, bottom = rows.Max(e => e.Rect.Bottom) + CardPad;
        return new RectF(rows[0].Rect.X, top, ColW, bottom - top);
    }

    // Pieces of a card row.
    private static RectF SegmentsRect(RectF r) => new(r.X + 12, r.Y + 34, r.W - 24, 34);
    private static RectF SegmentRect(RectF r, int i, int n)
    {
        var s = SegmentsRect(r).Inflate(-3);
        float w = s.W / n;
        return new RectF(s.X + i * w, s.Y, w, s.H);
    }
    private static RectF SliderTrack(RectF r) => new(r.X + 22, r.Y + 34, r.W - 44, 24);
    private static RectF LanguageRect(RectF r) => new(r.Right - 12 - 200, r.Y + 9, 200, r.H - 18);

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

    private static string SliderText(string key) => key switch
    {
        "icons" => $"{App.Settings.IconSizeDip:0}",
        "magnify" => $"{App.Settings.MagnifyPercent:0} %",
        "refraction" => $"{App.Look.Refraction:0.0}",
        _ => "",
    };

    private static int SegmentValue(string key) => key switch
    {
        "monitor" => App.Settings.DockMonitor == "follow" ? 0 : 1,
        "autohide" => Math.Max(0, Array.IndexOf(AutoHideModes, App.Settings.AutoHide)),
        "glass" => CurrentStyle(),
        _ => -1,
    };

    public override bool Update(float dt)
    {
        bool moving = false;
        if (Updater.State != _shownUpdateState)
        {
            _shownUpdateState = Updater.State;
            Invalidate();
        }
        foreach (var key in Tiles(0).Concat(Tiles(1)))
        {
            if (!_anim.TryGetValue(key, out var a)) a = new Smooth(ToggleValue(key) ? 1 : 0, 14);
            a.Target = ToggleValue(key) ? 1 : 0;
            moving |= a.Step(dt);
            _anim[key] = a;
        }
        foreach (var key in new[] { "monitor", "autohide", "glass" })
        {
            float target = Math.Max(0, SegmentValue(key));
            string k = "seg." + key;
            if (!_anim.TryGetValue(k, out var a)) a = new Smooth(target, 18);
            a.Target = target;
            moving |= a.Step(dt);
            _anim[k] = a;
        }
        return moving;
    }

    // Before the first update a tile simply shows its current state.
    private float Anim(string key) => _anim.TryGetValue(key, out var a) ? a.Value
        : key.StartsWith("seg.", StringComparison.Ordinal) ? Math.Max(0, SegmentValue(key[4..]))
        : ToggleValue(key) ? 1 : 0;

    public override void Draw(DrawContext dc)
    {
        dc.Text(L.T("glass.settings"), new RectF(G.X + Pad + 2, G.Y + 12, G.W - 2 * Pad - 40, 40), 20, dc.InkColor(0.96f), weight: FontWeight.SemiBold);
        Ui.HoverFill(dc, CloseRect, 10, Hover(CloseRect), _pressed == "close");
        dc.Glyph(Glyphs.Close, CloseRect, 11, dc.InkColor(0.85f));

        var els = Layout();
        string? hint = null;
        for (int col = 0; col < 2; col++)
        {
            float x = G.X + Pad + col * (ColW + ColGap);
            dc.Text(L.T(col == 0 ? "settings.general" : "settings.look").ToUpperInvariant(), new RectF(x + 4, G.Y + TitleH - 2, ColW, SectionH - 6),
                11, dc.InkColor(0.5f), weight: FontWeight.SemiBold);
            var card = CardRect(els, col);
            Ui.Card(dc, card);
        }

        foreach (var e in els)
        {
            bool hover = Hover(e.Rect);
            switch (e.Kind)
            {
                case Kind.Toggle:
                case Kind.Action:
                    DrawTile(dc, e, hover);
                    if (hover) hint = e.Hint ?? e.Label;
                    break;
                case Kind.Language:
                {
                    DrawRowLabel(dc, e, e.Rect.Y, e.Rect.H);
                    var ctl = LanguageRect(e.Rect);
                    bool over = Hover(ctl);
                    Ui.Raised(dc, ctl, 11, 0.9f, over);
                    dc.Glyph(Glyphs.ChevronLeft, new RectF(ctl.X, ctl.Y, 30, ctl.H), 9, dc.InkColor(0.7f));
                    dc.Glyph(Glyphs.ChevronRight, new RectF(ctl.Right - 30, ctl.Y, 30, ctl.H), 9, dc.InkColor(0.7f));
                    dc.Text(L.LanguageName(App.Settings.Language), ctl.Inflate(-30, 0), 13, dc.InkColor(0.95f), HAlign.Center, FontWeight.SemiBold);
                    break;
                }
                case Kind.Segments:
                    DrawRowLabel(dc, e, e.Rect.Y + 4, 28);
                    DrawSegments(dc, e);
                    break;
                case Kind.Slider:
                {
                    DrawRowLabel(dc, e, e.Rect.Y + 4, 28);
                    dc.Text(SliderText(e.Key), new RectF(e.Rect.Right - 112, e.Rect.Y + 4, 96, 28), 12, dc.InkColor(0.55f), HAlign.Right);
                    var track = SliderTrack(e.Rect);
                    Ui.Slider(dc, track, SliderValue(e.Key), Hover(track.Inflate(0, 6)) || _dragging == e.Key);
                    break;
                }
            }
        }

        // Card rows are split by hairlines.
        for (int i = 1; i < els.Count; i++)
        {
            var a = els[i - 1];
            var b = els[i];
            bool rows = a.Kind is Kind.Language or Kind.Segments or Kind.Slider && b.Kind is Kind.Language or Kind.Segments or Kind.Slider;
            if (rows && Math.Abs(a.Rect.X - b.Rect.X) < 1) Ui.Divider(dc, b.Rect.X + 16, b.Rect.Right - 16, b.Rect.Y);
        }

        // The footer explains the tile under the mouse; otherwise the version.
        var ver = typeof(App).Assembly.GetName().Version;
        string footer = hint ?? $"Glar {ver?.Major}.{ver?.Minor}.{ver?.Build}  ·  Ctrl+Alt+S = {L.T("screenshot")}";
        dc.Text(footer, new RectF(G.X + Pad, G.Bottom - FooterH - 2, G.W - 2 * Pad, FooterH - 8), 11.5f, dc.InkColor(hint is null ? 0.45f : 0.7f), HAlign.Center);
    }

    private static void DrawRowLabel(DrawContext dc, Elem e, float y, float h)
    {
        dc.Text(e.Label, new RectF(e.Rect.X + 18, y, e.Rect.W * 0.6f, h), 13.5f, dc.InkColor(0.93f), weight: FontWeight.SemiBold);
    }

    private void DrawTile(DrawContext dc, Elem e, bool hover)
    {
        float on = e.Kind == Kind.Toggle ? Anim(e.Key) : 0;
        Ui.Tile(dc, e.Rect, e.Glyph ?? Glyphs.Settings, e.Label, on, hover, _pressed == e.Key && hover, e.Kind == Kind.Action);
    }

    private void DrawSegments(DrawContext dc, Elem e)
    {
        var opts = e.Options!;
        var bar = SegmentsRect(e.Rect);
        Ui.Inset(dc, bar, 12, false);
        int cur = SegmentValue(e.Key);
        if (cur >= 0)
        {
            // The selection slides between the options.
            float pos = Anim("seg." + e.Key);
            var a = SegmentRect(e.Rect, 0, opts.Length);
            var sel = a with { X = a.X + pos * a.W };
            Ui.Raised(dc, sel.Inflate(-1), 9, 1.3f);
        }
        for (int i = 0; i < opts.Length; i++)
        {
            var sr = SegmentRect(e.Rect, i, opts.Length);
            if (i != cur && Hover(sr)) dc.FillRound(sr, 9, dc.InkColor(0.06f));
            dc.Text(L.T(opts[i]), sr.Inflate(-6, 0), 12, dc.InkColor(i == cur ? 0.96f : 0.62f), HAlign.Center,
                i == cur ? FontWeight.SemiBold : FontWeight.Normal);
        }
    }

    private Elem? HitElem(Vector2 p) => Layout().FirstOrDefault(e => e.Rect.Contains(p));

    public override void OnMouseDown(Vector2 p, MouseButton button)
    {
        if (button != MouseButton.Left) return;
        if (CloseRect.Contains(p)) { _pressed = "close"; Invalidate(); return; }
        var e = HitElem(p);
        if (e is null) return;
        if (e.Kind == Kind.Slider && SliderTrack(e.Rect).Inflate(8, 8).Contains(p))
        {
            _dragging = e.Key;
            Panel.CaptureMouse();
            SetSlider(e, p);
            return;
        }
        _pressed = e.Key;
        Invalidate();
    }

    public override void OnMouseMove(Vector2 p)
    {
        base.OnMouseMove(p);
        if (_dragging is not null && Layout().FirstOrDefault(x => x.Key == _dragging) is { } e) SetSlider(e, p);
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
        var e = HitElem(p);
        if (e is null || e.Key != pressed) return;
        var s = App.Settings;
        switch (e.Key)
        {
            case "language":
            {
                var ctl = LanguageRect(e.Rect);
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
                int n = e.Options!.Length;
                for (int i = 0; i < n; i++)
                    if (SegmentRect(e.Rect, i, n).Contains(p)) SelectSegment(e.Key, i);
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
            default:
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

    private static void SelectSegment(string key, int i)
    {
        switch (key)
        {
            case "autohide":
                App.Settings.AutoHide = AutoHideModes[i];
                break;
            case "monitor":
            {
                string v = i == 0 ? "follow" : "primary";
                if (App.Settings.DockMonitor == v) return;
                App.Settings.DockMonitor = v;
                App.DockMonitorChanged();
                break;
            }
            case "glass":
            {
                var st = GlassStyles[i];
                App.Look = App.Look with { DockFrost = st.Frost, DockTint = st.Tint };
                App.SaveLook();
                App.MarkAllDirty();
                break;
            }
        }
    }

    private void SetSlider(Elem e, Vector2 p)
    {
        var track = SliderTrack(e.Rect);
        float v = Math.Clamp((p.X - track.X) / track.W, 0, 1);
        switch (e.Key)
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
