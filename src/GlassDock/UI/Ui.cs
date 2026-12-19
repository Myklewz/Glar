using System.Globalization;
using System.Numerics;
using System.Text;
using Microsoft.Win32;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace GlassDock;

internal enum Placement { AboveDock, AtPoint, Center }

/// <summary>A glass popup: the launcher, menus, flyouts. Knows its size; the app places it.</summary>
internal abstract class PopupView : PanelView
{
    /// <summary>Room around the glass inside the window, for the shadow and the open animation.</summary>
    public const float Margin = 30;

    public abstract Vector2 Measure();
    public virtual float CornerRadius => 22;

    /// <summary>Set by the app when the popup is placed.</summary>
    public Placement Placement;
    public Native.POINT Anchor;
    public float AnchorGap = 12;
    public Vector2 PlacedSize;

    protected Vector2 Mouse = new(-1000, -1000);
    protected bool MouseInside;

    /// <summary>The glass rectangle (DIPs, window-relative).</summary>
    protected RectF G => Panel.Glass;

    public override void OnMouseMove(Vector2 p)
    {
        Mouse = p;
        MouseInside = true;
        Invalidate();
    }

    public override void OnMouseLeave()
    {
        Mouse = new(-1000, -1000);
        MouseInside = false;
        Invalidate();
    }

    public override void OnHidden()
    {
        Mouse = new(-1000, -1000);
        MouseInside = false;
    }

    protected bool Hover(RectF r) => MouseInside && r.Contains(Mouse);
}

/// <summary>One line of a glass menu.</summary>
internal sealed record MenuItem(string Text, string? Glyph = null, Action? Action = null, bool Enabled = true,
    bool Separator = false, bool Header = false, bool Danger = false, IconImage? Icon = null)
{
    public static MenuItem Sep => new("", Separator: true);
}

/// <summary>Shared look: accent colour, controls, text helpers.</summary>
internal static class Ui
{
    private static Color4? _accent;

    /// <summary>The Windows accent colour (from personalisation), softened a little for glass.</summary>
    public static Color4 Accent
    {
        get
        {
            if (_accent is { } a) return a;
            var c = new Color4(0.30f, 0.56f, 1f, 1f);
            try
            {
                if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\DWM", "AccentColor", null) is int abgr)
                {
                    float r = (abgr & 0xFF) / 255f, g = ((abgr >> 8) & 0xFF) / 255f, b = ((abgr >> 16) & 0xFF) / 255f;
                    // Lift very dark accents so they read on glass.
                    float l = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                    if (l < 0.35f)
                    {
                        float k = (0.35f - l) / (1 - l);
                        r += (1 - r) * k; g += (1 - g) * k; b += (1 - b) * k;
                    }
                    c = new Color4(r, g, b, 1f);
                }
            }
            catch
            {
                // keep the default blue
            }
            _accent = c;
            return c;
        }
    }

    public static void ResetAccent() => _accent = null;

    public static Color4 WithAlpha(Color4 c, float a) => new(c.R, c.G, c.B, a);

    /// <summary>Soft highlight behind a hovered row or button.</summary>
    public static void HoverFill(DrawContext dc, RectF r, float radius, bool hover, bool pressed = false)
    {
        if (!hover && !pressed) return;
        dc.FillRound(r, radius, dc.InkColor(pressed ? 0.18f : 0.10f));
    }

    /// <summary>A hairline that reads on both light and dark glass.</summary>
    public static void Divider(DrawContext dc, float x1, float x2, float y) =>
        dc.Line(new Vector2(x1, y), new Vector2(x2, y), dc.InkColor(0.12f), 1f);

    public static void Toggle(DrawContext dc, RectF r, bool on, float anim)
    {
        // anim: 0 = off position, 1 = on position (smoothed by the caller)
        float rad = r.H / 2;
        var track = on ? Accent : dc.InkColor(0.18f);
        dc.FillRound(r, rad, track);
        if (!on) dc.StrokeRound(r.Inflate(-0.5f), rad, dc.InkColor(0.35f), 1f);
        float knobR = rad - 4;
        float x = r.X + rad + (r.W - 2 * rad) * anim;
        dc.FillCircle(new Vector2(x, r.CenterY), knobR, on ? new Color4(1, 1, 1, 1) : dc.InkColor(0.85f));
    }

    public static void Slider(DrawContext dc, RectF track, float value, bool hover)
    {
        value = Math.Clamp(value, 0f, 1f);
        float h = 4;
        var bar = new RectF(track.X, track.CenterY - h / 2, track.W, h);
        dc.FillRound(bar, h / 2, dc.InkColor(0.18f));
        dc.FillRound(bar with { W = Math.Max(h, track.W * value) }, h / 2, Accent);
        var knob = new Vector2(track.X + track.W * value, track.CenterY);
        dc.FillCircle(knob, hover ? 9.5f : 8.5f, new Color4(1, 1, 1, 1));
        dc.FillCircle(knob, hover ? 5f : 4f, Accent);
    }

    /// <summary>A rounded button with a glyph and/or text. Returns its rectangle for hit testing.</summary>
    public static void Button(DrawContext dc, RectF r, string? glyph, string? text, bool hover, bool accent = false, float radius = 10)
    {
        if (accent) dc.FillRound(r, radius, WithAlpha(Accent, hover ? 1f : 0.88f));
        else
        {
            dc.FillRound(r, radius, dc.InkColor(hover ? 0.16f : 0.08f));
            dc.StrokeRound(r.Inflate(-0.5f), radius, dc.InkColor(0.10f), 1f);
        }
        var ink = accent ? new Color4(1, 1, 1, 1) : dc.InkColor(0.95f);
        if (glyph is not null && string.IsNullOrEmpty(text))
        {
            dc.Glyph(glyph, r, 15, ink);
        }
        else if (glyph is not null)
        {
            dc.Glyph(glyph, new RectF(r.X + 8, r.Y, 24, r.H), 14, ink);
            dc.Text(text!, new RectF(r.X + 36, r.Y, r.W - 44, r.H), 13, ink);
        }
        else if (text is not null)
        {
            dc.Text(text, r, 13, ink, HAlign.Center);
        }
    }

    /// <summary>Lower-case, accent-free, for search.</summary>
    public static string Fold(string s)
    {
        var d = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (char c in d)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    public static float Measure(string text, float size, FontWeight weight = FontWeight.Normal) =>
        App.Current.Engine.Draw?.MeasureText(text, size, weight) ?? text.Length * size * 0.55f;

    public static float Ease(float t) => 1 - MathF.Pow(1 - Math.Clamp(t, 0, 1), 3);
}
