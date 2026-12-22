using System.Numerics;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace Glar;

/// <summary>
/// "Send to phone": the QR code of the link, how the download is going, and Stop. Closing
/// the panel leaves the share on; the dock's right-click menu opens it again.
/// </summary>
internal sealed class PhoneView : PopupView
{
    public const string PhoneGlyph = "\uE8EA";
    private const float Wd = 312, Pad = 18, HeadH = 46, Square = 224, ButtonH = 38, HintH = 38, StatusH = 34, NoteH = 50;

    private PhoneShare? _share;
    private int _version = -1;
    private QrCode? _qr;
    private bool _pressed;
    // The window in front when the panel opened, and one that came up by itself since.
    private nint _front, _prompt;

    public override float CornerRadius => 28;

    public void Set(PhoneShare share)
    {
        _share = share;
        _version = -1;
        _qr = null;
        _front = Native.GetForegroundWindow();
        _prompt = 0;
        Invalidate();
    }

    /// <summary>
    /// Whether the point is on a window that came up while the panel was open: the
    /// firewall's question, the first time. Answering it shouldn't take the code away.
    /// </summary>
    public bool OnPrompt(int x, int y) =>
        _prompt != 0 && Native.GetAncestor(Native.WindowFromPoint(new Native.POINT(x, y)), Native.GA_ROOT) == _prompt;

    private static bool ShowsCode(PhoneShare.Status s) => s.Phase is PhoneShare.Phase.Starting or PhoneShare.Phase.Running || s.Downloading;

    public override Vector2 Measure()
    {
        float body = _share is { } share && ShowsCode(share.Now) ? Square + 8 + HintH + StatusH + NoteH + 6 : 74;
        return new(Wd, Pad + HeadH + 10 + body + ButtonH + Pad);
    }

    private RectF ButtonRect => new(G.X + Pad, G.Bottom - Pad - ButtonH, G.W - 2 * Pad, ButtonH);

    public override bool Update(float dt)
    {
        if (_share is not { } share) return false;
        if (_prompt == 0 && Panel.Wanted && Native.GetForegroundWindow() is var fg && fg != 0)
        {
            if (_front == 0) _front = fg;
            else if (fg != _front) _prompt = fg;
        }
        int v = share.Version;
        if (v != _version)
        {
            _version = v;
            if (_qr is null && share.Url is { } url) _qr = QrCode.Encode(url);
            Invalidate();
        }
        return false;
    }

    public override void Draw(DrawContext dc)
    {
        if (_share is not { } share) return;
        var s = share.Now;

        var disc = new RectF(G.X + Pad, G.Y + Pad + 3, 40, 40);
        Ui.Disc(dc, disc, PhoneGlyph, 1, 17);
        float tx = disc.Right + 12, tw = G.Right - Pad - tx;
        dc.Text(L.T("phone.send"), new RectF(tx, G.Y + Pad + 2, tw, 22), 15, dc.InkColor(0.97f), weight: FontWeight.SemiBold);
        // The size keeps its place; long names give way.
        string size = s.Files == 0 ? "" : (s.Files > 1 ? L.T("phone.files", s.Files) + " · " : "") + PhoneShare.FormatSize(s.Size);
        float sw = size.Length == 0 ? 0 : MathF.Ceiling(Ui.Measure(size, 12.5f)) + 2;
        float nw = MathF.Min(MathF.Ceiling(Ui.Measure(share.Title, 12.5f)) + 2, MathF.Max(0, tw - sw - 8));
        dc.Text(share.Title, new RectF(tx, G.Y + Pad + 23, nw, 19), 12.5f, dc.InkColor(0.75f));
        dc.Text(size, new RectF(tx + nw + 8, G.Y + Pad + 23, sw, 19), 12.5f, dc.InkColor(0.5f));

        float y = G.Y + Pad + HeadH + 10;
        bool code = ShowsCode(s);
        if (code)
        {
            DrawCode(dc, G.CenterX, y);
            y += Square + 8;
            dc.Text(L.T("phone.scan"), new RectF(G.X + Pad, y, G.W - 2 * Pad, HintH), 13, dc.InkColor(0.95f), HAlign.Center, FontWeight.Medium, wrap: true);
            y += HintH;
            DrawStatus(dc, s, new RectF(G.X + Pad, y, G.W - 2 * Pad, StatusH));
            y += StatusH;
            dc.Text(L.T("phone.note"), new RectF(G.X + Pad, y, G.W - 2 * Pad, NoteH), 11, dc.InkColor(0.5f), HAlign.Center, wrap: true);
        }
        else
        {
            string text = s.Phase switch
            {
                PhoneShare.Phase.NoNetwork => L.T("phone.nonetwork"),
                PhoneShare.Phase.NoFiles => L.T("phone.nofiles"),
                PhoneShare.Phase.TooMany => L.T("phone.toomany"),
                PhoneShare.Phase.Failed => L.T("phone.failed"),
                _ => L.T(s.Sent > 0 && s.Sent == s.Files ? "phone.sent" : "phone.ended"),
            };
            dc.Text(text, new RectF(G.X + Pad, y, G.W - 2 * Pad, 62), 13, dc.InkColor(0.85f), HAlign.Center, wrap: true);
        }
        Ui.Button(dc, ButtonRect, null, L.T(code ? "phone.stop" : "close"), Hover(ButtonRect), radius: ButtonH / 2);
    }

    /// <summary>
    /// The code on a white square. Every module covers whole screen pixels, so its edges
    /// stay sharp at any display scaling, with the four light modules around it scanners need.
    /// </summary>
    private void DrawCode(DrawContext dc, float centerX, float top)
    {
        float s = Panel.Scale;
        var square = new RectF(centerX - Square / 2, top, Square, Square);
        dc.FillRound(square, 18, new Color4(1, 1, 1, 1));
        if (_qr is not { } qr) return;
        int module = Math.Max(1, (int)(Square * s) / (qr.Size + 8));
        int x0 = (int)MathF.Round(square.CenterX * s) - module * qr.Size / 2;
        int y0 = (int)MathF.Round(square.CenterY * s) - module * qr.Size / 2;
        var ink = new Color4(0.03f, 0.04f, 0.07f, 1);
        for (int row = 0; row < qr.Size; row++)
        {
            for (int col = 0; col < qr.Size; col++)
            {
                if (!qr[col, row]) continue;
                int from = col;
                while (col + 1 < qr.Size && qr[col + 1, row]) col++;
                dc.FillRect(new RectF((x0 + from * module) / s, (y0 + row * module) / s, (col - from + 1) * module / s, module / s), ink);
            }
        }
    }

    private void DrawStatus(DrawContext dc, PhoneShare.Status s, RectF r)
    {
        string text = s.Phase == PhoneShare.Phase.Starting ? L.T("phone.preparing")
            : s.Downloading ? L.T("phone.downloading", s.Percent)
            : s.Sent == 0 ? L.T("phone.waiting")
            : s.Sent == s.Files ? L.T("phone.sent")
            : L.T("phone.sent.some", s.Sent, s.Files);
        dc.Text(text, new RectF(r.X, r.Y + 2, r.W, 20), 13, dc.InkColor(s.Downloading || s.Sent > 0 ? 0.95f : 0.62f), HAlign.Center, FontWeight.SemiBold);
        float on = Anim("bar", s.Downloading ? 1 : 0);
        if (on < 0.02f) return;
        var track = new RectF(r.X + 30, r.Y + 25, r.W - 60, 4);
        dc.FillRound(track, 2, dc.InkColor(0.15f * on));
        float w = track.W * (s.Downloading ? s.Percent : 100) / 100f;
        if (w >= 4) dc.FillRound(track with { W = w }, 2, Ui.WithAlpha(Ui.Accent, on));
    }

    public override void OnMouseDown(Vector2 p, MouseButton button)
    {
        _pressed = button == MouseButton.Left && ButtonRect.Contains(p);
        Invalidate();
    }

    public override void OnMouseUp(Vector2 p, MouseButton button)
    {
        bool click = _pressed && ButtonRect.Contains(p);
        _pressed = false;
        Invalidate();
        if (!click) return;
        _share?.Stop();
        App.ClosePopups();
    }

    public override void OnHidden()
    {
        base.OnHidden();
        _pressed = false;
    }
}
