using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.DirectWrite;

namespace Glar;

/// <summary>
/// Alt+Tab in glass: every open window as a live picture, the one used last first. It never
/// takes the keyboard, so letting go of everything leaves things as they were.
/// </summary>
internal sealed class SwitcherView : PopupView
{
    private const float Pad = 18, Gap = 10, Head = 34, Edge = 9;

    private sealed class Card
    {
        public required TrackedWindow Window;
        public nint Thumb;
        public float Aspect = 16 / 9f;
        public RectF At; // from the glass's top left corner
        public (Native.RECT, byte) Shown;
    }

    private readonly List<Card> _cards = new();
    private int _chosen;
    private Smooth _x = new(0, 24), _y = new(0, 24), _w = new(0, 24), _h = new(0, 24);
    private Vector2 _size;
    private bool _moved; // the pointer has moved since it opened: only then does it choose

    public override float CornerRadius => 28;
    public override Vector2 Measure() => _size;
    public TrackedWindow? Chosen => _chosen >= 0 && _chosen < _cards.Count ? _cards[_chosen].Window : null;
    public int Count => _cards.Count;

    public void Open(IEnumerable<TrackedWindow> windows, bool fromEnd)
    {
        Release();
        foreach (var w in windows.Take(40)) _cards.Add(new Card { Window = w });
        _chosen = _cards.Count < 2 ? 0 : fromEnd ? _cards.Count - 1 : 1;
        _moved = false;
    }

    /// <summary>Connects the live pictures; not needed for a quick switch that never shows.</summary>
    public void Connect()
    {
        foreach (var c in _cards)
        {
            if (Native.DwmRegisterThumbnail(Panel.VisualHandle, c.Window.Handle, out var t) == 0) c.Thumb = t;
            c.Aspect = AspectOf(c);
        }
        Arrange();
        Snap();
    }

    private static float AspectOf(Card c)
    {
        float a = 16 / 9f;
        if (Still(c.Window) is { } still) a = still.Width / (float)still.Height;
        else if (c.Thumb != 0 && !Native.IsIconic(c.Window.Handle) && Native.DwmQueryThumbnailSourceSize(c.Thumb, out var s) == 0 && s.cx > 8 && s.cy > 8) a = s.cx / (float)s.cy;
        return Math.Clamp(a, 0.55f, 2.4f);
    }

    /// <summary>The kept picture of a minimised window: Windows draws no live one.</summary>
    private static IconImage? Still(TrackedWindow w) => Native.IsIconic(w.Handle) ? App.Engine.GeniePreview(w.Handle, 440) : null;

    /// <summary>Rows of pictures, all as tall as fits: the more windows, the smaller.</summary>
    private void Arrange()
    {
        var m = OwnScreen ?? default;
        float s = OwnScale ?? 1, maxW = m.Width / s * 0.88f - 2 * Pad, maxH = m.Height / s * 0.82f - 2 * Pad;
        for (float tall = 168; ; tall *= 0.9f)
        {
            float Wide(Card c) => MathF.Max(130, tall * c.Aspect) + 2 * Edge;
            List<List<Card>> Break(float limit)
            {
                var all = new List<List<Card>> { new() };
                float x = 0;
                foreach (var c in _cards)
                {
                    float w = Wide(c);
                    if (x > 0 && x + w > limit) { all.Add(new()); x = 0; }
                    all[^1].Add(c);
                    x += w + Gap;
                }
                return all;
            }
            var rows = Break(maxW);
            // As many rows as it takes, about equally long: no window left alone in the last.
            for (float lo = maxW * 0.3f, hi = maxW; rows.Count > 1 && hi - lo > 4;)
            {
                float mid = (lo + hi) / 2;
                var tried = Break(mid);
                if (tried.Count > rows.Count) lo = mid;
                else { hi = mid; rows = tried; }
            }
            float high = tall + Head + Edge, total = rows.Count * (high + Gap) - Gap;
            if (total > maxH && tall > 54) continue;
            float width = rows.Max(r => r.Sum(Wide) + (r.Count - 1) * Gap);
            for (int i = 0; i < rows.Count; i++)
            {
                float rx = Pad + (width - (rows[i].Sum(Wide) + (rows[i].Count - 1) * Gap)) / 2;
                foreach (var c in rows[i])
                {
                    c.At = new RectF(rx, Pad + i * (high + Gap), Wide(c), high);
                    rx += c.At.W + Gap;
                }
            }
            _size = new Vector2(width + 2 * Pad, total + 2 * Pad);
            return;
        }
    }

    public void Step(int by)
    {
        if (_cards.Count == 0) return;
        _chosen = (_chosen + by + _cards.Count) % _cards.Count;
        Invalidate();
    }

    /// <summary>To the row above or below, onto the card nearest.</summary>
    public void StepRow(int by)
    {
        if (Chosen is null) return;
        var from = _cards[_chosen].At;
        var rows = _cards.Select(c => c.At.Y).Distinct().Order().ToList();
        if (rows.Count < 2) return;
        float y = rows[(rows.IndexOf(from.Y) + by + rows.Count) % rows.Count];
        _chosen = Enumerable.Range(0, _cards.Count).Where(i => _cards[i].At.Y == y).MinBy(i => MathF.Abs(_cards[i].At.CenterX - from.CenterX));
        Invalidate();
    }

    /// <summary>A window has gone: closed from here, or by itself.</summary>
    public void Drop(nint hwnd)
    {
        int i = _cards.FindIndex(c => c.Window.Handle == hwnd);
        if (i < 0) return;
        if (_cards[i].Thumb != 0) Native.DwmUnregisterThumbnail(_cards[i].Thumb);
        _cards.RemoveAt(i);
        if (_chosen > i || _chosen >= _cards.Count) _chosen = Math.Max(0, _chosen - 1);
        if (_cards.Count > 0) Arrange();
        Invalidate();
    }

    public IEnumerable<nint> Handles => _cards.Select(c => c.Window.Handle);

    private void Release()
    {
        foreach (var c in _cards) if (c.Thumb != 0) Native.DwmUnregisterThumbnail(c.Thumb);
        _cards.Clear();
    }

    public override void OnHidden()
    {
        base.OnHidden();
        Release();
    }

    private void Snap()
    {
        if (Chosen is null) return;
        var r = _cards[_chosen].At;
        _x.Snap(r.X); _y.Snap(r.Y); _w.Snap(r.W); _h.Snap(r.H);
    }

    public override bool Update(float dt)
    {
        if (Chosen is not null)
        {
            var r = _cards[_chosen].At;
            _x.Target = r.X; _y.Target = r.Y; _w.Target = r.W; _h.Target = r.H;
        }
        bool moving = _x.Step(dt) | _y.Step(dt) | _w.Step(dt) | _h.Step(dt);
        PlacePictures();
        return moving;
    }

    private RectF On(RectF r) => r.Offset(G.X, G.Y);
    private static RectF PictureArea(RectF card) => new(card.X + Edge, card.Y + Head, card.W - 2 * Edge, card.H - Head - Edge);

    /// <summary>Windows draws the live pictures itself, over the glass; they follow the panel's fade and zoom here.</summary>
    private void PlacePictures()
    {
        float s = Panel.Scale, z = Panel.Zoom.Value;
        var o = Panel.ZoomOrigin;
        byte opacity = (byte)(255 * Math.Clamp(Panel.Opacity.Value, 0, 1));
        foreach (var c in _cards)
        {
            if (c.Thumb == 0) continue;
            bool live = !Native.IsIconic(c.Window.Handle);
            var area = PictureArea(On(c.At));
            float k = MathF.Min(area.W / c.Aspect, area.H);
            var r = RectF.FromCenter(area.CenterX, area.CenterY, k * c.Aspect, k);
            float l = o.X + (r.X - o.X) * z, t = o.Y + (r.Y - o.Y) * z;
            var dest = new Native.RECT((int)(l * s), (int)(t * s), (int)((l + r.W * z) * s), (int)((t + r.H * z) * s));
            byte show = live ? opacity : (byte)0;
            if (c.Shown.Item1.Equals(dest) && c.Shown.Item2 == show) continue;
            var props = new Native.DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = Native.DWM_TNP_RECTDESTINATION | Native.DWM_TNP_VISIBLE | Native.DWM_TNP_OPACITY | Native.DWM_TNP_SOURCECLIENTAREAONLY,
                rcDestination = dest, opacity = show, fVisible = live ? 1 : 0, fSourceClientAreaOnly = 0,
            };
            if (Native.DwmUpdateThumbnailProperties(c.Thumb, ref props) == 0) c.Shown = (dest, show);
        }
    }

    public override void Draw(DrawContext dc)
    {
        if (Chosen is not null)
        {
            var sel = On(new RectF(_x, _y, _w, _h));
            Ui.Raised(dc, sel, 18, 1.25f, true);
            dc.FillRound(sel, 18, Ui.WithAlpha(Ui.Accent, 0.16f));
            dc.StrokeRound(sel.Inflate(-0.75f), 17.5f, Ui.WithAlpha(Ui.Accent, 0.9f), 1.6f);
        }
        int px = (int)(MathF.Ceiling(32 * Panel.Scale / 16f) * 16);
        for (int i = 0; i < _cards.Count; i++)
        {
            var c = _cards[i];
            var r = On(c.At);
            var w = c.Window;
            var icon = Pictures.Get(w.App.Id, px) ?? App.Icons.Get(w.App.IconSource, px);
            if (icon is not null) dc.Image(icon, new RectF(r.X + 11, r.Y + 8, 19, 19));
            bool close = i == _chosen && MouseInside && r.Contains(Mouse);
            dc.Text(string.IsNullOrWhiteSpace(w.Title) ? w.App.Name : w.Title, new RectF(r.X + 37, r.Y + 5, r.W - 46 - (close ? 24 : 0), 25), 12.5f,
                dc.InkColor(i == _chosen ? 0.98f : 0.8f), weight: i == _chosen ? FontWeight.SemiBold : FontWeight.Normal);
            var area = PictureArea(r);
            float k = MathF.Min(area.W / c.Aspect, area.H);
            var pic = RectF.FromCenter(area.CenterX, area.CenterY, k * c.Aspect, k);
            if (Still(w) is { } still) dc.ImageRound(still, pic, 6, 0.8f);
            else
            {
                // Under the live picture, and in its place where Windows can't draw one.
                dc.FillRound(pic, 6, dc.InkColor(0.08f));
                if (icon is not null) dc.Image(icon, RectF.FromCenter(pic.CenterX, pic.CenterY, 40, 40), 0.7f);
            }
            if (!close) continue;
            var x = CloseRect(r);
            Ui.Disc(dc, x, Glyphs.Close, 0, 9, x.Contains(Mouse));
        }
    }

    private static RectF CloseRect(RectF card) => new(card.Right - 31, card.Y + 6, 23, 23);

    private int Hit(Vector2 p) => _cards.FindIndex(c => On(c.At).Contains(p));

    public override void OnMouseMove(Vector2 p)
    {
        // It opens under a resting pointer: that is no choice.
        if (!_moved && (!MouseInside || Vector2.Distance(p, Mouse) < 6))
        {
            if (!MouseInside) { Mouse = p; MouseInside = true; }
            return;
        }
        _moved = true;
        base.OnMouseMove(p);
        int i = Hit(p);
        if (i >= 0) _chosen = i;
    }

    public override void OnMouseUp(Vector2 p, MouseButton button)
    {
        int i = Hit(p);
        if (i < 0) return;
        _chosen = i;
        if (button == MouseButton.Middle || button == MouseButton.Left && CloseRect(On(_cards[i].At)).Contains(p)) App.Post(App.CloseChosen);
        else if (button == MouseButton.Left) App.Post(() => App.EndSwitch(true));
    }
}
