using System.Numerics;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace Glar;

/// <summary>
/// A small glass card above the dock that confirms what just happened: a layout switched,
/// a setting turned on or off, a drive ejected. It fades away by itself.
/// </summary>
internal static class Osd
{
    public static void Show(string glyph, string title, string sub, bool on = true) => App.ShowOsd(glyph, title, sub, on);

    public static void Volume()
    {
        var s = App.Status;
        Show(s.VolumeGlyph, L.T("volume"), s.Muted ? L.T("mute") : $"{(int)Math.Round(s.Volume * 100)} %", !s.Muted);
    }
}

internal sealed class OsdView : PopupView
{
    private string _glyph = "", _title = "", _sub = "";
    private bool _on;

    public override float CornerRadius => 24;

    public void Set(string glyph, string title, string sub, bool on)
    {
        (_glyph, _title, _sub, _on) = (glyph, title, sub, on);
        Invalidate();
    }

    public override Vector2 Measure()
    {
        float w = MathF.Max(Ui.Measure(_title, 15, FontWeight.SemiBold), Ui.Measure(_sub, 12.5f)) + 96;
        return new(Math.Clamp(w, 220, 420), 72);
    }

    public override void Draw(DrawContext dc)
    {
        var disc = new RectF(G.X + 16, G.CenterY - 21, 42, 42);
        Ui.Disc(dc, disc, _glyph, _on ? 1 : 0, 17);
        float tx = disc.Right + 14, tw = G.Right - 18 - tx;
        dc.Text(_title, new RectF(tx, G.CenterY - 20, tw, 22), 15, dc.InkColor(0.97f), weight: FontWeight.SemiBold);
        dc.Text(_sub, new RectF(tx, G.CenterY + 1, tw, 19), 12.5f, dc.InkColor(0.62f));
    }
}
