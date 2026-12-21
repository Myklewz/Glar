using System.Numerics;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace Glar;

/// <summary>
/// Control Center: the switches people reach for (Wi‑Fi, Bluetooth, do not disturb, night
/// light) as large tiles, then screen brightness and volume. Arrows lead to the full
/// Wi‑Fi / Bluetooth list and the sound panel (devices, microphone, what's playing).
/// </summary>
internal sealed class ControlView : PopupView
{
    private const float Wd = 360, Pad = 16, TileGap = 10, TileH = 66, LabelH = 26, CapH = 46;
    private const string BtGlyph = "\uE702", MoonGlyph = "\uE708", NightGlyph = "\uE793", SunGlyph = "\uE706";
    private string? _pressed;
    private string? _drag;
    private (int, int, int) _version = (-1, -1, -1);
    private bool _fresh = true;

    private static SystemStatus S => App.Status;
    private static Wireless W => App.Status.Radios;

    private sealed record Tile(string Key, string Glyph, string Title, string Sub, bool On);

    private static List<Tile> Tiles()
    {
        var list = new List<Tile>();
        if (W.HasWifi)
            list.Add(new("wifi", Glyphs.Wifi, "Wi‑Fi", !W.WifiOn ? L.T("off") : S.Network == SystemStatus.NetKind.Wifi ? S.Ssid : L.T("not.connected"), W.WifiOn));
        else
            list.Add(new("net", S.NetworkGlyph, L.T("network"), DockView.NetworkText(), S.Network != SystemStatus.NetKind.None));
        if (W.HasBluetooth)
        {
            var connected = W.Devices.FirstOrDefault(d => d.Connected);
            list.Add(new("bt", BtGlyph, "Bluetooth", !W.BluetoothOn ? L.T("off") : connected?.Name ?? L.T("on"), W.BluetoothOn));
        }
        list.Add(new("dnd", MoonGlyph, L.T("dnd"), S.DoNotDisturb ? L.T("on") : L.T("off"), S.DoNotDisturb));
        if (S.HasNightLight) list.Add(new("night", NightGlyph, L.T("nightlight"), S.NightLight ? L.T("on") : L.T("off"), S.NightLight));
        return list;
    }

    private static int TileRows => (Tiles().Count + 1) / 2;

    private float TilesBottom => G.Y + Pad + TileRows * (TileH + TileGap) - TileGap;

    private RectF TileRect(int i)
    {
        float w = (G.W - 2 * Pad - TileGap) / 2;
        return new RectF(G.X + Pad + (i % 2) * (w + TileGap), G.Y + Pad + (i / 2) * (TileH + TileGap), w, TileH);
    }

    private float BrightTop => TilesBottom + 12;
    private RectF BrightRect => new(G.X + Pad, BrightTop + LabelH, G.W - 2 * Pad, CapH);
    private float SoundTop => S.Screen.Available ? BrightRect.Bottom + 10 : TilesBottom + 12;
    private RectF VolumeRect => new(G.X + Pad, SoundTop + LabelH, G.W - 2 * Pad - CapH - 8, CapH);
    private RectF SoundMore => new(VolumeRect.Right + 8, VolumeRect.Y, CapH, CapH);

    /// <summary>The arrow at the right of a Wi‑Fi or Bluetooth tile: opens the list.</summary>
    private static RectF MoreRect(RectF tile) => new(tile.Right - 30, tile.Y + 8, 24, tile.H - 16);
    private static bool HasMore(string key) => key is "wifi" or "bt";

    public override float CornerRadius => 28;
    public override Vector2 Measure()
    {
        float h = Pad + TileRows * (TileH + TileGap) - TileGap;
        if (S.Screen.Available) h += 12 + LabelH + CapH;
        h += (S.Screen.Available ? 10 : 12) + LabelH + CapH;
        return new(Wd, h + Pad);
    }

    public override void OnHidden()
    {
        base.OnHidden();
        _fresh = true;
    }

    public override bool Update(float dt)
    {
        if (_fresh && Panel.IsShown)
        {
            _fresh = false;
            _ = W.RefreshBluetoothAsync();
            S.Screen.Refresh(Native.MonitorFromWindow(Panel.InputHandle, Native.MONITOR_DEFAULTTONEAREST));
        }
        var v = (S.Version, W.Version, S.Screen.Version);
        if (v != _version) { _version = v; Invalidate(); }
        return false;
    }

    public override void Draw(DrawContext dc)
    {
        var tiles = Tiles();
        for (int i = 0; i < tiles.Count; i++)
        {
            var t = tiles[i];
            var r = TileRect(i);
            bool hover = Hover(r);
            Ui.Raised(dc, r, 20, 0.9f, hover, _pressed == t.Key && hover);
            var disc = new RectF(r.X + 12, r.CenterY - 19, 38, 38);
            Ui.Disc(dc, disc, t.Glyph, Anim("tile." + t.Key, t.On ? 1 : 0), 15);
            float tx = disc.Right + 10, tw = r.Right - (HasMore(t.Key) ? 32 : 10) - tx;
            if (HasMore(t.Key))
            {
                var more = MoreRect(r);
                Ui.HoverFill(dc, more, 8, Hover(more), _pressed == t.Key + ".more");
                dc.Glyph("\uE76C", more, 10, dc.InkColor(Hover(more) ? 0.95f : 0.6f));
            }
            dc.Text(t.Title, new RectF(tx, r.CenterY - 18, tw, 19), 13, dc.InkColor(0.96f), weight: FontWeight.SemiBold);
            dc.Text(t.Sub, new RectF(tx, r.CenterY + 1, tw, 17), 11.5f, dc.InkColor(0.58f));
        }

        if (S.Screen.Available)
        {
            dc.Text(L.T("display"), new RectF(G.X + Pad + 4, BrightTop, G.W, LabelH), 12, dc.InkColor(0.5f), weight: FontWeight.SemiBold);
            Ui.Capsule(dc, BrightRect, S.Screen.Value / 100f, SunGlyph, $"{S.Screen.Value}", Hover(BrightRect) || _drag == "bright");
        }
        dc.Text(L.T("volume"), new RectF(G.X + Pad + 4, SoundTop, G.W, LabelH), 12, dc.InkColor(0.5f), weight: FontWeight.SemiBold);
        Ui.Capsule(dc, VolumeRect, S.Muted ? 0 : S.Volume, S.VolumeGlyph, S.Muted ? "—" : $"{(int)Math.Round(S.Volume * 100)}",
            Hover(VolumeRect) || _drag == "vol", S.Muted);
        // Devices, microphone and what's playing: the full sound panel.
        Ui.Raised(dc, SoundMore, CapH / 2, 1f, Hover(SoundMore), _pressed == "sound");
        dc.Glyph("\uE76C", SoundMore, 12, dc.InkColor(0.9f));
    }

    private string? Hit(Vector2 p)
    {
        var tiles = Tiles();
        for (int i = 0; i < tiles.Count; i++)
        {
            var r = TileRect(i);
            if (!r.Contains(p)) continue;
            return HasMore(tiles[i].Key) && MoreRect(r).Contains(p) ? tiles[i].Key + ".more" : tiles[i].Key;
        }
        if (SoundMore.Contains(p)) return "sound";
        return null;
    }

    public override void OnMouseDown(Vector2 p, MouseButton button)
    {
        if (button == MouseButton.Left && S.Screen.Available && BrightRect.Contains(p)) { _drag = "bright"; Panel.CaptureMouse(); DragTo(p); return; }
        if (button == MouseButton.Left && VolumeRect.Contains(p))
        {
            if (p.X < VolumeRect.X + CapH) { _pressed = "mute"; return; }
            _drag = "vol"; Panel.CaptureMouse(); DragTo(p); return;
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
        if (_drag == "bright") S.Screen.Set((int)Math.Round((p.X - BrightRect.X) / BrightRect.W * 100));
        else if (_drag == "vol") S.SetVolume((p.X - VolumeRect.X) / VolumeRect.W);
        Invalidate();
    }

    public override void OnMouseWheel(Vector2 p, float notches)
    {
        if (S.Screen.Available && BrightRect.Contains(p)) S.Screen.Set(S.Screen.Value + (int)(notches * 5));
        else S.SetVolume(S.Volume + notches * 0.02f);
        Invalidate();
    }

    public override void OnMouseUp(Vector2 p, MouseButton button)
    {
        if (_drag is not null)
        {
            _drag = null;
            Panel.ReleaseMouse();
            return;
        }
        if (_pressed == "mute" && VolumeRect.Contains(p) && p.X < VolumeRect.X + CapH)
        {
            _pressed = null;
            S.ToggleMute();
            Osd.Volume();
            return;
        }
        string? hit = Hit(p);
        bool same = hit is not null && hit == _pressed;
        _pressed = null;
        Invalidate();
        if (!same) return;
        switch (hit)
        {
            case "wifi":
                bool wifi = !W.WifiOn;
                _ = W.SetWifiAsync(wifi);
                Osd.Show(Glyphs.Wifi, "Wi‑Fi", wifi ? L.T("on") : L.T("off"), wifi);
                break;
            case "bt":
                bool bt = !W.BluetoothOn;
                _ = W.SetBluetoothAsync(bt);
                Osd.Show(BtGlyph, "Bluetooth", bt ? L.T("on") : L.T("off"), bt);
                break;
            case "wifi.more":
            case "bt.more":
            case "net":
                App.ClosePopups();
                App.TogglePopup(App.NetworkPopup, Panel.ToScreen(new Vector2(G.CenterX, 0)).X);
                break;
            case "sound":
                App.ClosePopups();
                App.TogglePopup(App.VolumePopup, Panel.ToScreen(new Vector2(G.CenterX, 0)).X);
                break;
            case "dnd":
                S.ToggleDoNotDisturb();
                Osd.Show(MoonGlyph, L.T("dnd"), S.DoNotDisturb ? L.T("on") : L.T("off"), S.DoNotDisturb);
                break;
            case "night":
                S.ToggleNightLight();
                Osd.Show(NightGlyph, L.T("nightlight"), S.NightLight ? L.T("on") : L.T("off"), S.NightLight);
                break;
        }
    }
}
