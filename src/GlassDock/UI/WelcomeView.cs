using System.Numerics;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace GlassDock;

/// <summary>
/// The first-run welcome: what Glass Dock can do in four lines, and a button to
/// install it properly (Start menu, Installed apps, starts with Windows) or just
/// try it from where it is.
/// </summary>
internal sealed class WelcomeView : PopupView
{
    private const float W = 560, Pad = 32;
    private string? _pressed;

    private static readonly (string Glyph, string Title, string Text)[] Tips =
    [
        (Glyphs.Apps, "welcome.tip1.title", "welcome.tip1"),
        (Glyphs.Open, "welcome.tip2.title", "welcome.tip2"),
        (Glyphs.NewWindow, "welcome.tip3.title", "welcome.tip3"),
        (Glyphs.Settings, "welcome.tip4.title", "welcome.tip4"),
    ];

    private const float TipH = 64, TopH = 118, ButtonsH = 84;

    public override float CornerRadius => 30;
    public override Vector2 Measure() => new(W, TopH + Tips.Length * TipH + NoteH + ButtonsH);

    /// <summary>Room for a line that says what Install does, while running from the download.</summary>
    private static float NoteH => OfferInstall ? 46 : 0;

    private static bool OfferInstall => !Installer.RunningInstalled;

    private RectF PrimaryRect => new(G.Right - Pad - 170, G.Bottom - ButtonsH + 22, 170, 42);
    private RectF SecondaryRect => new(G.Right - Pad - 170 - 12 - 150, G.Bottom - ButtonsH + 22, 150, 42);

    public override void Draw(DrawContext dc)
    {
        dc.Text(L.T("welcome.title"), new RectF(G.X + Pad, G.Y + 28, G.W - 2 * Pad, 36), 24, dc.InkColor(0.97f), HAlign.Left, FontWeight.SemiBold);
        dc.Text(L.T("welcome.subtitle"), new RectF(G.X + Pad, G.Y + 66, G.W - 2 * Pad, 24), 13, dc.InkColor(0.6f));

        for (int i = 0; i < Tips.Length; i++)
        {
            var (glyph, title, text) = Tips[i];
            float y = G.Y + TopH + i * TipH;
            var circle = new Vector2(G.X + Pad + 20, y + 22);
            dc.FillCircle(circle, 20, Ui.WithAlpha(Ui.Accent, 0.9f));
            dc.Glyph(glyph, new RectF(circle.X - 20, circle.Y - 20, 40, 40), 16, new Color4(1, 1, 1, 1));
            dc.Text(L.T(title), new RectF(G.X + Pad + 56, y + 2, G.W - 2 * Pad - 56, 22), 14, dc.InkColor(0.95f), HAlign.Left, FontWeight.SemiBold);
            dc.Text(L.T(text), new RectF(G.X + Pad + 56, y + 24, G.W - 2 * Pad - 56, 36), 12, dc.InkColor(0.65f), HAlign.Left, FontWeight.Normal, wrap: true);
        }

        if (OfferInstall)
        {
            dc.Text(L.T("welcome.install.note"), new RectF(G.X + Pad, G.Bottom - ButtonsH - NoteH + 2, G.W - 2 * Pad, NoteH - 6),
                12, dc.InkColor(0.6f), HAlign.Left, FontWeight.Normal, wrap: true);
        }
        Ui.Divider(dc, G.X + Pad, G.Right - Pad, G.Bottom - ButtonsH + 4);
        if (OfferInstall)
        {
            Ui.Button(dc, SecondaryRect, null, L.T("welcome.try"), Hover(SecondaryRect), radius: 12);
            Ui.Button(dc, PrimaryRect, null, L.T("welcome.install"), Hover(PrimaryRect), accent: true, radius: 12);
        }
        else
        {
            Ui.Button(dc, PrimaryRect, null, L.T("welcome.start"), Hover(PrimaryRect), accent: true, radius: 12);
        }
        dc.Text("Glass Dock " + Installer.VersionText, new RectF(G.X + Pad, G.Bottom - ButtonsH + 22, 160, 42), 11, dc.InkColor(0.4f));
    }

    public override void OnMouseDown(Vector2 p, MouseButton button)
    {
        if (button != MouseButton.Left) return;
        _pressed = PrimaryRect.Contains(p) ? "primary" : OfferInstall && SecondaryRect.Contains(p) ? "secondary" : null;
        Invalidate();
    }

    public override void OnMouseUp(Vector2 p, MouseButton button)
    {
        var pressed = _pressed;
        _pressed = null;
        Invalidate();
        if (pressed == "primary" && PrimaryRect.Contains(p))
        {
            if (OfferInstall) App.InstallAndRestart();
            else App.FinishWelcome();
        }
        else if (pressed == "secondary" && SecondaryRect.Contains(p))
        {
            App.FinishWelcome();
        }
    }

    public override void OnKeyDown(int vk)
    {
        if (vk == Native.VK_ESCAPE) App.FinishWelcome();
        else if (vk == Native.VK_RETURN) { if (OfferInstall) App.InstallAndRestart(); else App.FinishWelcome(); }
    }
}
