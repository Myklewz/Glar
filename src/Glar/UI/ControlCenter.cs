using System.Numerics;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace Glar;

/// <summary>
/// Control Center: the switches people reach for (Wi‑Fi, Bluetooth, do not disturb, night
/// light) as large tiles, then screen brightness. Sound lives in its own panel.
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

    public override float CornerRadius => 28;
    public override Vector2 Measure()
    {
        float h = Pad + TileRows * (TileH + TileGap) - TileGap;
        if (S.Screen.Available) h += 12 + LabelH + CapH;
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
            float tx = disc.Right + 10, tw = r.Right - 10 - tx;
            dc.Text(t.Title, new RectF(tx, r.CenterY - 18, tw, 19), 13, dc.InkColor(0.96f), weight: FontWeight.SemiBold);
            dc.Text(t.Sub, new RectF(tx, r.CenterY + 1, tw, 17), 11.5f, dc.InkColor(0.58f));
        }

        if (S.Screen.Available)
        {
            dc.Text(L.T("display"), new RectF(G.X + Pad + 4, BrightTop, G.W, LabelH), 12, dc.InkColor(0.5f), weight: FontWeight.SemiBold);
            Ui.Capsule(dc, BrightRect, S.Screen.Value / 100f, SunGlyph, $"{S.Screen.Value}", Hover(BrightRect) || _drag == "bright");
        }
    }

    private string? Hit(Vector2 p)
    {
        var tiles = Tiles();
        for (int i = 0; i < tiles.Count; i++) if (TileRect(i).Contains(p)) return tiles[i].Key;
        return null;
    }

    public override void OnMouseDown(Vector2 p, MouseButton button)
    {
        if (button == MouseButton.Left && S.Screen.Available && BrightRect.Contains(p)) { _drag = "bright"; Panel.CaptureMouse(); DragTo(p); return; }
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
        Invalidate();
    }

    public override void OnMouseWheel(Vector2 p, float notches)
    {
        if (S.Screen.Available) S.Screen.Set(S.Screen.Value + (int)(notches * 5));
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
            case "net":
                App.ClosePopups();
                App.TogglePopup(App.NetworkPopup, Panel.ToScreen(new Vector2(G.CenterX, 0)).X);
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
