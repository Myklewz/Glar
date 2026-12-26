using System.Numerics;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace Glar;

/// <summary>The effects: what each does, a switch for each, and a button to see it.</summary>
internal sealed class EffectsView : PopupView
{
    private const float Wd = 700, Pad = 22, HeadH = 84, RowH = 66, Gap = 10;
    private string? _pressed;

    public override float CornerRadius => 28;
    private static int Rows => (App.EffectList.Length + 1) / 2;
    public override Vector2 Measure() => new(Wd, HeadH + Rows * (RowH + Gap) - Gap + Pad);

    private RectF Row(int i)
    {
        float w = (G.W - 2 * Pad - Gap) / 2;
        return new RectF(G.X + Pad + i % 2 * (w + Gap), G.Y + HeadH + i / 2 * (RowH + Gap), w, RowH);
    }
    private static RectF PlayRect(RectF r) => new(r.Right - 46, r.CenterY - 17, 34, 34);
    private RectF Master => new(G.Right - Pad - 50, G.Y + 26, 50, 28);

    private const float AllW = 118;
    private RectF EveryOne => new(Master.X - 14 - AllW, Master.Y - 2, AllW, 32);
    private static bool SomeOff => App.EffectList.Any(e => App.Settings.EffectsOff.Contains(e.Key));

    private static bool On(string key) => !App.Settings.EffectsOff.Contains(key);

    public override void Draw(DrawContext dc)
    {
        dc.Text(L.T("fx"), new RectF(G.X + Pad + 2, G.Y + 14, 400, 30), 20, dc.InkColor(0.97f), weight: FontWeight.SemiBold);
        dc.Text(L.T("fx.sub"), new RectF(G.X + Pad + 2, G.Y + 44, G.W - 2 * Pad - 80 - AllW, 20), 12, dc.InkColor(0.55f));
        float all = Anim("all", App.Settings.Effects ? 1 : 0);
        Ui.Toggle(dc, Master, App.Settings.Effects, all);
        bool overAll = Hover(EveryOne);
        Ui.Raised(dc, EveryOne, 16, 0.85f, overAll, _pressed == "every" && overAll);
        dc.Text(L.T(SomeOff || !App.Settings.Effects ? "fx.every" : "fx.none"), EveryOne, 12, dc.InkColor(0.92f), HAlign.Center, FontWeight.SemiBold);
        for (int i = 0; i < App.EffectList.Length; i++)
        {
            var (key, glyph) = App.EffectList[i];
            var r = Row(i);
            var play = PlayRect(r);
            bool demo = App.CanDemo(key), overPlay = demo && Hover(play), hover = Hover(r) && !overPlay;
            float dim = 0.45f + 0.55f * all;
            Ui.Raised(dc, r, 20, 0.85f, hover, _pressed == key && hover);
            Ui.Disc(dc, new RectF(r.X + 12, r.CenterY - 19, 38, 38), glyph, Anim("fx." + key, On(key) ? 1 : 0) * all, 15);
            float tx = r.X + 60, tw = (demo ? play.X : r.Right) - 8 - tx;
            dc.Text(L.T("fx." + key), new RectF(tx, r.Y + 10, tw, 19), 13, dc.InkColor(0.96f * dim), weight: FontWeight.SemiBold);
            dc.Text(L.T("fx." + key + ".sub"), new RectF(tx, r.Y + 28, tw, 30), 11, dc.InkColor(0.56f * dim), wrap: true);
            if (demo) Ui.RoundButton(dc, play, Glyphs.Play, 11, overPlay, _pressed == "play:" + key);
        }
    }

    private string? Hit(Vector2 p)
    {
        if (Master.Inflate(6, 6).Contains(p)) return "all";
        if (EveryOne.Contains(p)) return "every";
        for (int i = 0; i < App.EffectList.Length; i++)
        {
            var r = Row(i);
            string key = App.EffectList[i].Key;
            if (r.Contains(p)) return App.CanDemo(key) && PlayRect(r).Contains(p) ? "play:" + key : key;
        }
        return null;
    }

    public override void OnMouseDown(Vector2 p, MouseButton button)
    {
        _pressed = button == MouseButton.Left ? Hit(p) : null;
        Invalidate();
    }

    public override void OnMouseUp(Vector2 p, MouseButton button)
    {
        string? hit = Hit(p);
        bool same = hit is not null && hit == _pressed;
        _pressed = null;
        Invalidate();
        if (!same) return;
        var s = App.Settings;
        if (hit!.StartsWith("play:", StringComparison.Ordinal)) { App.Demo(hit[5..]); return; }
        if (hit == "all") s.Effects = !s.Effects;
        else if (hit == "every")
        {
            bool on = SomeOff || !s.Effects;
            s.EffectsOff.Clear();
            if (on) s.Effects = true;
            else s.EffectsOff.AddRange(App.EffectList.Select(x => x.Key));
        }
        else if (!s.EffectsOff.Remove(hit)) s.EffectsOff.Add(hit);
        App.SaveSettings();
    }

    public override void OnKeyDown(int vk)
    {
        if (vk == Native.VK_ESCAPE) App.ClosePopups();
    }
}
