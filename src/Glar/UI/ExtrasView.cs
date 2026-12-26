using System.Numerics;
using Vortice.DirectWrite;

namespace Glar;

/// <summary>The extras: a switch for each, or an arrow where there is something to open.</summary>
internal sealed class ExtrasView : PopupView
{
    private const float Wd = 720, Pad = 22, HeadH = 78, RowH = 66, Gap = 10;
    private string? _pressed;

    private sealed record Row(string Key, string Glyph, bool Opens = false, bool Both = false);
    private static readonly Row[] Rows =
    [
        new("alttab", Glyphs.Switcher), new("clip", Glyphs.Clipboard, Both: true),
        new("notch", "\uE9F6"), new("toasts", Glyphs.Bell),
        new("player", Glyphs.Music, Opens: true), new("album", Glyphs.Color),
        new("modes", Glyphs.Modes, Opens: true), new("timer", Glyphs.Timer, Opens: true),
        new("seconds", "\uE823"), new("dim", "\uE73F"),
        new("attention", "\uE7E7"), new("startpic", Pictures.Glyph, Opens: true),
    ];

    public override float CornerRadius => 28;
    public override Vector2 Measure() => new(Wd, HeadH + (Rows.Length + 1) / 2 * (RowH + Gap) - Gap + 48);

    private RectF At(int i)
    {
        float w = (G.W - 2 * Pad - Gap) / 2;
        return new RectF(G.X + Pad + i % 2 * (w + Gap), G.Y + HeadH + i / 2 * (RowH + Gap), w, RowH);
    }
    private static RectF OpenRect(RectF r) => new(r.Right - 44, r.CenterY - 17, 34, 34);
    private RectF Advanced => new(G.X + Pad, G.Bottom - 42, 230, 30);
    private RectF Tour => new(G.Right - Pad - 230, G.Bottom - 42, 230, 30);

    private static bool Value(string key)
    {
        var s = App.Settings;
        return key switch
        {
            "alttab" => s.AltTab, "clip" => s.ClipboardHistory, "notch" => s.Notch, "toasts" => s.NotchToasts, "album" => s.AlbumColors,
            "seconds" => s.ClockSeconds, "dim" => s.DimMinimized, "attention" => s.AttentionBounce, "player" => s.PlayerOpen,
            "modes" => s.ActiveMode.Length > 0, "timer" => Countdowns.All.Count > 0, "startpic" => Pictures.Has(Pictures.Launcher), _ => false,
        };
    }

    public override void Draw(DrawContext dc)
    {
        dc.Text(L.T("extras"), new RectF(G.X + Pad + 2, G.Y + 12, 400, 30), 20, dc.InkColor(0.97f), weight: FontWeight.SemiBold);
        dc.Text(L.T("extras.sub"), new RectF(G.X + Pad + 2, G.Y + 42, G.W - 2 * Pad, 20), 12, dc.InkColor(0.55f));
        for (int i = 0; i < Rows.Length; i++)
        {
            var row = Rows[i];
            var r = At(i);
            bool arrow = row.Opens || row.Both, overOpen = row.Both && Hover(OpenRect(r)), hover = Hover(r) && !overOpen;
            Ui.Raised(dc, r, 20, 0.85f, hover, _pressed == row.Key && hover);
            Ui.Disc(dc, new RectF(r.X + 12, r.CenterY - 19, 38, 38), row.Glyph, Anim(row.Key, Value(row.Key) ? 1 : 0), 15);
            float tx = r.X + 60, tw = (arrow ? OpenRect(r).X : r.Right) - 8 - tx;
            string sub = row.Key == "toasts" && App.Settings.NotchToasts && Toasts.Refused ? L.T("x.toasts.no") : L.T($"x.{row.Key}.sub");
            dc.Text(L.T("x." + row.Key), new RectF(tx, r.Y + 9, tw, 19), 13, dc.InkColor(0.96f), weight: FontWeight.SemiBold);
            dc.Text(sub, new RectF(tx, r.Y + 27, tw, 32), 11, dc.InkColor(0.56f), wrap: true);
            if (!arrow) continue;
            if (row.Both) Ui.RoundButton(dc, OpenRect(r), Glyphs.ChevronRight, 11, overOpen, _pressed == "open:" + row.Key);
            else dc.Glyph(Glyphs.ChevronRight, OpenRect(r), 11, dc.InkColor(hover ? 0.9f : 0.5f));
        }
        Ui.HoverFill(dc, Tour, 15, Hover(Tour), _pressed == "tour");
        dc.Text(L.T("extras.tour"), new RectF(Tour.X, Tour.Y, Tour.W - 30, Tour.H), 11.5f, dc.InkColor(Hover(Tour) ? 0.9f : 0.55f), HAlign.Right);
        dc.Glyph(Glyphs.Globe, new RectF(Tour.Right - 28, Tour.Y, 24, Tour.H), 11, dc.InkColor(0.55f));
        Ui.HoverFill(dc, Advanced, 15, Hover(Advanced), _pressed == "advanced");
        dc.Glyph(Glyphs.Settings, new RectF(Advanced.X + 6, Advanced.Y, 24, Advanced.H), 11, dc.InkColor(0.55f));
        dc.Text(L.T("advanced.look"), new RectF(Advanced.X + 34, Advanced.Y, Advanced.W - 40, Advanced.H), 11.5f, dc.InkColor(Hover(Advanced) ? 0.9f : 0.55f));
    }

    private string? Hit(Vector2 p)
    {
        if (Advanced.Contains(p)) return "advanced";
        if (Tour.Contains(p)) return "tour";
        for (int i = 0; i < Rows.Length; i++)
            if (At(i).Contains(p)) return Rows[i].Both && OpenRect(At(i)).Contains(p) ? "open:" + Rows[i].Key : Rows[i].Key;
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
        switch (hit)
        {
            case "alttab": s.AltTab = !s.AltTab; break;
            case "clip": s.ClipboardHistory = !s.ClipboardHistory; break;
            case "notch": s.Notch = !s.Notch; if (!s.Notch) s.NotchToasts = false; break;
            case "toasts" when s.NotchToasts && Toasts.Refused:
                s.NotchToasts = false;
                App.SaveSettings();
                App.ClosePopups();
                SystemStatus.OpenUri("ms-settings:privacy-notifications"); // where Windows can be told to allow it
                return;
            case "toasts": s.NotchToasts = !s.NotchToasts; Toasts.Retry(); break;
            case "album": s.AlbumColors = !s.AlbumColors; break;
            case "seconds": s.ClockSeconds = !s.ClockSeconds; break;
            case "dim": s.DimMinimized = !s.DimMinimized; break;
            case "attention": s.AttentionBounce = !s.AttentionBounce; break;
            case "open:clip": App.OpenClipboard(); return;
            case "player": App.TogglePlayer(); return;
            case "modes": App.OpenModes(); return;
            case "timer": App.ShowTimerMenu(); return;
            case "startpic": App.PickPicture(Pictures.Launcher); return;
            case "tour":
                App.ClosePopups();
                App.OpenTour();
                return;
            case "advanced":
                App.SaveLook();
                SystemStatus.Run("notepad.exe", $"\"{GlassLook.FilePath}\"");
                return;
        }
        App.ApplySettings();
        App.SaveSettings();
    }

    public override void OnKeyDown(int vk)
    {
        if (vk == Native.VK_ESCAPE) App.ClosePopups();
    }

    public override void OnDeactivated() => App.PopupDeactivated();
}
