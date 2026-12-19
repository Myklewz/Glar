using System.Numerics;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace GlassDock;

/// <summary>A glass context menu.</summary>
internal sealed class MenuView : PopupView
{
    private const float Pad = 6, RowH = 34, SepH = 9, HeaderH = 32;
    private List<MenuItem> _items = new();
    private int _pressed = -1;

    public override float CornerRadius => 16;

    public void SetItems(List<MenuItem> items)
    {
        _items = items;
        _pressed = -1;
        Invalidate();
    }

    public override Vector2 Measure()
    {
        float w = 190, h = Pad * 2;
        foreach (var it in _items)
        {
            if (it.Separator) { h += SepH; continue; }
            h += it.Header ? HeaderH : RowH;
            float tw = Ui.Measure(it.Text, 13, it.Header ? FontWeight.SemiBold : FontWeight.Normal) + 16 + 16 + (it.Glyph is not null || it.Icon is not null ? 30 : 0);
            w = MathF.Max(w, tw);
        }
        return new Vector2(MathF.Min(w, 380), h);
    }

    private IEnumerable<(MenuItem Item, RectF Rect, int Index)> Rows()
    {
        float y = G.Y + Pad;
        for (int i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            float h = it.Separator ? SepH : it.Header ? HeaderH : RowH;
            yield return (it, new RectF(G.X + Pad, y, G.W - 2 * Pad, h), i);
            y += h;
        }
    }

    public override void Draw(DrawContext dc)
    {
        foreach (var (it, r, i) in Rows())
        {
            if (it.Separator)
            {
                Ui.Divider(dc, r.X + 8, r.Right - 8, r.CenterY);
                continue;
            }
            bool active = it.Enabled && !it.Header;
            Ui.HoverFill(dc, r, 10, active && Hover(r), active && _pressed == i);
            float alpha = it.Enabled || it.Header ? 0.95f : 0.4f;
            // Red that stays readable on both bright and dark glass.
            var ink = it.Danger
                ? (dc.Ink > 0.5f ? new Color4(0.78f, 0.10f, 0.10f, alpha) : new Color4(1f, 0.52f, 0.50f, alpha))
                : dc.InkColor(alpha);
            float x = r.X + 10;
            if (it.Icon is not null)
            {
                dc.Image(it.Icon, RectF.FromCenter(x + 10, r.CenterY, 18, 18));
                x += 30;
            }
            else if (it.Glyph is not null)
            {
                dc.Glyph(it.Glyph, new RectF(x, r.Y, 20, r.H), 14, ink);
                x += 30;
            }
            dc.Text(it.Text, new RectF(x, r.Y, r.Right - x - 8, r.H), it.Header ? 12.5f : 13, it.Header ? dc.InkColor(0.6f) : ink,
                weight: it.Header ? FontWeight.SemiBold : FontWeight.Normal);
        }
    }

    public override void OnMouseDown(Vector2 p, MouseButton button)
    {
        _pressed = Hit(p);
        Invalidate();
    }

    public override void OnMouseUp(Vector2 p, MouseButton button)
    {
        int i = Hit(p);
        bool same = i >= 0 && i == _pressed;
        _pressed = -1;
        if (!same) return;
        var it = _items[i];
        if (!it.Enabled || it.Separator || it.Header) return;
        App.CloseMenus();
        try
        {
            it.Action?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Write($"Menu action '{it.Text}' failed: {ex}");
        }
    }

    private int Hit(Vector2 p)
    {
        foreach (var (it, r, i) in Rows())
        {
            if (r.Contains(p) && !it.Separator) return i;
        }
        return -1;
    }

    public override nint CursorAt(Vector2 p) => 0;
}

/// <summary>A small glass label above the dock.</summary>
internal sealed class TooltipView : PopupView
{
    private string _text = "";
    public override float CornerRadius => 12;
    public string Text => _text;

    public void SetText(string text)
    {
        if (text == _text) return;
        _text = text;
        Invalidate();
    }

    public override Vector2 Measure() => new(MathF.Min(Ui.Measure(_text, 12.5f) + 26, 420), 32);

    public override void Draw(DrawContext dc) => dc.Text(_text, G, 12.5f, dc.InkColor(0.95f), HAlign.Center);
}
