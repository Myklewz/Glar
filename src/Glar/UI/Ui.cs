using System.Globalization;
using System.Numerics;
using System.Text;
using Microsoft.Win32;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace Glar;

internal enum Placement { AboveDock, AtPoint, Center, TopCenter }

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
    /// <summary>For panels that don't belong to a dock: the monitor they are on, and its scale.</summary>
    public Native.RECT? OwnScreen;
    public float? OwnScale;

    // Size changes glide: the glass springs from the old size to the new one.
    internal Spring SizeW = new(0, 420, 40), SizeH = new(0, 420, 40);
    internal Vector2 WantSize, Envelope;
    internal bool Resizing;

    private readonly Dictionary<string, Smooth> _anims = new();

    /// <summary>
    /// A value that glides to <paramref name="target"/> over a few frames, so state changes
    /// (a toggle turning on, a list opening) ease instead of jumping.
    /// </summary>
    protected float Anim(string key, float target, float speed = 14f)
    {
        if (!_anims.TryGetValue(key, out var a))
        {
            _anims[key] = new Smooth(target, speed);
            return target;
        }
        if (a.Target != target)
        {
            a.Target = target;
            _anims[key] = a;
        }
        return a.Value;
    }

    /// <summary>Advances every <see cref="Anim"/> value. True while any is still moving.</summary>
    internal bool StepAnims(float dt)
    {
        if (_anims.Count == 0) return false;
        bool moving = false;
        foreach (var key in _anims.Keys.ToArray())
        {
            var a = _anims[key];
            if (a.Step(dt)) moving = true;
            _anims[key] = a;
        }
        return moving;
    }

    protected Vector2 Mouse = new(-1000, -1000);
    protected bool MouseInside;

    /// <summary>The glass rectangle (DIPs, window-relative).</summary>
    protected RectF G => Panel.Glass;

    public override bool TakesAlbum => true;
    public override float? OwnInk => TakesAlbum && Album.On ? 0 : null;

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

    /// <summary>The colour of what is on or chosen: Windows' accent colour, or the album cover's.</summary>
    public static Color4 Accent => Album.Tint(WindowsAccent);

    /// <summary>The accent as a colour for text and thin symbols.</summary>
    public static Color4 AccentInk => Album.Ink(Accent);

    /// <summary>The Windows accent colour (from personalisation), softened a little for glass.</summary>
    private static Color4 WindowsAccent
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
                    // A grey or near-black accent would make every lit control grey on grey,
                    // with on and off looking alike: keep Glar's blue then.
                    float max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
                    bool vivid = max > 0.05f && (max - min) / max >= 0.28f;
                    // Lift very dark accents so they read on glass.
                    float l = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                    if (l < 0.35f)
                    {
                        float k = (0.35f - l) / (1 - l);
                        r += (1 - r) * k; g += (1 - g) * k; b += (1 - b) * k;
                    }
                    if (vivid) c = new Color4(r, g, b, 1f);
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

    private static readonly Color4 White = new(1, 1, 1, 1);

    private static Color4 Mix(Color4 a, Color4 b, float t) =>
        new(a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t, a.A + (b.A - a.A) * t);

    /// <summary>The accent a little lighter (top of a lit surface) or darker (its base).</summary>
    private static Color4 Lighter(Color4 c, float t) => Mix(c, White, t);
    private static Color4 Darker(Color4 c, float t) => new(c.R * (1 - t), c.G * (1 - t), c.B * (1 - t), c.A);

    // ------------------------------------------------------------------ materials
    // Controls are part of the glass: the panel's own glass rises under each one (the shader
    // bends light through the rounded edge and drops a soft shadow around it). Direct2D only
    // adds a faint sheen and a crisp rim on top, so the shape stays sharp.

    /// <summary>How far the glass rises under a control: pressed sinks it back in.</summary>
    private static float LiftOf(float lift, bool hover, bool pressed) =>
        lift * (pressed ? 0.35f : hover ? 1.3f : 0.9f);

    /// <summary>A raised piece of the glass itself, lit from above, with a bright top rim.</summary>
    public static void Raised(DrawContext dc, RectF r, float radius, float lift = 1f, bool hover = false, bool pressed = false) =>
        Raised(dc, r, radius, lift, hover, pressed, true);

    private static void Raised(DrawContext dc, RectF r, float radius, float lift, bool hover, bool pressed, bool bump)
    {
        if (bump) dc.Bump(r, radius, LiftOf(lift, hover, pressed));
        if (dc.Collecting) return;
        float k = lift * (pressed ? 1.5f : hover ? 1.35f : 1f);
        dc.FillRoundGradient(r, radius, (0, dc.InkColor(0.07f * k)), (1, dc.InkColor(0.02f * k)));
        RaisedRim(dc, r, radius, lift * (hover ? 1.15f : 0.8f));
    }

    /// <summary>The lit edge alone: bright at the top, faint along the sides, a little back at the bottom.</summary>
    public static void RaisedRim(DrawContext dc, RectF r, float radius, float strength = 1f)
    {
        float l = 1 - dc.Ink; // highlights only read on dark glass; on bright glass the edge is ink
        var top = l > 0.5f ? WithAlpha(White, 0.42f * strength) : dc.InkColor(0.16f * strength);
        var mid = l > 0.5f ? WithAlpha(White, 0.07f * strength) : dc.InkColor(0.08f * strength);
        var bot = l > 0.5f ? WithAlpha(White, 0.16f * strength) : dc.InkColor(0.12f * strength);
        dc.StrokeRoundGradient(r.Inflate(-0.5f), Math.Max(0, radius - 0.5f), 1f, (0, top), (0.45f, mid), (1, bot));
    }

    /// <summary>The accent surface: lit gradient, glossy top, soft coloured glow. on: 0…1.</summary>
    public static void AccentSurface(DrawContext dc, RectF r, float radius, float on = 1f, bool hover = false, bool pressed = false, bool glow = true)
    {
        if (on <= 0.01f) return;
        var a = Accent;
        AccentGlass(dc, r, radius, on, hover, pressed);
        if (dc.Collecting) return;
        if (glow) dc.Glow(r, radius, WithAlpha(a, 0.55f * on * (hover ? 1.2f : 1f)), 12, 6, 2);
        float p = pressed ? 0.12f : 0;
        // The glass underneath is already tinted; this layer keeps the colour rich and lets
        // a little of the bent backdrop show through.
        dc.FillRoundGradient(r, radius,
            (0, WithAlpha(Darker(Lighter(a, hover ? 0.30f : 0.22f), p), 0.62f * on)),
            (1, WithAlpha(Darker(a, 0.18f + p), 0.72f * on)));
        // Gloss: the top half catches the light.
        var gloss = new RectF(r.X + 1, r.Y + 1, r.W - 2, r.H * 0.55f);
        dc.FillRoundGradient(gloss, Math.Max(0, radius - 1), (0, WithAlpha(White, 0.28f * on)), (1, WithAlpha(White, 0)));
        dc.StrokeRoundGradient(r.Inflate(-0.5f), Math.Max(0, radius - 0.5f), 1f,
            (0, WithAlpha(White, 0.55f * on)), (0.5f, WithAlpha(White, 0.10f * on)), (1, WithAlpha(White, 0.18f * on)));
    }

    /// <summary>The glass under an accent control: raised and coloured through.</summary>
    private static void AccentGlass(DrawContext dc, RectF r, float radius, float on, bool hover, bool pressed) =>
        dc.Bump(r, radius, LiftOf(1f, hover, pressed), Accent, 0.6f * Math.Clamp(on, 0, 1));

    /// <summary>A well pressed into the glass (text fields): shaded at the top, lit along the bottom edge.</summary>
    public static void Inset(DrawContext dc, RectF r, float radius, bool focused)
    {
        dc.Bump(r, radius, -0.55f);
        if (dc.Collecting) return;
        float l = 1 - dc.Ink;
        dc.FillRoundGradient(r, radius, (0, new Color4(0, 0, 0, 0.10f + 0.08f * l)), (1, new Color4(0, 0, 0, 0.03f + 0.03f * l)));
        dc.StrokeRoundGradient(r.Inflate(-0.5f), Math.Max(0, radius - 0.5f), 1f,
            (0, new Color4(0, 0, 0, 0.22f)), (0.5f, new Color4(0, 0, 0, 0.04f)), (1, WithAlpha(White, 0.20f * l)));
        if (focused) dc.StrokeRound(r.Inflate(-0.5f), radius - 0.5f, WithAlpha(Accent, 0.75f), 1.3f);
    }

    /// <summary>Soft highlight behind a hovered row or button.</summary>
    public static void HoverFill(DrawContext dc, RectF r, float radius, bool hover, bool pressed = false)
    {
        if (!hover && !pressed) return;
        // A hovered row rises a little out of the glass.
        dc.Bump(r, radius, pressed ? 0.15f : 0.35f);
        dc.FillRound(r, radius, dc.InkColor(pressed ? 0.10f : 0.05f));
    }

    /// <summary>A hairline that fades out at both ends.</summary>
    public static void Divider(DrawContext dc, float x1, float x2, float y)
    {
        float w = x2 - x1, f = MathF.Min(40, w * 0.2f);
        var c = dc.InkColor(0.13f);
        dc.Line(new Vector2(x1 + f, y), new Vector2(x2 - f, y), c, 1f);
        for (int i = 0; i < 8; i++)
        {
            float t0 = i / 8f, t1 = (i + 1) / 8f;
            var ci = dc.InkColor(0.13f * (i + 0.5f) / 8f);
            dc.Line(new Vector2(x1 + f * t0, y), new Vector2(x1 + f * t1, y), ci, 1f);
            dc.Line(new Vector2(x2 - f * t1, y), new Vector2(x2 - f * t0, y), ci, 1f);
        }
    }

    public static void Toggle(DrawContext dc, RectF r, bool on, float anim)
    {
        // anim: 0 = off position, 1 = on position (smoothed by the caller)
        float rad = r.H / 2;
        dc.Bump(r, rad, -0.45f + 0.9f * anim, Accent, 0.6f * anim);
        dc.FillRoundGradient(r, rad, (0, dc.InkColor(0.12f)), (1, dc.InkColor(0.06f)));
        if (!dc.Collecting && anim > 0.01f)
        {
            var a = Accent;
            dc.FillRoundGradient(r, rad, (0, WithAlpha(Lighter(a, 0.2f), 0.6f * anim)), (1, WithAlpha(Darker(a, 0.15f), 0.7f * anim)));
            dc.StrokeRoundGradient(r.Inflate(-0.5f), rad - 0.5f, 1f, (0, WithAlpha(White, 0.5f * anim)), (1, WithAlpha(White, 0.15f * anim)));
        }
        if (anim < 0.99f) dc.StrokeRound(r.Inflate(-0.5f), rad, dc.InkColor(0.22f * (1 - anim)), 1f);
        float knobR = rad - 3;
        float x = r.X + rad + (r.W - 2 * rad) * anim;
        Knob(dc, new Vector2(x, r.CenterY), knobR);
    }

    /// <summary>A white knob with a contact shadow and a soft top highlight.</summary>
    private static void Knob(DrawContext dc, Vector2 c, float radius)
    {
        var kr = RectF.FromCenter(c.X, c.Y, radius * 2, radius * 2);
        dc.Bump(kr, radius, 1.1f, White, 0.75f);
        if (dc.Collecting) return;
        dc.FillCircle(c + new Vector2(0, 1.5f), radius + 1.2f, new Color4(0, 0, 0, 0.18f));
        dc.FillCircle(c + new Vector2(0, 0.7f), radius + 0.6f, new Color4(0, 0, 0, 0.12f));
        var r = RectF.FromCenter(c.X, c.Y, radius * 2, radius * 2);
        dc.FillRoundGradient(r, radius, (0, WithAlpha(White, 0.9f)), (1, new Color4(0.90f, 0.91f, 0.94f, 0.8f)));
        dc.StrokeRoundGradient(r.Inflate(-0.5f), radius - 0.5f, 1f, (0, WithAlpha(White, 1)), (1, new Color4(0, 0, 0, 0.10f)));
    }

    /// <summary>A slim slider: a recessed track with an accent fill that glows, and a white knob.</summary>
    public static void Slider(DrawContext dc, RectF track, float value, bool hover)
    {
        value = Math.Clamp(value, 0f, 1f);
        float h = 6;
        var bar = new RectF(track.X, track.CenterY - h / 2, track.W, h);
        dc.Bump(bar.Inflate(1), h / 2 + 1, -0.5f);
        dc.FillRoundGradient(bar, h / 2, (0, dc.InkColor(0.10f)), (1, dc.InkColor(0.20f)));
        var fill = bar with { W = Math.Max(h, track.W * value) };
        AccentSurface(dc, fill, h / 2, 1, hover, glow: true);
        Knob(dc, new Vector2(track.X + track.W * value, track.CenterY), hover ? 10f : 9f);
    }

    /// <summary>
    /// The big capsule slider (volume): a raised glass track that fills with light from the
    /// left, a glyph inside the fill. Returns the glyph's hit area.
    /// </summary>
    public static RectF Capsule(DrawContext dc, RectF r, float value, string glyph, string? label, bool hover, bool dim = false)
    {
        value = Math.Clamp(value, 0f, 1f);
        float rad = r.H / 2;
        // The track is a groove in the glass; the fill is a bright piece of glass set into it.
        dc.Bump(r, rad, -0.5f);
        if (!dc.Collecting)
        {
            dc.FillRoundGradient(r, rad, (0, new Color4(0, 0, 0, 0.10f)), (1, dc.InkColor(0.05f)));
            dc.StrokeRoundGradient(r.Inflate(-0.5f), rad - 0.5f, 1f, (0, new Color4(0, 0, 0, 0.18f)), (0.6f, new Color4(0, 0, 0, 0.03f)), (1, WithAlpha(White, 0.22f * (1 - dc.Ink))));
        }
        if (value > 0)
        {
            float w = MathF.Max(r.H, r.W * value);
            var f = r with { W = w };
            float a = dim ? 0.5f : 0.82f;
            dc.Bump(f.Inflate(-2), rad - 2, hover ? 1.1f : 0.9f, White, dim ? 0.45f : 0.8f);
            dc.FillRoundGradient(f, rad, (0, new Color4(1, 1, 1, a)), (1, new Color4(0.88f, 0.90f, 0.95f, a * 0.9f)));
            dc.StrokeRoundGradient(f.Inflate(-0.5f), rad - 0.5f, 1f, (0, WithAlpha(White, 1)), (1, new Color4(0, 0, 0, 0.08f)));
            // A darker line where the fill ends reads as its edge.
            if (w < r.W - 2) dc.FillRound(new RectF(f.Right - 10, f.Y + f.H * 0.3f, 3, f.H * 0.4f), 1.5f, new Color4(0.1f, 0.12f, 0.2f, 0.18f));
        }
        var icon = new RectF(r.X + 4, r.Y, r.H, r.H);
        bool onFill = r.W * value > r.H * 0.75f;
        dc.Glyph(glyph, icon, r.H * 0.40f, onFill ? new Color4(0.08f, 0.10f, 0.16f, 0.88f) : dc.InkColor(0.9f));
        if (label is not null)
        {
            bool labelOnFill = r.W * value > r.W - 54;
            dc.Text(label, new RectF(r.Right - 64, r.Y, 48, r.H), 14, labelOnFill ? new Color4(0.08f, 0.10f, 0.16f, 0.85f) : dc.InkColor(0.92f), HAlign.Right, FontWeight.SemiBold);
        }
        return icon;
    }

    /// <summary>
    /// A round button made of the same bright glass as a slider's fill, with a dark glyph,
    /// so it reads on any background.
    /// </summary>
    public static void LightButton(DrawContext dc, RectF r, string glyph, float glyphSize, bool hover, bool pressed)
    {
        float rad = MathF.Min(r.W, r.H) / 2;
        dc.Bump(r.Inflate(-2), rad - 2, pressed ? 0.4f : hover ? 1.2f : 0.9f, White, 0.8f);
        float a = pressed ? 0.7f : hover ? 0.95f : 0.85f;
        dc.FillRoundGradient(r, rad, (0, new Color4(1, 1, 1, a)), (1, new Color4(0.88f, 0.90f, 0.95f, a * 0.9f)));
        dc.StrokeRoundGradient(r.Inflate(-0.5f), rad - 0.5f, 1f, (0, WithAlpha(White, 1)), (1, new Color4(0, 0, 0, 0.10f)));
        dc.Glyph(glyph, r, glyphSize, new Color4(0.08f, 0.10f, 0.16f, 0.85f));
    }

    /// <summary>A rounded button with a glyph and/or text.</summary>
    public static void Button(DrawContext dc, RectF r, string? glyph, string? text, bool hover, bool accent = false, float radius = 10)
    {
        if (accent) AccentSurface(dc, r, radius, 1, hover);
        else Raised(dc, r, radius, 1, hover);
        var ink = accent ? White : dc.InkColor(0.95f);
        if (glyph is not null && string.IsNullOrEmpty(text))
        {
            dc.Glyph(glyph, r, 15, ink);
        }
        else if (glyph is not null)
        {
            dc.Glyph(glyph, new RectF(r.X + 8, r.Y, 24, r.H), 14, ink);
            dc.Text(text!, new RectF(r.X + 36, r.Y, r.W - 44, r.H), 13, ink, weight: FontWeight.Medium);
        }
        else if (text is not null)
        {
            dc.Text(text, r, 13, ink, HAlign.Center, FontWeight.SemiBold);
        }
    }

    // ------------------------------------------------------------------ the tile look

    public const float CardRadius = 18;

    /// <summary>A raised pane that groups related controls.</summary>
    public static void Card(DrawContext dc, RectF r, float radius = CardRadius) => Raised(dc, r, radius, 0.75f);

    /// <summary>A round icon: the lit accent when on (0…1), raised glass when off.</summary>
    public static void Disc(DrawContext dc, RectF r, string glyph, float on, float glyphSize = 15, bool hover = false, bool pressed = false)
    {
        float rad = r.H / 2;
        // One piece of glass that warms into the accent as it turns on.
        dc.Bump(r, rad, LiftOf(1f, hover, pressed), Accent, 0.6f * Math.Clamp(on, 0, 1));
        if (on < 0.99f) Raised(dc, r, rad, 1 - on, hover, pressed, false);
        if (on > 0.01f && !dc.Collecting) AccentSurface(dc, r, rad, on, hover, pressed);
        dc.Glyph(glyph, r, glyphSize, on > 0.5f ? White : dc.InkColor(0.9f));
    }

    /// <summary>
    /// A tile: icon disc at the top left, a (wrapping) label under it. Toggles light up in
    /// the accent colour when on.
    /// </summary>
    public static void Tile(DrawContext dc, RectF r, string glyph, string label, float on, bool hover, bool pressed, bool action = false, string? sub = null)
    {
        Raised(dc, r, CardRadius, 0.8f, hover, pressed);
        if (on > 0.01f) dc.FillRound(r, CardRadius, WithAlpha(Accent, 0.10f * on));
        Disc(dc, new RectF(r.X + 12, r.Y + 12, 36, 36), glyph, on, 15);
        if (sub is null)
        {
            dc.Text(label, new RectF(r.X + 13, r.Y + 54, r.W - 22, r.H - 58), 12.5f, dc.InkColor(0.94f), weight: FontWeight.SemiBold, wrap: true);
        }
        else
        {
            dc.Text(label, new RectF(r.X + 13, r.Y + 54, r.W - 22, 20), 12.5f, dc.InkColor(0.94f), weight: FontWeight.SemiBold);
            dc.Text(sub, new RectF(r.X + 13, r.Y + 73, r.W - 22, 18), 11, dc.InkColor(0.55f));
        }
    }

    /// <summary>A round action with its name underneath (Control Center style). r is the disc.</summary>
    public static void DiscAction(DrawContext dc, RectF r, string glyph, string label, float on, bool hover, bool pressed, float labelW)
    {
        Disc(dc, r, glyph, on, r.H * 0.36f, hover, pressed);
        dc.Text(label, new RectF(r.CenterX - labelW / 2, r.Bottom + 6, labelW, 34), 12, dc.InkColor(hover ? 0.96f : 0.78f), HAlign.Center, FontWeight.Medium, wrap: true);
    }

    /// <summary>A quiet link at the foot of a panel: glyph, text and a chevron, lit on hover.</summary>
    public static void LinkRow(DrawContext dc, RectF r, string glyph, string text, bool hover, bool pressed)
    {
        HoverFill(dc, r, 12, hover, pressed);
        var ink = dc.InkColor(hover ? 0.95f : 0.66f);
        dc.Glyph(glyph, new RectF(r.X + 6, r.Y, 28, r.H), 13, ink);
        dc.Text(text, new RectF(r.X + 36, r.Y, r.W - 70, r.H), 13, ink, weight: FontWeight.Medium);
        dc.Glyph(Glyphs.ChevronRight, new RectF(r.Right - 30, r.Y, 22, r.H), 10, dc.InkColor(hover ? 0.8f : 0.4f));
    }

    /// <summary>A round button (media controls and the like).</summary>
    public static void RoundButton(DrawContext dc, RectF r, string glyph, float glyphSize, bool hover, bool pressed, bool accent = false)
    {
        float rad = r.H / 2;
        if (accent) AccentSurface(dc, r, rad, 1, hover, pressed);
        else HoverFill(dc, r, rad, hover, pressed);
        dc.Glyph(glyph, r, glyphSize, accent ? White : dc.InkColor(hover ? 1f : 0.88f));
    }

    /// <summary>A few options side by side in a groove, the chosen one raised. pos glides to the choice.</summary>
    public static void Segments(DrawContext dc, RectF bar, string[] labels, int chosen, float pos, Func<RectF, bool> hover)
    {
        Inset(dc, bar, 12, false);
        if (chosen >= 0) Raised(dc, Segment(bar, 0, labels.Length) is var a ? (a with { X = a.X + pos * a.W }).Inflate(-1) : bar, 9, 1.3f);
        for (int i = 0; i < labels.Length; i++)
        {
            var r = Segment(bar, i, labels.Length);
            if (i != chosen && hover(r)) dc.FillRound(r, 9, dc.InkColor(0.06f));
            dc.Text(labels[i], r.Inflate(-4, 0), 12, dc.InkColor(i == chosen ? 0.96f : 0.62f), HAlign.Center, i == chosen ? FontWeight.SemiBold : FontWeight.Normal);
        }
    }

    public static RectF Segment(RectF bar, int i, int n)
    {
        var s = bar.Inflate(-3);
        return new RectF(s.X + i * s.W / n, s.Y, s.W / n, s.H);
    }

    /// <summary>The music as small bars that move with it; at rest they are dots.</summary>
    public static void Bars(DrawContext dc, RectF r, int count, Color4 color, bool playing)
    {
        float w = r.W / (count * 2 - 1);
        for (int i = 0; i < count; i++)
        {
            float v = playing ? Spectrum.Band(i * (Spectrum.Count - 2) / Math.Max(1, count - 1)) : 0;
            float h = MathF.Max(w, r.H * v);
            dc.FillRound(new RectF(r.X + i * 2 * w, r.CenterY - h / 2, w, h), w / 2, color);
        }
    }

    /// <summary>Glass stained dark in the colour of a cover: white text reads on it over anything.</summary>
    public static void Stain(DrawContext dc, RectF glass, float radius, Vector3[]? colors, float strength, float depth = 0.36f)
    {
        var plain = new Vector3(0.05f, 0.06f, 0.09f);
        // One colour at the top, another at the bottom: mixed together they would only be mud.
        var (a, b) = colors is { Length: 3 } ? (colors[0] * depth, colors[1] * depth * 0.7f) : (plain, plain * 0.6f);
        dc.FillRoundGradient(glass.Inflate(-1), radius - 1, (0, new Color4(a.X, a.Y, a.Z, strength)), (1, new Color4(b.X, b.Y, b.Z, strength + 0.08f)));
    }

    /// <summary>An album cover, or a note on the accent colour where there is none.</summary>
    public static void Cover(DrawContext dc, RectF r, float radius, IconImage? art, float glyph)
    {
        if (art is not null) dc.ImageRound(art, r, radius);
        else
        {
            dc.FillRoundGradient(r, radius, (0, WithAlpha(Accent, 0.9f)), (1, WithAlpha(Accent, 0.55f)));
            dc.Glyph(Glyphs.Music, r, glyph, new Color4(1, 1, 1, 0.95f));
        }
        RaisedRim(dc, r, radius, 0.8f);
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
