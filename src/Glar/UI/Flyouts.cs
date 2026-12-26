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
    private const float TileW = 78, TileH = 82, Gap = 8, Pad = 14, HeaderH = 52;
    private int _pressed = -1;

    private List<TrayIcon> Icons => App.Tray?.Snapshot().Take(48).ToList() ?? new();
    /// <summary>Four across, more when there are many, so the panel grows wider before it grows tall.</summary>
    private static float ColsFor(int n) => n <= 16 ? 4 : n <= 30 ? 6 : 8;
    private float Cols => ColsFor(Icons.Count);

    private float Wd => Cols * TileW + (Cols - 1) * Gap + 2 * Pad;
    private static int RowsFor(int n) => Math.Max(1, (int)Math.Ceiling(n / ColsFor(n)));

    private const float DriveH = 44;
    private string? _ejectFailed;
    private List<SystemStatus.Drive> Drives => App.Status.Drives;
    private float DrivesTop => G.Y + HeaderH + RowsFor(Icons.Count) * (TileH + Gap) - Gap + 10;
    private float DrivesH => Drives.Count == 0 ? 0 : 10 + 26 + Drives.Count * DriveH;
    private RectF DriveRow(int i) => new(G.X + Pad, DrivesTop + 36 + i * DriveH, G.W - 2 * Pad, DriveH - 4);
    private RectF EjectRect(int i) { var r = DriveRow(i); return new RectF(r.Right - 86, r.Y + 6, 80, r.H - 12); }

    public override Vector2 Measure() => new(Wd, HeaderH + RowsFor(Icons.Count) * (TileH + Gap) - Gap + Pad + DrivesH);

    private RectF Row(int i)
    {
        int cols = (int)Cols, row = i / cols, col = i % cols;
        return new RectF(G.X + Pad + col * (TileW + Gap), G.Y + HeaderH + row * (TileH + Gap), TileW, TileH);
    }

    private int _version = -1;
    private bool _fresh = true;

    public override void OnHidden()
    {
        base.OnHidden();
        _fresh = true;
    }

    public override bool Update(float dt)
    {
        if (_fresh && Panel.IsShown) { _fresh = false; App.FindTrayApps(); }
        int v = (App.Tray?.Version ?? 0) * 31 + App.Status.Drives.Count;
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
        DrawDrives(dc);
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

    private void DrawDrives(DrawContext dc)
    {
        if (Drives.Count == 0) return;
        float y = DrivesTop;
        Ui.Divider(dc, G.X + Pad, G.Right - Pad, y + 4);
        dc.Text(L.T("drives"), new RectF(G.X + Pad + 4, y + 10, G.W - 2 * Pad, 22), 12, dc.InkColor(0.5f), weight: FontWeight.SemiBold);
        for (int i = 0; i < Drives.Count; i++)
        {
            var d = Drives[i];
            var r = DriveRow(i);
            Ui.Disc(dc, new RectF(r.X + 4, r.CenterY - 16, 32, 32), "\uE88E", 0, 14);
            bool failed = _ejectFailed == d.Root;
            string sub = failed ? L.T("eject.busy") : FormatSize(d.Size);
            dc.Text(d.Label, new RectF(r.X + 46, r.Y + 2, r.W - 140, 20), 13, dc.InkColor(0.94f), weight: FontWeight.Medium);
            dc.Text(sub, new RectF(r.X + 46, r.Y + 20, r.W - 140, 16), 11, failed ? new Color4(1f, 0.55f, 0.45f, 1) : dc.InkColor(0.5f));
            var er = EjectRect(i);
            Ui.Button(dc, er, null, L.T("eject"), Hover(er), radius: 12);
        }
    }

    private static string FormatSize(long bytes)
    {
        double gb = bytes / 1e9;
        return gb >= 1000 ? $"{gb / 1000:0.#} TB" : gb >= 1 ? $"{gb:0.#} GB" : $"{bytes / 1e6:0} MB";
    }

    /// <summary>
    /// The app's own full-size icon, from its program file: tray icons are 16-pixel images
    /// that blur when enlarged. Null for Windows' own icons, which keep the tray image.
    /// </summary>
    private IconImage? AppIcon(TrayIcon ic)
    {
        string? exe = ic.ExePath;
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (exe is not null && ic.Icon is not null && exe.StartsWith(win, StringComparison.OrdinalIgnoreCase)) return null;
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
        for (int k = 0; k < Drives.Count; k++)
        {
            if (!EjectRect(k).Contains(p) || button != MouseButton.Left) continue;
            var d = Drives[k];
            _ejectFailed = App.Status.EjectAndTell(d) ? null : d.Root;
            Invalidate();
            return;
        }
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
                new(L.T("app.menu"), Glyphs.More, () => { App.ClosePopups(); Native.AllowSetForegroundWindow((int)icon.ProcessId); tray.RightClick(icon); }, Enabled: !icon.StandIn),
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
    private const float Wd = 360, Pad = 18, HeadH = 54, CapH = 50, RowH = 46, DevH = 40, MediaH = 112, LinkH = 40, Gap = 12;
    private const string MicGlyph = "\uE720", MicOffGlyph = "\uEC54", CheckGlyph = "\uE73E", HeadphoneGlyph = "\uE7F6";
    private bool _dragging;
    private float? _seek; // 0…1 while the song's position is being dragged
    private int _tick;
    private string? _pressed;
    private int _version = -1;
    // One device list at a time folds open under its row: "out" or "in".
    private string? _open;
    private List<SystemStatus.AudioOutput> _devices = new();

    private bool HasMedia => App.Status.Media is { } m && (m.Title.Length > 0 || m.Artist.Length > 0);
    private bool HasMic => App.Status.HasMic;
    private float ListH => _open is null ? 0 : _devices.Count * DevH + 6;

    public override float CornerRadius => 28;
    public override Vector2 Measure() =>
        new(Wd, HeadH + CapH + 8 + RowH + (HasMic ? 6 + RowH : 0) + ListH + Gap + (HasMedia ? MediaH + Gap : 0) + LinkH + 10);

    public override void OnHidden()
    {
        base.OnHidden();
        _open = null;
        _seek = null;
    }

    private static string DeviceGlyph(string name)
    {
        string n = name.ToLowerInvariant();
        return n.Contains("headphone") || n.Contains("headset") || n.Contains("kopfh") || n.Contains("casque") || n.Contains("auricular") || n.Contains("fone")
            ? HeadphoneGlyph : Glyphs.Volume3;
    }

    private RectF SliderRect => new(G.X + Pad, G.Y + HeadH, G.W - 2 * Pad, CapH);
    private RectF MuteRect => new(SliderRect.X, SliderRect.Y, CapH + 4, CapH);
    private RectF OutputRect => new(G.X + Pad, SliderRect.Bottom + 8, G.W - 2 * Pad, RowH);
    private float AfterOutput => OutputRect.Bottom + (_open == "out" ? ListH : 0);
    private RectF MicRect => new(G.X + Pad, AfterOutput + 6, G.W - 2 * Pad, RowH);
    private RectF MicMuteRect => new(MicRect.X + 6, MicRect.CenterY - 17, 34, 34);
    private float ListTop => _open == "out" ? OutputRect.Bottom : MicRect.Bottom;
    private RectF DeviceRect(int i) => new(G.X + Pad + 4, ListTop + 4 + i * DevH, G.W - 2 * Pad - 8, DevH);
    private float AfterDevices => HasMic ? MicRect.Bottom + (_open == "in" ? ListH : 0) : AfterOutput;
    private RectF MediaRect => new(G.X + Pad, AfterDevices + Gap, G.W - 2 * Pad, MediaH);
    private RectF CoverRect => new(MediaRect.X + 14, MediaRect.Y + 14, 72, 72);
    private RectF PopRect => new(MediaRect.Right - 36, MediaRect.Y + 10, 26, 26);
    private bool _pull;
    private Vector2 _pullFrom;
    private RectF PrevRect => new(MediaRect.X + 98, MediaRect.Y + 62, 34, 34);
    private RectF PlayRect => new(PrevRect.Right + 6, PrevRect.Y - 3, 40, 40);
    private RectF NextRect => new(PlayRect.Right + 6, PrevRect.Y, 34, 34);
    private RectF SeekRect => new(NextRect.Right + 14, PrevRect.CenterY - 8, MediaRect.Right - 14 - (NextRect.Right + 14), 16);
    private RectF SettingsRect => new(G.X + 10, G.Bottom - 10 - LinkH, G.W - 20, LinkH);

    public override bool Update(float dt)
    {
        if (App.Status.Version != _version) { _version = App.Status.Version; Invalidate(); }
        // The song's position moves on its own: redraw once a second.
        int sec = Environment.TickCount / 1000;
        if (App.Status.Media is { Playing: true, Duration: > 1 } && sec != _tick) { _tick = sec; Invalidate(); }
        return false;
    }

    /// <summary>A device row: an icon disc, the name, and a chevron that opens the list.</summary>
    private void DeviceRow(DrawContext dc, RectF r, string glyph, float on, string name, bool open, string key, bool dim = false)
    {
        bool hover = Hover(r);
        Ui.Raised(dc, r, 16, 0.75f, hover, _pressed == key);
        Ui.Disc(dc, new RectF(r.X + 6, r.CenterY - 17, 34, 34), glyph, on, 14, Hover(new RectF(r.X + 6, r.CenterY - 17, 34, 34)));
        dc.Text(name, new RectF(r.X + 50, r.Y, r.W - 86, r.H), 13, dc.InkColor(dim ? 0.5f : 0.94f), weight: FontWeight.Medium);
        dc.Glyph(open ? Glyphs.ChevronUp : "\uE70D", new RectF(r.Right - 34, r.Y, 26, r.H), 10, dc.InkColor(hover ? 0.9f : 0.55f));
    }

    public override void Draw(DrawContext dc)
    {
        var s = App.Status;
        dc.Text(L.T("volume"), new RectF(G.X + Pad + 2, G.Y + 16, G.W - 2 * Pad, 26), 17, dc.InkColor(0.97f), weight: FontWeight.SemiBold);

        var sr = SliderRect;
        Ui.Capsule(dc, sr, s.Muted ? 0 : s.Volume, s.VolumeGlyph, s.Muted ? "—" : $"{(int)Math.Round(s.Volume * 100)}",
            Hover(sr) || _dragging, s.Muted);

        DeviceRow(dc, OutputRect, DeviceGlyph(s.AudioDevice), 0, s.AudioDevice, _open == "out", "out");
        if (HasMic)
        {
            // The microphone: the disc is lit while it listens; click it to mute.
            DeviceRow(dc, MicRect, s.MicMuted ? MicOffGlyph : MicGlyph, s.MicMuted ? 0 : 1,
                s.MicMuted ? $"{s.MicDevice} · {L.T("mic.muted")}" : s.MicDevice, _open == "in", "in", s.MicMuted);
        }
        if (_open is not null)
        {
            string current = _open == "out" ? s.AudioDeviceId : s.MicDeviceId;
            for (int i = 0; i < _devices.Count; i++)
            {
                var o = _devices[i];
                var r = DeviceRect(i);
                bool cur = o.Id == current;
                Ui.HoverFill(dc, r, 12, Hover(r), _pressed == "dev" + i);
                dc.Glyph(_open == "in" ? MicGlyph : DeviceGlyph(o.Name), new RectF(r.X + 8, r.Y, 30, r.H), 13, cur ? Ui.AccentInk : dc.InkColor(0.65f));
                dc.Text(o.Name, new RectF(r.X + 44, r.Y, r.W - 80, r.H), 12.5f, dc.InkColor(cur ? 0.97f : 0.78f), weight: cur ? FontWeight.SemiBold : FontWeight.Normal);
                if (cur) dc.Glyph(CheckGlyph, new RectF(r.Right - 34, r.Y, 26, r.H), 12, Ui.AccentInk);
            }
        }

        if (HasMedia)
        {
            var m = s.Media!;
            var card = MediaRect;
            Ui.Card(dc, card, 20);
            var art = CoverRect;
            dc.Glow(art, 14, new Color4(0, 0, 0, 0.35f), 8, 5, 3);
            if (m.Cover is not null) dc.ImageRound(m.Cover, art, 14);
            else
            {
                dc.FillRoundGradient(art, 14, (0, Ui.WithAlpha(Ui.Accent, 0.9f)), (1, Ui.WithAlpha(Ui.Accent, 0.55f)));
                dc.Glyph(Glyphs.Music, art, 26, new Color4(1, 1, 1, 0.95f));
            }
            Ui.RaisedRim(dc, art, 14, 0.8f);
            float tx = card.X + 100, tw = card.W - 142;
            // Out of the panel, to float on its own (or pull the cover out).
            Ui.RoundButton(dc, PopRect, Glyphs.PopOut, 11, Hover(PopRect), _pressed == "pop");
            dc.Text(m.Title, new RectF(tx, card.Y + 14, tw, 22), 14.5f, dc.InkColor(0.97f), weight: FontWeight.SemiBold);
            dc.Text(m.Artist, new RectF(tx, card.Y + 35, tw, 20), 12, dc.InkColor(0.6f));
            float p = _seek ?? m.Progress;
            var sk = SeekRect;
            if (p >= 0 && sk.W > 24)
            {
                // The song's position; drag it to jump.
                bool over = Hover(sk.Inflate(0, 6)) || _seek is not null;
                var bar = new RectF(sk.X, sk.CenterY - 2, sk.W, 4);
                dc.FillRound(bar, 2, dc.InkColor(0.16f));
                dc.FillRound(bar with { W = Math.Max(4, bar.W * p) }, 2, dc.InkColor(0.88f));
                if (over && s.CanSeek) dc.FillCircle(new Vector2(bar.X + bar.W * p, bar.CenterY), 6, new Color4(1, 1, 1, 1));
                if (m.Duration > 1)
                {
                    string Fmt(double sec) => TimeSpan.FromSeconds(Math.Max(0, sec)).ToString(sec >= 3600 ? @"h\:mm\:ss" : @"m\:ss");
                    string t = _seek is not null ? Fmt(p * m.Duration) : "-" + Fmt((1 - p) * m.Duration);
                    dc.Text(t, new RectF(sk.X, sk.Bottom + 2, sk.W, 14), 10.5f, dc.InkColor(0.5f), HAlign.Right);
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
        if (HasMedia && PopRect.Contains(p)) return "pop";
        if (MuteRect.Contains(p)) return "mute";
        if (_open is not null)
            for (int i = 0; i < _devices.Count; i++) if (DeviceRect(i).Contains(p)) return "dev" + i;
        if (OutputRect.Contains(p)) return "out";
        if (HasMic && MicMuteRect.Contains(p)) return "micmute";
        if (HasMic && MicRect.Contains(p)) return "in";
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
        if (HasMedia && App.Status.CanSeek && SeekRect.Inflate(0, 6).Contains(p))
        {
            Panel.CaptureMouse();
            _seek = Math.Clamp((p.X - SeekRect.X) / SeekRect.W, 0, 1);
            Invalidate();
            return;
        }
        _pressed = HitButton(p);
        _pull = HasMedia && _pressed is null && CoverRect.Contains(p);
        _pullFrom = p;
        Invalidate();
    }

    public override void OnMouseMove(Vector2 p)
    {
        base.OnMouseMove(p);
        if (_dragging) SetFrom(p);
        if (_pull && Native.GetKeyState(0x01) >= 0) _pull = false;
        if (_pull && Vector2.Distance(p, _pullFrom) > 9)
        {
            _pull = false;
            App.OpenPlayer(grab: true); // it comes along under the pointer
            return;
        }
        if (_seek is not null) _seek = Math.Clamp((p.X - SeekRect.X) / SeekRect.W, 0, 1);
    }

    public override void OnMouseUp(Vector2 p, MouseButton button)
    {
        _pull = false;
        if (_dragging)
        {
            _dragging = false;
            Panel.ReleaseMouse();
            return;
        }
        if (_seek is { } f)
        {
            _seek = null;
            Panel.ReleaseMouse();
            App.Status.SeekMedia(f);
            Invalidate();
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
            case "micmute": App.Status.ToggleMicMute(); break;
            case "out":
            case "in":
                if (_open == hit) _open = null;
                else
                {
                    _open = hit;
                    _devices = hit == "out" ? App.Status.Outputs() : App.Status.Inputs();
                }
                break;
            case { } d when d.StartsWith("dev", StringComparison.Ordinal) && int.TryParse(d[3..], out int k) && k < _devices.Count:
                App.Status.SetOutput(_devices[k].Id);
                Osd.Show(_open == "in" ? MicGlyph : DeviceGlyph(_devices[k].Name), _open == "in" ? L.T("microphone") : L.T("output"), _devices[k].Name);
                _open = null;
                break;
            case "pop": App.OpenPlayer(); break;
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
    private const float Wd = 360, Pad = 18, StatusH = 92, DiscD = 50, ToggleH = 92, TitleH = 30, NetH = 40, PwH = 48, LinkH = 40;
    private const int MaxNets = 6;
    private const string BtGlyph = "\uE702", RefreshGlyph = "\uE72C";
    private string? _pressed;
    private (int, int) _version = (-1, -1);
    private bool _fresh = true;
    // Typing a Wi‑Fi password for this network.
    private string? _pwFor;
    private string _pw = "";
    private float _caret;

    private static SystemStatus S => App.Status;
    private static Wireless W => App.Status.Radios;

    private enum El { Toggle, WifiTitle, Net, Password, Join, Notice, BtTitle, Bt, More, Link }
    private sealed record Elem(El Kind, string Key, RectF R, string Glyph = "", string Text = "", bool On = false, object? Data = null);

    private List<(string Key, string Glyph, string Text, bool On)> Toggles()
    {
        var t = new List<(string, string, string, bool)>();
        if (W.HasWifi) t.Add(("wifi", Glyphs.Wifi, "Wi‑Fi", W.WifiOn));
        if (W.HasBluetooth) t.Add(("bt", BtGlyph, "Bluetooth", W.BluetoothOn));
        return t;
    }

    /// <summary>Everything below the status header, top to bottom, relative to the glass's top left.</summary>
    private List<Elem> Build(float w)
    {
        var list = new List<Elem>();
        float y = StatusH + 12;
        var toggles = Toggles();
        float slot = (w - 2 * Pad) / Math.Max(1, toggles.Count);
        for (int i = 0; i < toggles.Count; i++)
        {
            float cx = Pad + slot * (i + 0.5f);
            list.Add(new Elem(El.Toggle, toggles[i].Key, new RectF(cx - DiscD / 2, y, DiscD, DiscD), toggles[i].Glyph, toggles[i].Text, toggles[i].On));
        }
        if (toggles.Count > 0) y += ToggleH;
        if (W.HasWifi && W.WifiOn)
        {
            list.Add(new Elem(El.WifiTitle, "scan", new RectF(Pad, y, w - 2 * Pad, TitleH), Text: "Wi‑Fi"));
            y += TitleH;
            if (W.NeedsLocation && W.Networks.Count == 0 && !W.Scanning)
            {
                list.Add(new Elem(El.Notice, "location", new RectF(Pad, y, w - 2 * Pad, NetH + 8), Text: L.T("wifi.location")));
                y += NetH + 8;
            }
            else if (W.Networks.Count == 0)
            {
                list.Add(new Elem(El.Notice, "", new RectF(Pad, y, w - 2 * Pad, NetH), Text: L.T("wifi.searching")));
                y += NetH;
            }
            foreach (var n in W.Networks.Take(MaxNets))
            {
                list.Add(new Elem(El.Net, "net:" + n.Ssid, new RectF(Pad, y, w - 2 * Pad, NetH), Data: n));
                y += NetH;
                if (_pwFor == n.Ssid)
                {
                    list.Add(new Elem(El.Password, "pw", new RectF(Pad + 8, y + 4, w - 2 * Pad - 96, PwH - 12)));
                    list.Add(new Elem(El.Join, "join", new RectF(w - Pad - 80, y + 4, 80, PwH - 12), Data: n));
                    y += PwH;
                }
            }
            if (W.Networks.Count > MaxNets)
            {
                list.Add(new Elem(El.More, "more", new RectF(Pad, y, w - 2 * Pad, NetH - 6), Text: L.T("wifi.more")));
                y += NetH - 6;
            }
            y += 8;
        }
        if (W.HasBluetooth && W.BluetoothOn && W.Devices.Count > 0)
        {
            list.Add(new Elem(El.BtTitle, "", new RectF(Pad, y, w - 2 * Pad, TitleH), Text: "Bluetooth"));
            y += TitleH;
            foreach (var d in W.Devices)
            {
                list.Add(new Elem(El.Bt, "bt:" + d.Id, new RectF(Pad, y, w - 2 * Pad, NetH), Data: d));
                y += NetH;
            }
            y += 8;
        }
        list.Add(new Elem(El.Link, "settings", new RectF(10, y + 2, w - 20, LinkH)));
        return list;
    }

    private List<Elem> Elems() => Build(G.W).Select(e => e with { R = e.R.Offset(G.X, G.Y) }).ToList();

    public override float CornerRadius => 28;
    public override Vector2 Measure()
    {
        var els = Build(Wd);
        return new(Wd, els[^1].R.Bottom + 10);
    }

    public override void OnHidden()
    {
        base.OnHidden();
        _fresh = true;
        _pwFor = null;
        _pw = "";
    }

    public override bool Update(float dt)
    {
        if (_fresh && Panel.IsShown)
        {
            _fresh = false;
            _ = W.ScanAsync();
            _ = W.RefreshBluetoothAsync();
        }
        var v = (S.Version, W.Version);
        if (v != _version) { _version = v; Invalidate(); }
        if (_pwFor is not null)
        {
            _caret += dt;
            if (_caret > 1.06f) _caret = 0;
            Invalidate();
        }
        return false;
    }

    private static string Bars(int bars) => bars switch { <= 1 => "\uE872", 2 => "\uE873", 3 => "\uE874", _ => Glyphs.Wifi };

    public override void Draw(DrawContext dc)
    {
        bool ok = S.Network != SystemStatus.NetKind.None;
        var disc = new RectF(G.X + Pad, G.Y + 20, 52, 52);
        Ui.Disc(dc, disc, S.NetworkGlyph, Anim("net", ok ? 1 : 0), 21);
        string title = S.Network switch
        {
            SystemStatus.NetKind.Wifi => S.Ssid.Length > 0 ? S.Ssid : "Wi‑Fi",
            SystemStatus.NetKind.Ethernet => L.T("ethernet"),
            _ => L.T("not.connected"),
        };
        string sub = !ok ? L.T("network") : !S.Internet ? L.T("no.internet")
            : S.Network == SystemStatus.NetKind.Wifi ? L.T("signal", S.SignalBars) : L.T("connected.to", S.Ssid);
        float tx = disc.Right + 14;
        dc.Text(title, new RectF(tx, disc.Y + 4, G.Right - Pad - tx, 24), 16.5f, dc.InkColor(0.97f), weight: FontWeight.SemiBold);
        float sx = tx + 4;
        if (ok)
        {
            var light = S.Internet ? new Color4(0.24f, 0.86f, 0.52f, 1) : new Color4(1f, 0.72f, 0.25f, 1);
            var dot = RectF.FromCenter(sx, disc.Y + 38, 7, 7);
            dc.Glow(dot, 3.5f, Ui.WithAlpha(light, 0.8f), 5, 4);
            dc.FillRound(dot, 3.5f, light);
            sx += 9;
        }
        else sx -= 4;
        dc.Text(sub, new RectF(sx, disc.Y + 28, G.Right - Pad - sx, 20), 12, dc.InkColor(0.6f));
        Ui.Divider(dc, G.X + Pad, G.Right - Pad, G.Y + StatusH + 2);

        foreach (var e in Elems())
        {
            var r = e.R;
            bool hover = Hover(r);
            bool pressed = _pressed == e.Key && hover;
            switch (e.Kind)
            {
                case El.Toggle:
                {
                    var area = r.Inflate(10, 4) with { H = r.H + 44 };
                    Ui.DiscAction(dc, r, e.Glyph, e.Text, Anim("t." + e.Key, e.On ? 1 : 0), Hover(area), _pressed == e.Key, r.W + 28);
                    break;
                }
                case El.WifiTitle:
                case El.BtTitle:
                    dc.Text(e.Text, new RectF(r.X + 4, r.Y, r.W - 40, r.H), 12, dc.InkColor(0.5f), weight: FontWeight.SemiBold);
                    if (e.Kind == El.WifiTitle)
                    {
                        var rr = new RectF(r.Right - 30, r.Y + 1, 28, 28);
                        Ui.RoundButton(dc, rr, W.Scanning ? Glyphs.More : RefreshGlyph, 11, Hover(rr), pressed);
                    }
                    break;
                case El.Notice:
                    Ui.HoverFill(dc, r, 12, e.Key.Length > 0 && hover, pressed);
                    dc.Text(e.Text, new RectF(r.X + 10, r.Y, r.W - 20, r.H), 12, dc.InkColor(0.6f), wrap: true);
                    break;
                case El.Net:
                {
                    var n = (Wireless.WifiNet)e.Data!;
                    bool cur = S.Network == SystemStatus.NetKind.Wifi && n.Ssid == S.Ssid;
                    Ui.HoverFill(dc, r, 12, hover, pressed);
                    dc.Glyph(Bars(n.Bars), new RectF(r.X + 6, r.Y, 30, r.H), 14, cur ? Ui.AccentInk : dc.InkColor(0.8f));
                    float nameW = r.W - 44 - (cur ? 100 : 30);
                    dc.Text(n.Ssid, new RectF(r.X + 42, r.Y, nameW, r.H), 13, dc.InkColor(cur ? 0.97f : 0.86f), weight: cur ? FontWeight.SemiBold : FontWeight.Normal);
                    if (n.Secure) dc.Glyph(Glyphs.Lock, new RectF(r.Right - 30, r.Y, 24, r.H), 10, dc.InkColor(0.4f));
                    string? state = W.Joining == n.Ssid ? L.T("wifi.joining") : W.JoinFailed == n.Ssid ? L.T("wifi.failed")
                        : cur ? (hover ? L.T("wifi.disconnect") : L.T("connected")) : null;
                    if (state is not null)
                        dc.Text(state, new RectF(r.Right - (n.Secure ? 130 : 110), r.Y, 96, r.H), 11.5f,
                            W.JoinFailed == n.Ssid ? new Color4(1f, 0.55f, 0.45f, 1) : cur && !hover ? Ui.AccentInk : dc.InkColor(0.7f), HAlign.Right, FontWeight.Medium);
                    break;
                }
                case El.Password:
                {
                    Ui.Inset(dc, r, 12, true);
                    string shown = _pw.Length == 0 ? L.T("wifi.password") : new string('•', _pw.Length);
                    var tr = new RectF(r.X + 12, r.Y, r.W - 24, r.H);
                    dc.Text(shown, tr, 13, dc.InkColor(_pw.Length == 0 ? 0.45f : 0.95f));
                    if (_caret < 0.53f)
                    {
                        float cx = tr.X + (_pw.Length == 0 ? 0 : MathF.Min(dc.MeasureText(shown, 13), tr.W - 2)) + 1;
                        dc.FillRect(new RectF(cx, r.CenterY - 9, 1.5f, 18), dc.InkColor(0.85f));
                    }
                    break;
                }
                case El.Join:
                    Ui.Button(dc, r, null, L.T("wifi.join"), hover, accent: _pw.Length > 0, radius: 12);
                    break;
                case El.More:
                    Ui.HoverFill(dc, r, 12, hover, pressed);
                    dc.Text(e.Text, new RectF(r.X + 42, r.Y, r.W - 60, r.H), 12.5f, dc.InkColor(hover ? 0.9f : 0.6f), weight: FontWeight.Medium);
                    dc.Glyph(Glyphs.ChevronRight, new RectF(r.Right - 30, r.Y, 22, r.H), 10, dc.InkColor(0.45f));
                    break;
                case El.Bt:
                {
                    var d = (Wireless.BtDevice)e.Data!;
                    Ui.HoverFill(dc, r, 12, hover, pressed);
                    dc.Glyph(BtGlyph, new RectF(r.X + 6, r.Y, 30, r.H), 13, d.Connected ? Ui.AccentInk : dc.InkColor(0.7f));
                    dc.Text(d.Name, new RectF(r.X + 42, r.Y, r.W - 150, r.H), 13, dc.InkColor(d.Connected ? 0.97f : 0.8f), weight: d.Connected ? FontWeight.SemiBold : FontWeight.Normal);
                    if (d.Connected) dc.Text(L.T("connected"), new RectF(r.Right - 110, r.Y, 100, r.H), 11.5f, Ui.AccentInk, HAlign.Right, FontWeight.Medium);
                    break;
                }
                case El.Link:
                    Ui.LinkRow(dc, r, Glyphs.Settings, L.T("network.settings"), hover, pressed);
                    break;
            }
        }
    }

    private Elem? Hit(Vector2 p)
    {
        foreach (var e in Elems())
        {
            var r = e.Kind == El.Toggle ? e.R.Inflate(10, 4) with { H = e.R.H + 44 }
                : e.Kind == El.WifiTitle ? new RectF(e.R.Right - 30, e.R.Y + 1, 28, 28) : e.R;
            if (e.Kind is El.BtTitle or El.Password) continue;
            if (e.Kind == El.Notice && e.Key.Length == 0) continue;
            if (r.Contains(p)) return e;
        }
        return null;
    }

    public override void OnMouseDown(Vector2 p, MouseButton button)
    {
        var e = Hit(p);
        _pressed = button == MouseButton.Left ? e?.Key : null;
        Invalidate();
    }

    public override void OnMouseUp(Vector2 p, MouseButton button)
    {
        var e = Hit(p);
        bool same = e is not null && e.Key == _pressed;
        _pressed = null;
        Invalidate();
        if (!same || e is null) return;
        switch (e.Kind)
        {
            case El.Toggle:
                switch (e.Key)
                {
                    case "wifi":
                        _ = W.SetWifiAsync(!W.WifiOn).ContinueWith(_ => W.ScanAsync());
                        break;
                    case "bt":
                        _ = W.SetBluetoothAsync(!W.BluetoothOn);
                        break;
                }
                break;
            case El.WifiTitle:
                _ = W.ScanAsync();
                break;
            case El.Notice when e.Key == "location":
                App.ClosePopups();
                SystemStatus.OpenUri("ms-settings:privacy-location");
                break;
            case El.Net:
            {
                var n = (Wireless.WifiNet)e.Data!;
                if (S.Network == SystemStatus.NetKind.Wifi && n.Ssid == S.Ssid) { W.Disconnect(); break; }
                if (_pwFor == n.Ssid) { _pwFor = null; break; }
                _ = JoinAsync(n);
                break;
            }
            case El.Join:
                if (_pw.Length > 0) _ = JoinAsync((Wireless.WifiNet)e.Data!, _pw);
                break;
            case El.More:
                App.ClosePopups();
                SystemStatus.OpenUri("ms-availablenetworks:");
                break;
            case El.Bt:
                App.ClosePopups();
                SystemStatus.OpenUri("ms-settings:bluetooth");
                break;
            case El.Link:
                App.ClosePopups();
                SystemStatus.OpenUri("ms-settings:network");
                break;
        }
    }

    /// <summary>Joins straight away if Windows knows the network; otherwise asks for its password.</summary>
    private async Task JoinAsync(Wireless.WifiNet n, string? password = null)
    {
        bool ok = await W.JoinAsync(n, password);
        // The answer arrives on another thread; the panel belongs to this one.
        App.Post(() =>
        {
            if (!Panel.Wanted) return;
            if (ok)
            {
                _pwFor = null;
                _pw = "";
            }
            else if (n.Secure && password is null)
            {
                _pwFor = n.Ssid;
                _pw = "";
                Panel.Activate();
            }
            Invalidate();
        });
    }

    public override void OnDeactivated() => App.PopupDeactivated();

    public override void OnChar(char c)
    {
        if (_pwFor is null || c < ' ' || c == 127 || _pw.Length >= 63) return;
        _pw += c;
        _caret = 0;
        Invalidate();
    }

    public override void OnKeyDown(int vk)
    {
        switch (vk)
        {
            case Native.VK_ESCAPE:
                if (_pwFor is not null) { _pwFor = null; _pw = ""; Invalidate(); }
                else App.ClosePopups();
                break;
            case Native.VK_BACK when _pwFor is not null && _pw.Length > 0:
                _pw = _pw[..^1];
                Invalidate();
                break;
            case Native.VK_RETURN when _pwFor is not null && _pw.Length > 0:
                if (W.Networks.FirstOrDefault(n => n.Ssid == _pwFor) is { } net) _ = JoinAsync(net, _pw);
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
    private const float EventH = 40;
    private int _agendaVersion = -1;
    private bool _fresh = true;
    private List<Agenda.Event> Events => App.Status.Agenda.Upcoming;
    private float EventsH => Events.Count == 0 ? 0 : 12 + 26 + Events.Count * EventH;
    private float GridBottom => G.Y + ClockH + 8 + 36 + 8 + 24 + 6 * CellH;

    public override Vector2 Measure() => new(Wd, ClockH + 8 + 36 + 8 + 24 + 6 * CellH + EventsH + 8 + LinkH + 10);

    public override void OnHidden()
    {
        base.OnHidden();
        _month = new(DateTime.Today.Year, DateTime.Today.Month, 1);
        _fresh = true;
    }

    public override bool Update(float dt)
    {
        if (_fresh && Panel.IsShown) { _fresh = false; _ = App.Status.Agenda.RefreshAsync(); }
        if (App.Status.Agenda.Version != _agendaVersion) { _agendaVersion = App.Status.Agenda.Version; Invalidate(); }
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
        dc.Text(longDate, new RectF(G.X + Pad + 2, G.Y + 68, G.W - 2 * Pad, 22), 13.5f, Ui.AccentInk, weight: FontWeight.SemiBold);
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

        if (Events.Count > 0)
        {
            // What's next, from the calendars Windows knows.
            float ey = GridBottom + 8;
            Ui.Divider(dc, G.X + Pad, G.Right - Pad, ey);
            dc.Text(L.T("events"), new RectF(G.X + Pad + 4, ey + 8, G.W - 2 * Pad, 22), 12, dc.InkColor(0.5f), weight: FontWeight.SemiBold);
            ey += 34;
            foreach (var ev in Events)
            {
                var r = new RectF(G.X + Pad, ey, G.W - 2 * Pad, EventH - 4);
                Ui.AccentSurface(dc, new RectF(r.X + 4, r.Y + 6, 4, r.H - 12), 2, 1, glow: false);
                var local = ev.Start.ToLocalTime();
                string day = local.Date == DateTime.Today ? L.T("today") : local.Date == DateTime.Today.AddDays(1) ? L.T("tomorrow") : local.ToString("ddd d", c);
                string when = ev.AllDay ? $"{day} · {L.T("allday")}" : $"{day} · {local.ToString("t", c)}";
                dc.Text(ev.Title, new RectF(r.X + 18, r.Y + 1, r.W - 24, 19), 13, dc.InkColor(0.94f), weight: FontWeight.Medium);
                dc.Text(when, new RectF(r.X + 18, r.Y + 19, r.W - 24, 16), 11.5f, dc.InkColor(0.55f));
                ey += EventH;
            }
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
            App.CloseWindow(w);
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

    private enum Kind { Toggle, Action, Language, Segments, Slider, Colors, Edges }
    private sealed record Elem(string Key, Kind Kind, RectF Rect, string Label, string? Glyph = null, string? Hint = null, string[]? Options = null);

    private readonly Dictionary<string, Smooth> _anim = new();
    private string? _pressed;
    private string? _dragging;

    private static string[] Tiles(int col) => col == 0
        ? ["startup", "taskbar", "winkey", "tray", "shots", "updates"]
        : ["living", "genie", "bin", "admin", "effects", "extras"];

    private static string[] CardRows(int col) => col == 0
        ? App.Settings.GlassShows == "color" ? ["shows", "color", "monitor", "autohide", "language"] : ["shows", "monitor", "autohide", "language"]
        : ["glass", "icons", "magnify", "refraction"];

    private static (string Label, string Glyph, string? Hint, Kind Kind) TileInfo(string key) => key switch
    {
        "startup" => (L.T("start.with.windows"), Glyphs.Power, null, Kind.Toggle),
        "taskbar" => (L.T("replace.taskbar"), Glyphs.Apps, null, Kind.Toggle),
        "winkey" => (L.T("win.key"), Glyphs.Search, null, Kind.Toggle),
        "tray" => (L.T("host.tray"), Glyphs.More, L.T("restart.needed"), Kind.Toggle),
        "shots" => (L.T("shots"), Glyphs.Camera, L.T("shots.hint"), Kind.Toggle),
        "updates" => (L.T("updates"), Glyphs.Restart, UpdateHint(), Kind.Action),
        "living" => (L.T("living"), Glyphs.Color, L.T("living.hint"), Kind.Toggle),
        "genie" => (L.T("genie"), Glyphs.Genie, L.T("genie.hint"), Kind.Toggle),
        "admin" => (L.T("run.as.admin"), Glyphs.Shield, L.T("admin.hint"), Kind.Toggle),
        "effects" => (L.T("fx"), "\uE945", L.T("fx.sub"), Kind.Action),
        "bin" => (L.T("bin.on.dock"), "\uE74D", null, Kind.Toggle),
        _ => (L.T("extras"), Glyphs.Extras, L.T("extras.sub"), Kind.Action),
    };

    private static float RowHeight(string key) => key switch
    {
        "language" or "color" => RowInline,
        "shows" or "monitor" or "autohide" or "glass" => RowStacked,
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
                    "monitor" => new Elem(key, Kind.Segments, r with { W = r.W - 138 }, L.T("monitor"), Glyphs.Monitor, Options: ["monitor.follow", "monitor.primary", "monitor.all"]),
                    "shows" => new Elem(key, Kind.Segments, r, L.T("shows"), Options: ["shows.screen", "shows.wallpaper", "shows.color"]),
                    "color" => new Elem(key, Kind.Colors, r, L.T("shows.pick")),
                    "autohide" => new Elem(key, Kind.Segments, r, L.T("autohide"), Glyphs.Apps, Options: AutoHideModes.Select(m => "autohide." + m).ToArray()),
                    "glass" => new Elem(key, Kind.Segments, r, L.T("glass.style"), Glyphs.Color, Options: GlassStyles.Select(g => g.Key).ToArray()),
                    "icons" => new Elem(key, Kind.Slider, r, L.T("icon.size")),
                    "magnify" => new Elem(key, Kind.Slider, r, L.T("magnify")),
                    _ => new Elem(key, Kind.Slider, r, L.T("refraction")),
                });
                if (key == "monitor") list.Add(new Elem("edge", Kind.Edges, new RectF(r.Right - 138, y, 138, h), L.T("edge")));
                y += h;
            }
        }
        return list;
    }

    private static RectF CardRect(List<Elem> els, int col)
    {
        var rows = els.Where(e => e.Kind is not (Kind.Toggle or Kind.Action) && (e.Kind != Kind.Edges && CardRows(col).Contains(e.Key))).ToList();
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
    /// <summary>Colours that look good behind the glass; the last swatch opens Windows' own picker.</summary>
    private static readonly string[] GlassColors = ["#0B0B0D", "#2B2D33", "#F2F2F4", "#1F6FEB", "#6E3CE0", "#D6336C", "#E8590C", "#12805C"];
    private static RectF SwatchRect(RectF r, int i) => new(r.Right - 14 - (GlassColors.Length + 1 - i) * 31, r.CenterY - 14, 28, 28);
    private static Color4 Parse(string hex) => new AppSettings { GlassColor = hex }.GlassColour;
    private static Color4 OnTop(Color4 c) => 0.2126f * c.R + 0.7152f * c.G + 0.0722f * c.B > 0.55f ? new Color4(0, 0, 0, 0.85f) : new Color4(1, 1, 1, 0.95f);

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
        "shots" => App.Settings.InScreenshots || App.Settings.GlassShows != "screen",
        "living" => App.Settings.LivingGlass,
        "genie" => App.Settings.GenieMinimize,
        "bin" => App.Settings.RecycleBinOnDock,
        "admin" => App.RunsAsAdmin,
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
        "monitor" => App.Settings.DockMonitor switch { "follow" => 0, "all" => 2, _ => 1 },
        "shows" => App.Settings.GlassShows switch { "wallpaper" => 1, "color" => 2, _ => 0 },
        "autohide" => Math.Max(0, Array.IndexOf(AutoHideModes, App.Settings.AutoHide)),
        "glass" => CurrentStyle(),
        "edge" => (int)App.Edge,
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
        foreach (var key in new[] { "shows", "monitor", "edge", "autohide", "glass" })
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
                    if (e.Key == "shows")
                        dc.Text(L.T(App.Settings.GlassShows == "screen" ? "shows.hidden" : "shows.seen"), new RectF(e.Rect.Right - 262, e.Rect.Y + 4, 246, 28), 12, dc.InkColor(0.55f), HAlign.Right);
                    break;
                case Kind.Colors:
                    DrawRowLabel(dc, e, e.Rect.Y, e.Rect.H);
                    for (int i = 0; i <= GlassColors.Length; i++)
                    {
                        var c = SwatchRect(e.Rect, i);
                        bool over = Hover(c);
                        bool own = i == GlassColors.Length;
                        bool chosen = own ? !GlassColors.Contains(App.Settings.GlassColor, StringComparer.OrdinalIgnoreCase) : GlassColors[i].Equals(App.Settings.GlassColor, StringComparison.OrdinalIgnoreCase);
                        var dot = c.Inflate(over ? -1 : -3);
                        // The last one is any colour at all: it shows the one picked with it.
                        if (!own || chosen) dc.FillRound(dot, dot.W / 2, own ? App.Settings.GlassColour : Parse(GlassColors[i]));
                        dc.StrokeRound(dot, dot.W / 2, dc.InkColor(chosen ? 0.95f : 0.28f), chosen ? 2 : 1);
                        if (own) dc.Glyph(Glyphs.Color, dot, 11, chosen ? OnTop(App.Settings.GlassColour) : dc.InkColor(0.85f));
                    }
                    break;
                case Kind.Edges:
                {
                    DrawRowLabel(dc, e with { Rect = e.Rect.Offset(-6, 0) }, e.Rect.Y + 4, 28);
                    var bar = SegmentsRect(e.Rect);
                    Ui.Inset(dc, bar, 12, false);
                    var first = SegmentRect(e.Rect, 0, 4);
                    Ui.Raised(dc, (first with { X = first.X + Anim("seg.edge") * first.W }).Inflate(-1), 9, 1.3f);
                    for (int i = 0; i < 4; i++)
                    {
                        // A small screen with a bar at that edge.
                        var sr = SegmentRect(e.Rect, i, 4);
                        bool now = i == SegmentValue("edge");
                        if (!now && Hover(sr)) dc.FillRound(sr, 9, dc.InkColor(0.06f));
                        var ink = dc.InkColor(now ? 0.96f : 0.6f);
                        var box = RectF.FromCenter(sr.CenterX, sr.CenterY, 19, 14);
                        dc.StrokeRound(box, 3, ink, 1.2f);
                        var mark = i switch
                        {
                            0 => new RectF(box.X + 4.5f, box.Bottom - 4.5f, 10, 2.4f),
                            1 => new RectF(box.X + 4.5f, box.Y + 2.1f, 10, 2.4f),
                            2 => new RectF(box.X + 2.2f, box.Y + 3, 2.4f, 8),
                            _ => new RectF(box.Right - 4.6f, box.Y + 3, 2.4f, 8),
                        };
                        dc.FillRound(mark, 1.2f, ink);
                    }
                    break;
                }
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
            bool rows = a.Kind is not (Kind.Toggle or Kind.Action) && b.Kind is not (Kind.Toggle or Kind.Action) && b.Kind != Kind.Colors;
            if (rows && b.Rect.Y > a.Rect.Y && b.Kind != Kind.Edges) Ui.Divider(dc, b.Rect.X + 16, b.Rect.X + ColW - 16, b.Rect.Y);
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
            // A longer word in some language is set a little smaller, never cut off.
            var weight = i == cur ? FontWeight.SemiBold : FontWeight.Normal;
            float size = MathF.Floor(Math.Clamp(12 * (sr.W - 7) / MathF.Max(1, Ui.Measure(L.T(opts[i]), 12, weight)), 9, 12) * 2) / 2;
            dc.Text(L.T(opts[i]), sr.Inflate(-2, 0), size, dc.InkColor(i == cur ? 0.96f : 0.62f), HAlign.Center, weight);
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
            case "color":
                for (int i = 0; i <= GlassColors.Length; i++)
                {
                    if (!SwatchRect(e.Rect, i).Contains(p)) continue;
                    if (i == GlassColors.Length) { App.PickGlassColor(); return; }
                    s.GlassColor = GlassColors[i];
                }
                break;
            case "edge":
                for (int i = 0; i < 4; i++)
                    if (SegmentRect(e.Rect, i, 4).Contains(p)) s.DockEdge = ((Edge)i).ToString().ToLowerInvariant();
                App.ApplySettings();
                App.SaveSettings();
                App.OpenSettings(); // beside the dock's new place
                return;
            case "autohide":
            case "glass":
            case "shows":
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
            case "shots": s.InScreenshots = !s.InScreenshots; break;
            case "living": s.LivingGlass = !s.LivingGlass; App.MarkAllDirty(); break;
            case "genie": s.GenieMinimize = !s.GenieMinimize; break;
            case "bin": s.RecycleBinOnDock = !s.RecycleBinOnDock; App.RelayoutDock(); break;
            case "admin": App.SetRunAsAdmin(!App.RunsAsAdmin); return;
            case "updates":
                if (Updater.State == Updater.UpdateState.Ready) App.RestartToUpdate();
                else Updater.CheckAsync();
                Invalidate();
                return;
            case "effects": App.OpenEffects(); return;
            case "extras": App.OpenExtras(); return;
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
            case "shows":
                App.Settings.GlassShows = i switch { 1 => "wallpaper", 2 => "color", _ => "screen" };
                break;
            case "monitor":
            {
                string v = i switch { 0 => "follow", 1 => "primary", _ => "all" };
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
