using System.Runtime.InteropServices;
using System.Numerics;
using Vortice.DirectWrite;
using Vortice.Mathematics;

namespace Glar;

/// <summary>
/// The dock: a strip of clear glass at the bottom of the screen with the launcher
/// button, pinned and running apps, and the tray (background apps, network,
/// volume, battery, clock). The hovered icon lifts a little inside the glass, pinned apps can
/// be dragged to reorder (or dragged off to unpin), and everything slides in
/// and out when apps start and quit.
/// </summary>
internal sealed class DockView : PanelView, IDropHandler
{
    private enum Kind { Launcher, App, Separator, Chevron, Network, Volume, Battery, Clock, Trash, Phone, Lang, Desktop }

    private sealed class Item
    {
        public required Kind Kind;
        public required string Key;
        public AppEntry? App;
        public bool Pinned;
        public bool Removing;
        public Smooth Appear = new(0, 11);
        public Spring Mag = new(1, 520, 34);
        public Spring Bounce = new(0, 260, 11);
        // The genie: the icon tips open like a folder while a window pours in (or out).
        public Spring Lid = new(0, 420, 20);
        public Smooth Shift = new(0, 16);
        public Smooth HoverGlow = new(0, 16);
        public Smooth DropGlow = new(0, 14);
        public Smooth Away = new(0, 9); // 1: every window of it is minimised
        public long HopAt, FlashSince;
        // Launch feedback: keeps bouncing until the app's window shows up.
        public long LaunchUntil;
        public int LaunchBaseline;
        public nint LaunchForeground;
        // layout along the dock (across the screen, or down it for a dock at the side), recomputed every frame
        public float X, W;
        public float CenterX => X + W / 2 + Shift.Value;
    }

    /// <summary>How much icons under the mouse grow. The glass is tall enough that they stay inside it.</summary>
    private static float MaxMag => 1f + (float)Math.Clamp(App.Settings.MagnifyPercent, 0, 36) / 100f;
    /// <summary>Icons are loaded at the largest size they can be shown at, so magnified ones stay sharp.</summary>
    private const float HoverScale = 1.36f;

    private readonly List<Item> _items = new();
    private (int, int, int, bool, bool, int, bool) _stamp = (-1, -1, -1, false, false, -1, false);
    private Vector2 _mouse = new(-1000, -1000);
    private Item? _hover, _pressed, _drag;
    private MouseButton _pressButton;
    private Vector2 _pressPos;
    private float _dragGrab;
    private float _tipTimer;
    private Item? _tipItem;
    private int _clockMinute = -1;
    private float _pulse;
    private int _mediaPx = -1;

    // Drag and drop from other apps
    private DropPayload? _drop;
    private Item? _dropItem;
    private long _dropSince;
    private bool _dropSprung;
    private Smooth _insertGlow = new(0, 14);
    private float _insertX;

    public override bool Frosted => false;

    /// <summary>The app under the mouse, if any (for hover previews).</summary>
    public AppEntry? HoveredApp => _hover is { Kind: Kind.App, Removing: false } h ? h.App : null;

    // ------------------------------------------------------------------ metrics (DIP)

    /// <summary>The icon size asked for; <see cref="S"/> is smaller when the dock wouldn't fit its screen otherwise.</summary>
    private static float FullS => (float)App.Settings.IconSizeDip;
    private float _fit = 1;
    private float S => FullS * _fit;
    private float Pad => MathF.Round(S * 0.22f);
    private float GlassH => S + 2 * Pad;
    private float Gap => MathF.Round(S * 0.17f);

    // The dock can sit at any edge of the screen. Positions are kept along it (X, W); these turn
    // them into places in the window.
    private static Edge Side => App.Edge;
    private static bool Tall => Side is Edge.Left or Edge.Right;
    /// <summary>Which way is away from the edge of the screen, on the axis across the dock.</summary>
    private static float Out => Side is Edge.Bottom or Edge.Right ? -1 : 1;
    private static float Along(Vector2 p) => Tall ? p.Y : p.X;
    /// <summary>A point on the dock's centre line, or lifted off it (away from the edge).</summary>
    private Vector2 At(float along, float lift = 0) => Tall
        ? new(Panel.Glass.CenterX + Out * lift, along) : new(along, Panel.Glass.CenterY + Out * lift);
    /// <summary>A rectangle on the centre line: a length along the dock, a thickness across it.</summary>
    private RectF Band(float from, float length, float across, float lift = 0)
    {
        var c = At(from + length / 2, lift);
        return Tall ? RectF.FromCenter(c.X, c.Y, across, length) : RectF.FromCenter(c.X, c.Y, length, across);
    }
    private RectF Band(Item it, float across) => Band(it.X + it.Shift.Value, it.W, across);
    /// <summary>How far a point is beyond the glass, toward the middle of the screen.</summary>
    private float Beyond(Vector2 p)
    {
        var g = Panel.Glass;
        return Side switch { Edge.Top => p.Y - g.Bottom, Edge.Left => p.X - g.Right, Edge.Right => g.X - p.X, _ => g.Y - p.Y };
    }

    /// <summary>Space after item i: the status symbols sit close together in their pane.</summary>
    private float GapAfter(int i)
    {
        if (i >= _items.Count - 1) return 0;
        var it = _items[i];
        var next = _items[i + 1];
        float g = IsStatus(it) && IsStatus(next) ? MathF.Round(S * 0.02f)
            : InStatusPane(it) && InStatusPane(next) ? MathF.Round(S * 0.09f) : Gap;
        return g * it.Appear.Value;
    }
    private float HPad => Pad + 3;
    private static float BottomMargin => (float)App.Settings.BottomMarginDip;
    /// <summary>Space above the glass for magnified and bouncing icons.</summary>
    public static float TopRoom => FullS * 0.9f;
    /// <summary>How deep the dock's window is, from the edge of the screen.</summary>
    public static float WindowDepth => FullS + 2 * MathF.Round(FullS * 0.22f) + BottomMargin + TopRoom;

    /// <summary>The side of the glass that faces the screen, in screen pixels (popups open beside it).</summary>
    public int FaceScreen
    {
        get
        {
            var g = Panel.Glass;
            var b = Panel.Bounds;
            float s = Panel.Scale;
            return Side switch
            {
                Edge.Top => b.Top + (int)(g.Bottom * s),
                Edge.Left => b.Left + (int)(g.Right * s),
                Edge.Right => b.Left + (int)(g.X * s),
                _ => b.Top + (int)(g.Y * s),
            };
        }
    }

    private float BaseWidth(Item it) => it.Kind switch
    {
        Kind.Launcher or Kind.App => S,
        Kind.Separator => 1,
        Kind.Chevron or Kind.Network or Kind.Volume or Kind.Battery => MathF.Round(S * 0.58f),
        Kind.Lang when Tall => MathF.Round(S * 0.5f),
        Kind.Lang => MathF.Round(MathF.Max(S * 0.58f, Ui.Measure("ENG", 11.5f, FontWeight.SemiBold) + 10)),
        Kind.Desktop => MathF.Round(S * 0.2f),
        Kind.Trash or Kind.Phone => MathF.Round(S * 0.58f),
        Kind.Clock when Tall => 40,
        Kind.Clock => MathF.Max(Ui.Measure(Steady(TimeText), 14, FontWeight.SemiBold), Ui.Measure(DateText, 11.5f)) + 12,
        _ => S,
    };

    /// <summary>Height of the small glass tiles in the tray corner.</summary>
    private float TileH => MathF.Round(S * 0.8f);
    private static bool IsStatus(Item it) => it.Kind is Kind.Network or Kind.Volume or Kind.Battery;

    private static bool Magnifies(Item it) => it.Kind is Kind.App or Kind.Launcher;
    private static bool InStatusPane(Item it) => it.Kind is Kind.Chevron or Kind.Lang or Kind.Network or Kind.Volume or Kind.Battery;

    private static string TimeText
    {
        get
        {
            string t = DateTime.Now.ToString(App.Settings.ClockSeconds ? "T" : "t", L.Culture);
            return Tall ? t.Replace("AM", "").Replace("PM", "").Trim() : t; // no room for it at the side
        }
    }
    private static string DateText => DateTime.Now.ToString(Tall ? "d MMM" : "ddd d MMM", L.Culture);
    /// <summary>The widest it gets: with seconds, the clock would twitch as its digits change.</summary>
    private static string Steady(string time) => new(time.Select(c => char.IsDigit(c) ? '0' : c).ToArray());

    // ------------------------------------------------------------------ item list

    private void Rebuild()
    {
        var wanted = new List<(Kind Kind, string Key, AppEntry? App, bool Pinned)> { (Kind.Launcher, "launcher", null, false) };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (App.Catalog.Loaded)
        {
            foreach (var id in App.Settings.Pinned)
            {
                var app = App.Catalog.FindById(id);
                if (app is null || !seen.Add(app.Id)) continue;
                wanted.Add((Kind.App, "app:" + app.Id, app, true));
            }
        }
        foreach (var w in App.Windows.Windows.OrderBy(w => w.Order))
        {
            if (!seen.Add(w.App.Id)) continue;
            wanted.Add((Kind.App, "app:" + w.App.Id, w.App, false));
        }
        // Not on the dock otherwise, it still turns up while files are dragged there.
        if (App.Settings.RecycleBinOnDock || _drop is { Paths.Count: > 0 })
        {
            wanted.Add((Kind.Trash, "trash", null, false));
        }
        // Only there while files are dragged over the dock: somewhere to drop them for the phone.
        if (_drop is { Paths.Count: > 0 }) wanted.Add((Kind.Phone, "phone", null, false));
        wanted.Add((Kind.Chevron, "chevron", null, false));
        if (App.Status.LayoutCount > 1) wanted.Add((Kind.Lang, "lang", null, false));
        wanted.Add((Kind.Network, "net", null, false));
        wanted.Add((Kind.Volume, "vol", null, false));
        if (App.Status.HasBattery) wanted.Add((Kind.Battery, "bat", null, false));
        wanted.Add((Kind.Clock, "clock", null, false));
        wanted.Add((Kind.Desktop, "desktop", null, false));

        var old = _items.ToList();
        var result = new List<Item>();
        bool first = old.Count == 0;
        foreach (var (kind, key, app, pinned) in wanted)
        {
            var it = old.FirstOrDefault(o => o.Key == key);
            if (it is null)
            {
                it = new Item { Kind = kind, Key = key, App = app, Pinned = pinned };
                if (first) it.Appear.Snap(1);
            }
            it.App = app ?? it.App;
            it.Pinned = pinned;
            it.Removing = false;
            it.Appear.Target = 1;
            result.Add(it);
        }
        // Items that left fade out where they were.
        for (int i = 0; i < old.Count; i++)
        {
            var it = old[i];
            if (result.Contains(it)) continue;
            it.Removing = true;
            it.Appear.Target = 0;
            int sep = result.FindIndex(x => x.Key == "chevron" || x.Key == "trash" && it.Kind != Kind.Phone);
            int at = Math.Min(i, sep < 0 ? result.Count : sep);
            result.Insert(Math.Max(1, at), it);
        }
        _items.Clear();
        _items.AddRange(result);
        Invalidate();
    }

    // ------------------------------------------------------------------ animation & layout

    public override bool Update(float dt)
    {
        var stamp = (App.Windows.Version, App.Catalog.Version, App.PinsVersion, App.Status.HasBattery, App.Catalog.Loaded, (int)App.Settings.IconSizeDip * 4 + (App.Settings.RecycleBinOnDock ? 2 : 0) + (_drop is { Paths.Count: > 0 } ? 1 : 0), App.Status.LayoutCount > 1);
        if (stamp != _stamp)
        {
            _stamp = stamp;
            Rebuild();
        }
        int minute = App.Settings.ClockSeconds ? DateTime.Now.Minute * 60 + DateTime.Now.Second : DateTime.Now.Minute;
        if (minute != _clockMinute)
        {
            _clockMinute = minute;
            Invalidate();
        }

        bool moving = false;
        float winW = Math.Max(1, Tall ? Panel.Bounds.Height : Panel.Bounds.Width) / Panel.Scale;

        // Where each item would be without magnification: the mouse's pull is measured against this.
        float baseTotal = 0;
        for (int i = 0; i < _items.Count; i++) baseTotal += BaseWidth(_items[i]) * _items[i].Appear.Value + GapAfter(i);
        baseTotal += 2 * HPad;
        // More apps than fit between the ends of the screen: smaller icons, so none falls off.
        float fit = Math.Clamp((winW - 40) / (baseTotal / _fit), 0.5f, 1);
        if (MathF.Abs(fit - _fit) > 0.012f || fit == 1 && _fit != 1) { _fit = fit; moving = true; Invalidate(); }
        float bx = (winW - baseTotal) / 2 + DropShift(winW, baseTotal) + HPad;
        var gl = Panel.Glass;
        bool near = _hover is not null && _drag is null && Beyond(_mouse) <= 4;

        for (int idx = 0; idx < _items.Count; idx++)
        {
            var it = _items[idx];
            float bw = BaseWidth(it) * it.Appear.Value;
            float center = bx + bw / 2;
            bx += bw + GapAfter(idx);
            float target = 1;
            if (near && Magnifies(it))
            {
                float d = (Along(_mouse) - center) / (S * 1.5f);
                target = 1 + (MaxMag - 1) * MathF.Exp(-d * d);
            }
            it.Mag.Target = target;
            moving |= it.Mag.Step(dt);
            moving |= it.Appear.Step(dt);
            moving |= it.Bounce.Step(dt);
            moving |= it.Lid.Step(dt);
            moving |= it.Shift.Step(dt);
            it.HoverGlow.Target = it == _hover && _drag is null && _drop is null && !Magnifies(it) ? 1 : 0;
            moving |= it.HoverGlow.Step(dt);
            it.DropGlow.Target = it == _dropItem && _drop is not null
                && ((it.App is not null && CanAccept(it.App, _drop)) || (it.Kind is Kind.Trash or Kind.Phone && _drop.Paths.Count > 0)) ? 1 : 0;
            moving |= it.DropGlow.Step(dt);
            moving |= StepAttention(it, dt);
            if (it.LaunchUntil != 0)
            {
                long now = Environment.TickCount64;
                // Done once the app shows a window, or as soon as any new window comes to the front.
                bool newFront = App.Windows.Foreground != it.LaunchForeground && now > it.LaunchUntil - 5600;
                if (now > it.LaunchUntil || it.App is null || newFront || App.Windows.WindowsOf(it.App).Count() > it.LaunchBaseline)
                {
                    it.LaunchUntil = 0;
                }
                else if (MathF.Abs(it.Bounce.Value) < 0.6f && MathF.Abs(it.Bounce.Velocity) < 25)
                {
                    it.Bounce.Velocity = -300; // hop again while the app is starting
                }
                moving = true;
            }
        }
        int removed = _items.RemoveAll(i => i.Removing && i.Appear.Value < 0.01f);
        moving |= removed > 0;

        if (App.Windows.Windows.Any(w => w.Flashing))
        {
            _pulse += dt;
            moving = true;
        }

        _insertGlow.Target = _drop is not null && _dropItem is null && IsPinnable(_drop) ? 1 : 0;
        moving |= _insertGlow.Step(dt);

        Layout(winW);
        UpdateTooltip(dt);
        moving |= StepAppVolume();
        moving |= UpdateLivingGlass(dt);
        if (Pictures.Turned(ref _pictureTick)) Invalidate();
        // The now-playing bar grows a pixel at a time: redraw only when it does.
        if (App.Status.Media is { Playing: true } m && m.Progress >= 0)
        {
            int px = (int)(m.Progress * S * 0.62f * Panel.Scale);
            if (px != _mediaPx) { _mediaPx = px; Invalidate(); }
        }
        return moving || _drag is not null || _drop is not null;
    }

    private int _pictureTick;

    /// <summary>
    /// An app that wants attention hops now and then until it is looked at; one whose windows
    /// are all minimised steps back a little.
    /// </summary>
    private static bool StepAttention(Item it, float dt)
    {
        if (it.App is null) return false;
        bool flashing = false, any = false, all = true;
        foreach (var w in App.Windows.WindowsOf(it.App))
        {
            any = true;
            flashing |= w.Flashing;
            all &= w.Minimized;
        }
        it.Away.Target = App.Settings.DimMinimized && any && all ? 1 : 0;
        bool moving = it.Away.Step(dt);
        if (!flashing || !App.Settings.AttentionBounce) { it.FlashSince = 0; return moving; }
        long now = Environment.TickCount64;
        if (it.FlashSince == 0) { it.FlashSince = now; it.HopAt = now; }
        // Three hops, a rest, and again; it gives up after half a minute (the mark stays lit).
        if (now >= it.HopAt && now - it.FlashSince < 30_000)
        {
            it.Bounce.Velocity = -340;
            it.HopAt = now + ((now - it.FlashSince) % 4000 < 1500 ? 520 : 2400);
        }
        return true;
    }

    /// <summary>Feeds the shader: the lens under the mouse, the click ripple and each icon's colour.</summary>
    private bool UpdateLivingGlass(float dt)
    {
        var fx = Fx;
        fx.Glows.Clear();
        AlbumGlow(fx, dt);
        if (!App.Settings.LivingGlass)
        {
            fx.CursorAmount = 0;
            fx.RippleAge = -1;
            return false;
        }
        bool moving = fx.Step(dt);

        var gl = Panel.Glass;
        bool inside = gl.Contains(_mouse) && _drag is null && _drop is null;
        if (inside) fx.Cursor = _mouse;
        float want = inside ? 1 : 0;
        fx.CursorAmount += (want - fx.CursorAmount) * Math.Min(1, dt * 9);
        if (MathF.Abs(want - fx.CursorAmount) > 0.004f) moving = true;
        else fx.CursorAmount = want;
        fx.CursorRadius = S * 0.85f;

        int px = LoadPx;
        foreach (var it in _items)
        {
            if (fx.Glows.Count >= GlassFx.MaxGlows) break;
            if (it.Kind != Kind.App || it.App is null || it.Appear.Value < 0.05f) continue;
            var icon = Pictures.Get(it.App.Id, px) ?? App.Icons.Get(it.App.IconSource, px);
            if (icon is null) continue;
            bool running = App.Windows.WindowsOf(it.App).Any();
            float strength = (0.38f + (running ? 0.22f : 0) + 0.4f * (it == _hover ? 1 : 0)) * it.Appear.Value;
            // A little below the icon, so the colour pools in the glass beneath it.
            var c = At(it.CenterX, -it.Bounce.Value - S * 0.30f);
            fx.Glows.Add((c, S * 0.95f * it.Mag.Value, strength, icon.Glow));
        }
        return moving;
    }

    private Smooth _album = new(0, 3);
    private Vector3[] _albumColors = [];
    private long _nextBeat;

    /// <summary>The cover's colours along the glass, swelling with the music.</summary>
    private void AlbumGlow(GlassFx fx, float dt)
    {
        var m = App.Settings.AlbumColors ? App.Status.Media : null;
        if (m is { Colors.Length: 3 }) _albumColors = m.Colors;
        _album.Target = m is { Colors.Length: 3 } ? m.Playing ? 1 : 0.45f : 0;
        if (_album.Step(dt)) Invalidate();
        if (_album.Value < 0.01f || _albumColors.Length < 3) return;
        bool playing = m is { Playing: true };
        var g = Panel.Glass;
        float from = Tall ? g.Y : g.X, length = Tall ? g.H : g.W;
        for (int i = 0; i < 5; i++)
        {
            // Low notes at the ends, high ones in the middle.
            float beat = playing ? Spectrum.Band(Math.Abs(i - 2) switch { 2 => 0, 1 => 2, _ => 5 }) : 0;
            var at = At(from + length * (0.08f + 0.21f * i), -GlassH * (0.25f - 0.3f * beat));
            fx.Glows.Add((at, MathF.Max(length * 0.13f, GlassH * 0.8f) * (0.85f + 0.4f * beat), (0.9f + 1.2f * beat) * _album.Value, _albumColors[i % 3]));
        }
        long t = Environment.TickCount64;
        if (playing && t >= _nextBeat) { _nextBeat = t + 33; Invalidate(); }
    }

    /// <summary>
    /// What turns up only for a drag makes the dock longer on the right: the icons stay where
    /// they are, or the one aimed at would slide away from under the pointer.
    /// </summary>
    private float DropShift(float winW, float total)
    {
        float extra = 0;
        for (int i = 0; i < _items.Count; i++)
            if (_items[i].Kind == Kind.Phone || (_items[i].Kind == Kind.Trash && !App.Settings.RecycleBinOnDock))
                extra += BaseWidth(_items[i]) * _items[i].Appear.Value + GapAfter(i);
        return Math.Clamp(extra / 2, 0, Math.Max(0, (winW - total) / 2 - 6));
    }

    private void Layout(float winW)
    {
        float total = 2 * HPad;
        float visible = 0;
        foreach (var it in _items)
        {
            it.W = BaseWidth(it) * (Magnifies(it) ? it.Mag.Value : 1) * it.Appear.Value;
            total += it.W;
            visible += it.Appear.Value;
        }
        for (int i = 0; i < _items.Count; i++) total += GapAfter(i);

        float left = (winW - total) / 2 + DropShift(winW, total);
        float x = left + HPad;
        for (int i = 0; i < _items.Count; i++)
        {
            _items[i].X = x;
            x += _items[i].W + GapAfter(i);
        }
        float near = BottomMargin, far = WindowDepth - BottomMargin - GlassH;
        var glass = Side switch
        {
            Edge.Top => new RectF(MathF.Round(left), near, MathF.Round(total), GlassH),
            Edge.Left => new RectF(near, MathF.Round(left), GlassH, MathF.Round(total)),
            Edge.Right => new RectF(far, MathF.Round(left), GlassH, MathF.Round(total)),
            _ => new RectF(MathF.Round(left), far, MathF.Round(total), GlassH),
        };
        Panel.SetGlass(glass, MathF.Round(GlassH * 0.27f)); // a squarer, more architectural shape than a pill
    }

    // ------------------------------------------------------------------ drawing

    public override void Draw(DrawContext dc)
    {
        // The cover's colours light the glass up; under white ink it is dimmed by as much.
        if (_album.Value > 0.01f && _albumColors.Length == 3)
            Ui.Stain(dc, Panel.Glass, Panel.Radius, _albumColors, 0.40f * _album.Value * (1 - dc.Ink), 0.5f);
        DrawStatusTray(dc);
        foreach (var it in _items)
        {
            if (it.Appear.Value < 0.02f || it == _drag) continue;
            float a = Math.Clamp(it.Appear.Value * 1.4f - 0.4f, 0, 1);
            float cx = it.CenterX;
            switch (it.Kind)
            {
                case Kind.Launcher:
                    DrawLauncher(dc, cx, it, a);
                    break;
                case Kind.App:
                    DrawApp(dc, it, cx, a, 1f);
                    break;
                case Kind.Chevron:
                    DrawTrayGlyph(dc, it, Glyphs.ChevronUp, 13, a);
                    break;
                case Kind.Network:
                    DrawTrayGlyph(dc, it, App.Status.NetworkGlyph, 16, a, App.Status.Network == SystemStatus.NetKind.None || !App.Status.Internet ? 0.5f : 1f);
                    break;
                case Kind.Volume:
                    DrawTrayGlyph(dc, it, App.Status.VolumeGlyph, 16, a);
                    break;
                case Kind.Battery:
                    DrawTrayGlyph(dc, it, Glyphs.Battery(App.Status.BatteryPercent, App.Status.Charging), 16, a);
                    break;
                case Kind.Trash:
                    DrawTrash(dc, it, a);
                    break;
                case Kind.Phone:
                    DrawPhone(dc, it, a);
                    break;
                case Kind.Separator:
                {
                    float x = MathF.Round(it.X + it.Shift.Value) + 0.5f;
                    dc.Line(At(x, -TileH * 0.38f), At(x, TileH * 0.38f), dc.InkColor(0.20f * a), 1f);
                    break;
                }
                case Kind.Lang:
                    DrawTrayText(dc, it, SystemStatus.LayoutCode(App.Status.CurrentLayout), a);
                    break;
                case Kind.Desktop:
                {
                    // A sliver at the very end: a hairline, lit on hover. Click to show the desktop.
                    float x = it.X + it.Shift.Value, h = it.HoverGlow.Value;
                    if (h > 0.01f) Ui.Raised(dc, Band(x + 2, it.W - 4, GlassH - Pad * 0.9f), 6, h, false, it == _pressed);
                    dc.Line(At(x + 1, -TileH * 0.32f), At(x + 1, TileH * 0.32f), dc.InkColor(0.22f * a), 1f);
                    break;
                }
                case Kind.Clock:
                {
                    var r = Band(it, GlassH);
                    DrawHover(dc, it, r);
                    var top = new RectF(r.X, r.CenterY - 18, r.W, 20);
                    var bottom = new RectF(r.X, r.CenterY + 1, r.W, 16);
                    float size = Tall ? MathF.Min(14, 14 * (GlassH - 8) / Math.Max(1, Ui.Measure(Steady(TimeText), 14, FontWeight.SemiBold))) : 14;
                    TextS(dc, TimeText, top, MathF.Floor(size * 2) / 2, a, FontWeight.SemiBold);
                    TextS(dc, DateText, bottom, 11.5f, a * 0.62f, FontWeight.Normal);
                    break;
                }
            }
        }
        if (_insertGlow.Value > 0.01f)
        {
            // Where a dropped app will be pinned: a glowing slot between the icons.
            float h = S * 0.78f;
            var slot = Band(_insertX - 2, 4, h * (0.6f + 0.4f * _insertGlow.Value));
            PillS(dc, slot, Ui.WithAlpha(Ui.Accent, 0.95f * _insertGlow.Value));
        }
        if (_drag is not null)
        {
            DrawApp(dc, _drag, Along(_mouse) - _dragGrab, Beyond(_mouse) > 60 ? 0.45f : 1f, 1.12f);
        }
    }

    private void DrawHover(DrawContext dc, Item it, RectF r)
    {
        float h = it.HoverGlow.Value;
        if (h > 0.01f) Ui.Raised(dc, Tall ? r.Inflate(-Pad * 0.45f, 2) : r.Inflate(0, -Pad * 0.45f), 12, h, false, it == _pressed);
    }

    /// <summary>
    /// Offsets for a soft halo: a ring at 1 px and a fainter one at 2 px. Drawn in the
    /// opposite colour to the ink, it keeps icons and text readable even where the
    /// wallpaper behind the clear glass has the same colour as they do.
    /// </summary>
    private static readonly (Vector2 Offset, float Weight)[] Halo = BuildHalo();

    private static (Vector2, float)[] BuildHalo()
    {
        var list = new List<(Vector2, float)>();
        for (int i = 0; i < 8; i++)
        {
            float a = i * MathF.PI / 4;
            list.Add((new Vector2(MathF.Cos(a), MathF.Sin(a)) * 1.0f, 1.0f));
            list.Add((new Vector2(MathF.Cos(a + MathF.PI / 8), MathF.Sin(a + MathF.PI / 8)) * 2.0f, 0.45f));
        }
        list.Add((new Vector2(0, 1.5f), 1.0f)); // a little more below, like a drop shadow
        return list.ToArray();
    }

    private static Color4 HaloColor(DrawContext dc, float alpha) =>
        dc.Ink > 0.5f ? new Color4(1, 1, 1, 0.20f * alpha) : new Color4(0, 0, 0, 0.20f * alpha);

    /// <summary>Text with a soft contrasting halo.</summary>
    private static void TextS(DrawContext dc, string text, RectF r, float size, float alpha, FontWeight weight)
    {
        var halo = HaloColor(dc, alpha);
        foreach (var (o, w) in Halo) dc.Text(text, r.Offset(o.X, o.Y), size, Ui.WithAlpha(halo, halo.A * w), HAlign.Center, weight);
        dc.Text(text, r, size, dc.InkColor(alpha), HAlign.Center, weight);
    }

    /// <summary>An icon-font symbol with a soft contrasting halo.</summary>
    private static void GlyphS(DrawContext dc, string glyph, RectF r, float size, float alpha)
    {
        var halo = HaloColor(dc, alpha);
        foreach (var (o, w) in Halo) dc.Glyph(glyph, r.Offset(o.X, o.Y), size, Ui.WithAlpha(halo, halo.A * w));
        dc.Glyph(glyph, r, size, dc.InkColor(alpha));
    }

    /// <summary>A small dot with a contrasting rim.</summary>
    private static void DotS(DrawContext dc, Vector2 c, float radius, Color4 color)
    {
        var halo = HaloColor(dc, color.A);
        dc.FillCircle(c, radius + 1.6f, Ui.WithAlpha(halo, halo.A * 1.6f));
        dc.FillCircle(c, radius, color);
    }

    private static void PillS(DrawContext dc, RectF r, Color4 color)
    {
        var halo = HaloColor(dc, color.A);
        float rad = MathF.Min(r.W, r.H) / 2;
        dc.FillRound(r.Inflate(1.6f), rad + 1.6f, Ui.WithAlpha(halo, halo.A * 1.6f));
        dc.FillRound(r, rad, color);
    }

    /// <summary>
    /// The status icons (more, network, volume, battery) share one raised pane of glass, so
    /// they read as a single control group instead of loose symbols.
    /// </summary>
    private void DrawStatusTray(DrawContext dc)
    {
        float x0 = float.MaxValue, x1 = float.MinValue, a = 0;
        foreach (var it in _items)
        {
            if (!InStatusPane(it) || it.Appear.Value < 0.02f) continue;
            x0 = MathF.Min(x0, it.X + it.Shift.Value);
            x1 = MathF.Max(x1, it.X + it.Shift.Value + it.W);
            a = MathF.Max(a, it.Appear.Value);
        }
        if (x0 >= x1) return;
        float h = TileH - 2;
        var r = Band(x0 - 5, x1 - x0 + 10, h);
        Ui.Raised(dc, r, h / 2, 0.85f * Math.Clamp(a, 0, 1));

        // Network, sound and battery: one pill that lifts as a whole on hover.
        var (gx0, gx1) = StatusGroup();
        if (gx1 > gx0)
        {
            float glow = 0;
            bool pressed = false;
            foreach (var it in _items)
                if (IsStatus(it)) { glow = MathF.Max(glow, it.HoverGlow.Value); pressed |= it == _pressed; }
            if (glow > 0.01f)
            {
                var pill = Band(gx0 + 1, gx1 - gx0 - 2, h - 8);
                Ui.Raised(dc, pill, (h - 8) / 2, glow * (pressed ? 1.4f : 1.1f));
            }
        }
    }

    /// <summary>Left and right edge of the network · sound · battery group.</summary>
    private (float X0, float X1) StatusGroup()
    {
        float x0 = float.MaxValue, x1 = float.MinValue;
        foreach (var it in _items)
        {
            if (!IsStatus(it) || it.Appear.Value < 0.02f) continue;
            x0 = MathF.Min(x0, it.X + it.Shift.Value);
            x1 = MathF.Max(x1, it.X + it.Shift.Value + it.W);
        }
        return x0 < x1 ? (x0, x1) : (0, 0);
    }

    private void DrawTrayGlyph(DrawContext dc, Item it, string glyph, float size, float alpha, float dim = 1f)
    {
        var r = Band(it, TileH);
        // The grouped symbols light up together (see DrawStatusTray).
        float h = IsStatus(it) ? 0 : it.HoverGlow.Value;
        // Inside the status pane: a round lift under the hovered symbol.
        float d = MathF.Min(it.W + 2, TileH - 8);
        if (h > 0.01f) Ui.Raised(dc, RectF.FromCenter(r.CenterX, r.CenterY, d, d), d / 2, h * (it == _pressed ? 1.4f : 1.1f));
        GlyphS(dc, glyph, r, size, alpha * dim * (it == _pressed ? 0.7f : 1f));
    }

    private void DrawTrayText(DrawContext dc, Item it, string text, float alpha)
    {
        var r = Band(it, TileH);
        float h = it.HoverGlow.Value;
        var pill = Band(it.X + it.Shift.Value + 2, it.W - 4, TileH - 8);
        if (h > 0.01f) Ui.Raised(dc, pill, MathF.Min(pill.W, pill.H) / 2, h * (it == _pressed ? 1.4f : 1.1f));
        TextS(dc, text, r, 11.5f, alpha * (it == _pressed ? 0.7f : 0.95f), FontWeight.SemiBold);
    }

    private void DrawTrash(DrawContext dc, Item it, float alpha)
    {
        // A quiet symbol in the glass, like the status icons: somewhere to drop files, not an app.
        var r = Band(it.X + it.Shift.Value, it.W, TileH, -it.Bounce.Value);
        float d = MathF.Min(it.W + 2, TileH - 8);
        var disc = RectF.FromCenter(r.CenterX, r.CenterY, d, d);
        if (it.DropGlow.Value > 0.01f)
        {
            float k = it.DropGlow.Value;
            dc.FillRound(disc, d / 2, new Color4(0.95f, 0.35f, 0.3f, 0.30f * k * alpha));
            dc.StrokeRound(disc, d / 2, new Color4(0.95f, 0.35f, 0.3f, 0.85f * k * alpha), 1.5f);
        }
        float h = it.HoverGlow.Value;
        if (h > 0.01f) Ui.Raised(dc, disc, d / 2, h * (it == _pressed ? 1.4f : 1.1f));
        bool full = App.Status.BinItems > 0;
        float a = alpha * (it == _pressed ? 0.7f : h > 0.5f || it.DropGlow.Value > 0.01f ? 1f : 0.62f);
        GlyphS(dc, "\uE74D", r, 15, a);
        // Something in it: a small dot under the symbol, like a running app's.
        if (full) dc.FillCircle(new System.Numerics.Vector2(r.CenterX, r.CenterY + 12), 1.6f, dc.InkColor(0.55f * alpha));
    }

    private void DrawPhone(DrawContext dc, Item it, float alpha)
    {
        var r = Band(it, TileH);
        float d = MathF.Min(it.W + 2, TileH - 8), k = it.DropGlow.Value;
        var disc = RectF.FromCenter(r.CenterX, r.CenterY, d, d);
        if (k > 0.01f)
        {
            dc.FillRound(disc, d / 2, Ui.WithAlpha(Ui.Accent, 0.30f * k * alpha));
            dc.StrokeRound(disc, d / 2, Ui.WithAlpha(Ui.Accent, 0.85f * k * alpha), 1.5f);
        }
        GlyphS(dc, PhoneView.PhoneGlyph, r, 16, alpha * (0.75f + 0.25f * k));
    }

    private void DrawLauncher(DrawContext dc, float cx, Item it, float alpha)
    {
        float size = S * it.Mag.Value;
        var mid = At(cx, -it.Bounce.Value);
        var r = RectF.FromCenter(mid.X, mid.Y, size, size);
        if (Pictures.Get(Pictures.Launcher, LoadPx) is { } own)
        {
            dc.Image(own, r, alpha * (it == _pressed ? 0.72f : 1f));
            return;
        }
        // An app icon of its own: a lit accent tile with a gloss, and a 3×3 grid of
        // small white squares, so it sits among the app icons as their equal.
        var tile = r.Inflate(-size * 0.05f);
        float rad = size * 0.25f;
        dc.Glow(tile, rad, new Color4(0, 0, 0, 0.30f * alpha), size * 0.10f, 5, size * 0.05f);
        Ui.AccentSurface(dc, tile, rad, alpha, it.HoverGlow.Value > 0.5f, it == _pressed, glow: false);
        float step = size * 0.17f, sq = size * 0.105f;
        var ink = new Color4(1, 1, 1, (it == _pressed ? 0.75f : 0.97f) * alpha);
        for (int i = -1; i <= 1; i++)
        for (int j = -1; j <= 1; j++)
        {
            var c = RectF.FromCenter(r.CenterX + i * step, r.CenterY + j * step, sq, sq);
            dc.FillRound(c.Offset(0, size * 0.012f), sq * 0.32f, new Color4(0, 0, 0, 0.18f * alpha));
            dc.FillRound(c, sq * 0.32f, ink);
        }
    }

    /// <summary>The size icons are loaded at, in pixels.</summary>
    private int LoadPx => (int)(MathF.Ceiling(FullS * HoverScale * Panel.Scale / 16f) * 16);

    private void DrawApp(DrawContext dc, Item it, float cx, float alpha, float extraScale)
    {
        var app = it.App!;
        float size = S * it.Mag.Value * extraScale;
        var icon = Pictures.Get(app.Id, LoadPx) ?? App.Icons.Get(app.IconSource, LoadPx);
        var mid = At(cx, it == _drag ? 6 : -it.Bounce.Value);
        var r = RectF.FromCenter(mid.X, mid.Y, size, size);
        float iconAlpha = alpha * (it == _pressed && _drag is null ? 0.72f : 1f) * (1 - 0.55f * it.Away.Value);
        if (it.DropGlow.Value > 0.01f)
        {
            // A soft accent glow says "drop here to open with this app".
            float k = it.DropGlow.Value;
            var glow = r.Inflate(size * 0.10f);
            dc.FillRound(glow, glow.H * 0.3f, Ui.WithAlpha(Ui.Accent, 0.30f * k * alpha));
            dc.StrokeRound(glow, glow.H * 0.3f, Ui.WithAlpha(Ui.Accent, 0.85f * k * alpha), 1.5f);
        }
        if (icon is not null && MathF.Abs(it.Lid.Value) > 0.01f && it != _drag)
        {
            // Behind the lid: a softly lit pocket in the icon's own colour, where the window goes.
            float lid = Math.Clamp(it.Lid.Value, 0, 1);
            var g = icon.Glow;
            var pocket = r.Inflate(-size * 0.07f);
            float rad = size * 0.23f;
            dc.FillRound(pocket, rad, new Color4(g.X * 0.35f, g.Y * 0.35f, g.Z * 0.35f, 0.92f * lid * alpha));
            dc.FillRound(pocket with { H = pocket.H * 0.55f }, rad, new Color4(g.X, g.Y, g.Z, 0.35f * lid * alpha));
            dc.StrokeRound(pocket.Inflate(-0.5f), rad, new Color4(1, 1, 1, 0.30f * lid * alpha), 1f);
            // The icon itself tips forward over its bottom edge (a little back past shut as it snaps closed).
            float angle = Math.Clamp(it.Lid.Value, -0.2f, 1.1f) * 0.95f;
            dc.ImageTilted(icon, r, angle, iconAlpha);
        }
        else if (icon is not null)
        {
            dc.Image(icon, r, iconAlpha);
        }
        else
        {
            dc.FillRound(r.Inflate(-size * 0.08f), size * 0.22f, dc.InkColor(0.14f * alpha));
            dc.Text(app.Name.Length > 0 ? app.Name[..1].ToUpperInvariant() : "?", r, size * 0.4f, dc.InkColor(0.8f * alpha), HAlign.Center, FontWeight.SemiBold);
        }

        if (it == _drag) return;
        float low = Pad * 0.42f - GlassH / 2; // the marks sit between the icon and the edge of the screen
        RectF Mark(float length, float thick) => Band(cx - length / 2, length, thick, low);
        var media = App.Status.Media;
        if (media is not null && media.IsFrom(app) && (media.Title.Length > 0 || media.Artist.Length > 0))
        {
            DrawNowPlaying(dc, media, r, cx, low, alpha, icon?.Glow ?? new Vector3(1, 1, 1));
            return;
        }
        var wins = App.Windows.WindowsOf(app).ToList();
        if (wins.Count == 0) return;
        bool active = wins.Any(w => w.Handle == App.Windows.Foreground);
        bool flashing = wins.Any(w => w.Flashing);
        if (flashing)
        {
            float k = 0.5f + 0.5f * MathF.Sin(_pulse * 6f);
            var amber = new Color4(1f, 0.66f, 0.2f, (0.6f + 0.4f * k) * alpha);
            PillS(dc, Mark(16 + 4 * k, 4), amber);
        }
        else if (active)
        {
            PillS(dc, Mark(16, 4), dc.Ink > 0.5f ? Ui.WithAlpha(Ui.Accent, alpha) : new Color4(1, 1, 1, alpha));
        }
        else
        {
            DotS(dc, At(cx, low), 2.1f, dc.InkColor(0.8f * alpha));
            if (wins.Count > 1) DotS(dc, At(cx + 6, low), 2.1f, dc.InkColor(0.55f * alpha));
        }
    }

    /// <summary>
    /// The player's icon wears the album art as a small badge and a thin progress bar in
    /// place of the open-app dot, tinted with the icon's own colour.
    /// </summary>
    private void DrawNowPlaying(DrawContext dc, SystemStatus.MediaInfo m, RectF icon, float cx, float low, float alpha, Vector3 tint)
    {
        if (m.Art is not null)
        {
            float b = icon.W * 0.46f;
            var badge = new RectF(icon.Right - b * 0.78f, icon.Bottom - b * 0.78f, b, b);
            dc.FillRound(badge.Offset(0, 1.2f).Inflate(1.6f), b * 0.28f, new Color4(0, 0, 0, 0.28f * alpha));
            dc.FillRound(badge.Inflate(1.3f), b * 0.28f, new Color4(1, 1, 1, 0.9f * alpha));
            dc.ImageRound(m.Art, badge, b * 0.24f, alpha * (m.Playing ? 1f : 0.55f));
            if (!m.Playing) dc.Glyph(Glyphs.Pause, badge, b * 0.42f, new Color4(1, 1, 1, 0.95f * alpha));
        }
        float p = m.Progress;
        float w = MathF.Round(S * 0.62f);
        var track = Band(cx - w / 2, w, 3.5f, low);
        PillS(dc, track, dc.InkColor(0.22f * alpha));
        if (p >= 0)
        {
            var fill = new Color4(0.35f + 0.65f * tint.X, 0.35f + 0.65f * tint.Y, 0.35f + 0.65f * tint.Z, alpha);
            dc.FillRound(Band(cx - w / 2, MathF.Max(3.5f, w * p), 3.5f, low), 1.75f, fill);
        }
        else
        {
            DotS(dc, At(cx, low), 2.1f, dc.InkColor(0.8f * alpha));
        }
    }

    // ------------------------------------------------------------------ input

    private Item? HitTest(Vector2 p)
    {
        float beyond = Beyond(p);
        if (beyond > 2 || beyond < -GlassH - 2) return null;
        foreach (var it in _items)
        {
            if (it.Removing || it.Kind == Kind.Separator) continue;
            float half = (it.W + Gap) / 2;
            if (MathF.Abs(Along(p) - it.CenterX) <= half) return it;
        }
        return null;
    }

    public override void OnMouseMove(Vector2 p)
    {
        _mouse = p;
        if (_pressed is not null && _drag is null && _pressButton == MouseButton.Left && _pressed.Pinned &&
            Vector2.Distance(p, _pressPos) > 7)
        {
            _drag = _pressed;
            _dragGrab = Along(_pressPos) - _drag.CenterX;
            App.HideTooltip();
        }
        if (_drag is not null)
        {
            DragReorder();
        }
        var hover = HitTest(p);
        if (hover != _hover)
        {
            _hover = hover;
            _tipTimer = 0;
            // Warm up the right-click menu: its recent files and their icons.
            if (hover is { Kind: Kind.App, App: { } a })
                foreach (var f in JumpList.Recent(a)) App.Icons.Get(f, 32);
        }
        Invalidate();
    }

    public override void OnMouseLeave()
    {
        if (_drag is not null) return; // captured; keep dragging
        _hover = null;
        _mouse = new(-1000, -1000);
        App.HideTooltip();
        _tipItem = null;
        Invalidate();
    }

    public override void OnMouseDown(Vector2 p, MouseButton button)
    {
        _pressed = HitTest(p);
        _pressButton = button;
        _pressPos = p;
        App.HideTooltip();
        _tipItem = null;
        Panel.CaptureMouse();
        Invalidate();
    }

    public override void OnMouseUp(Vector2 p, MouseButton button)
    {
        Panel.ReleaseMouse();
        var pressed = _pressed;
        _pressed = null;
        if (_drag is not null)
        {
            var drag = _drag;
            _drag = null;
            if (Beyond(p) > 60)
            {
                App.Unpin(drag.App!);
            }
            else
            {
                drag.Shift.Value = (Along(_mouse) - _dragGrab) - (drag.X + drag.W / 2);
                drag.Shift.Target = 0;
                App.SetPinOrder(_items.Where(i => i.Pinned && !i.Removing).Select(i => i.App!.Id).ToList());
            }
            Invalidate();
            return;
        }
        var hit = HitTest(p);
        if (hit is null)
        {
            if (button == MouseButton.Right) ShowDockMenu(p);
            return;
        }
        if (hit != pressed || button != _pressButton) return;
        Click(hit, button);
        Invalidate();
    }

    public override void OnMouseWheel(Vector2 p, float notches)
    {
        var it = HitTest(p);
        if (it?.Kind == Kind.Volume)
        {
            App.Status.SetVolume(App.Status.Volume + notches * 0.02f);
            ShowTip(it, immediate: true);
            Invalidate();
        }
        else if (it is { Kind: Kind.App, App: { } app })
        {
            // Ctrl + scroll changes the volume of this app alone.
            if (Native.GetAsyncKeyState(Native.VK_CONTROL) < 0)
            {
                if (_volumeItem != it) _volumeNotches = 0;
                _volumeItem = it;
                _volumeNotches += notches;
                StepAppVolume();
                return;
            }
            if (App.BossActive) return;
            // Scroll over an app to flip through its windows.
            var wins = App.Windows.WindowsOf(app).ToList();
            if (wins.Count == 0) return;
            int cur = wins.FindIndex(w => w.Handle == App.Windows.Foreground);
            int next = cur < 0 ? 0 : (cur + (notches < 0 ? 1 : -1) + wins.Count) % wins.Count;
            if (cur >= 0 && wins.Count == 1) return;
            App.HideTooltip();
            wins[next].Activate();
            it.Bounce.Velocity = -90;
            Invalidate();
        }
    }

    // Volume per app: what the wheel has turned since the last change was applied.
    private Item? _volumeItem;
    private float _volumeNotches;
    private long _volumeAt;

    /// <summary>
    /// Applies the scrolled volume, about 30 times a second at most: a touchpad sends far more
    /// small steps than that. What isn't applied yet waits for the next frame.
    /// </summary>
    private bool StepAppVolume()
    {
        if (_volumeItem is not { App: { } app } it || _volumeNotches == 0) return false;
        long now = Environment.TickCount64;
        if (now < _volumeAt) return true;
        _volumeAt = now + 34;
        float delta = _volumeNotches * 0.02f;
        _volumeNotches = 0;
        if (it.Removing || app.IsFolder) return false;
        float? level = AppVolume.Change(app, App.Windows.WindowsOf(app).ToList(), delta);
        if (App.AnyPopupOpen) App.ClosePopups(); // the previews would cover the number
        _tipItem = it;
        _tipTimer = -1.2f; // and stay away while it is being read
        App.ShowTooltip(level is { } l ? $"{app.Name} · {(int)Math.Round(l * 100)} %" : $"{app.Name} · {L.T("appvol.none")}",
            AnchorX(it), FaceScreen);
        return false;
    }

    private void DragReorder()
    {
        var drag = _drag!;
        float x = Along(_mouse) - _dragGrab;
        int index = _items.IndexOf(drag);
        // Swap with a neighbouring pinned item once the dragged icon passes its centre.
        if (index > 0 && _items[index - 1].Pinned && !_items[index - 1].Removing && x < _items[index - 1].CenterX)
        {
            Swap(index, index - 1);
        }
        else if (index < _items.Count - 1 && _items[index + 1].Pinned && !_items[index + 1].Removing && x > _items[index + 1].CenterX)
        {
            Swap(index, index + 1);
        }
    }

    private void Swap(int a, int b)
    {
        var other = _items[b];
        float before = other.X;
        (_items[a], _items[b]) = (_items[b], _items[a]);
        Layout((Tall ? Panel.Bounds.Height : Panel.Bounds.Width) / Panel.Scale);
        other.Shift.Value += before - other.X;
        other.Shift.Target = 0;
    }

    /// <summary>Where along the dock an item is, in screen pixels: popups open beside that point.</summary>
    private int AnchorX(Item it) => AnchorAt(it.CenterX);
    private int AnchorAt(float along) => Tall ? Panel.ToScreen(new Vector2(0, along)).Y : Panel.ToScreen(new Vector2(along, 0)).X;

    private void Click(Item it, MouseButton button)
    {
        int ax = AnchorX(it);
        // Behind the boss key's spreadsheet there is nothing to see: no window titles, no desktop.
        if (App.BossActive && it.Kind is (Kind.App or Kind.Desktop)) return;
        if (button == MouseButton.Right)
        {
            if (it.Kind == Kind.App) ShowAppMenu(it);
            else if (it.Kind == Kind.Trash) ShowTrashMenu(it);
            else if (it.Kind == Kind.Lang) ShowLangMenu(it);
            else if (it.Kind == Kind.Launcher) ShowLauncherMenu(it);
            else ShowDockMenu(At(it.CenterX));
            return;
        }
        switch (it.Kind)
        {
            case Kind.Launcher:
                if (button == MouseButton.Left) App.ToggleLauncher();
                break;
            case Kind.App:
            {
                bool shift = Native.GetKeyState(Native.VK_SHIFT) < 0, ctrl = Native.GetKeyState(Native.VK_CONTROL) < 0;
                if (button == MouseButton.Left && shift && ctrl && it.App!.FilePath is { } fp && fp.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    it.App.Launch(admin: true); // like the taskbar: Ctrl+Shift+click runs as administrator
                    it.Bounce.Velocity = -330;
                }
                else if (it.App!.IsFolder && button == MouseButton.Left) App.ShowStack(it.App, ax);
                else if (button == MouseButton.Middle || shift) Launch(it); // a new window
                else ClickApp(it, ax);
                break;
            }
            case Kind.Chevron:
                App.TogglePopup(App.TrayPopup, ax);
                break;
            case Kind.Network:
            case Kind.Volume:
            case Kind.Battery:
            {
                // Network, sound and battery are one control: it opens Control Center.
                var (gx0, gx1) = StatusGroup();
                App.TogglePopup(App.ControlPopup, AnchorAt((gx0 + gx1) / 2));
                break;
            }
            case Kind.Clock:
                App.TogglePopup(App.CalendarPopup, ax);
                break;
            case Kind.Trash:
                SystemStatus.OpenBin();
                it.Bounce.Velocity = -260;
                break;
            case Kind.Lang:
                App.Status.SetLayout();
                break;
            case Kind.Desktop:
                App.ClosePopups();
                Native.SendKeys((Native.VK_LWIN, false), (0x44, false), (0x44, true), (Native.VK_LWIN, true));
                break;
        }
    }

    private void ShowTrashMenu(Item it)
    {
        var s = App.Status;
        string count = s.BinItems > 0 ? L.T("bin.items", s.BinItems) : L.T("bin.empty");
        App.ShowMenuAboveDock(new List<MenuItem>
        {
            new(L.T("bin"), Header: true),
            new(count, Enabled: false),
            MenuItem.Sep,
            new(L.T("open"), Glyphs.Open, () => SystemStatus.OpenBin()),
            new(L.T("bin.empty.action"), "\uE74D", () => s.EmptyBin(App.PressBin), Enabled: s.BinItems > 0, Danger: true),
        }, AnchorX(it));
    }

    private void ShowLangMenu(Item it)
    {
        var s = App.Status;
        var items = new List<MenuItem> { new(L.T("keyboard"), Header: true) };
        foreach (var hkl in SystemStatus.Layouts())
        {
            var h = hkl;
            items.Add(new($"{SystemStatus.LayoutCode(h)}  {SystemStatus.LayoutName(h)}", h == s.CurrentLayout ? "\uE73E" : null, () => s.SetLayout(h)));
        }
        items.Add(MenuItem.Sep);
        items.Add(new(L.T("keyboard.settings"), Glyphs.Settings, () => SystemStatus.OpenUri("ms-settings:keyboard")));
        App.ShowMenuAboveDock(items, AnchorX(it));
    }

    private void Launch(Item it)
    {
        it.App!.Launch();
        StartLaunchBounce(it);
    }

    private static void StartLaunchBounce(Item it)
    {
        it.Bounce.Velocity = -330;
        it.LaunchBaseline = it.App is null ? 0 : App.Windows.WindowsOf(it.App).Count();
        it.LaunchUntil = Environment.TickCount64 + 6000;
        it.LaunchForeground = App.Windows.Foreground;
    }

    /// <summary>The screen rectangle (physical px) of the app's icon, for the minimise animation.</summary>
    /// <summary>Where each item is on screen (its middle), for tools/try.ps1.</summary>
    public IEnumerable<string> Trace() => _items.Where(i => !i.Removing).Select(i =>
        $"{i.Kind}\t{i.App?.Name ?? i.Key}\t{Panel.ToScreen(At(i.CenterX)).X}\t{Panel.ToScreen(At(i.CenterX)).Y}");

    public bool IconScreenRect(AppEntry app, out Native.RECT rect)
    {
        rect = default;
        var it = _items.FirstOrDefault(i => i.Kind == Kind.App && !i.Removing && i.App is not null
            && (ReferenceEquals(i.App, app) || i.App.Id.Equals(app.Id, StringComparison.OrdinalIgnoreCase)));
        if (it is null) return false;
        float s = Panel.Scale;
        var b = Panel.Bounds;
        float size = S * it.Mag.Value;
        var c = At(it.CenterX);
        int l = b.Left + (int)((c.X - size / 2) * s), t = b.Top + (int)((c.Y - size / 2) * s);
        rect = new Native.RECT(l, t, l + (int)(size * s), t + (int)(size * s));
        return true;
    }

    private Item? ItemOf(AppEntry app) => _items.FirstOrDefault(i => i.Kind == Kind.App && i.App is not null
        && (ReferenceEquals(i.App, app) || i.App.Id.Equals(app.Id, StringComparison.OrdinalIgnoreCase)));

    /// <summary>A window is about to pour into (or out of) this app: its icon tips open.</summary>
    public void GenieOpen(AppEntry app)
    {
        if (ItemOf(app) is not { } it) return;
        if (Side == Edge.Bottom) it.Lid.Target = 1; // elsewhere the window slips behind the icon
        it.Bounce.Velocity = -60; // it lifts a touch as it opens
        Invalidate();
    }

    /// <summary>The window has gone in (or come out): the lid snaps shut with a little dip.</summary>
    public void Receive(AppEntry app)
    {
        if (ItemOf(app) is not { } it) return;
        it.Lid.Target = 0;
        it.Lid.Velocity -= 4; // shut with a snap, overshooting a little
        it.Bounce.Velocity = 140; // a dip, as if it caught the window
        Invalidate();
    }

    /// <summary>Win+1…9 (and 0 for the tenth): opens or switches to that app, like the taskbar.</summary>
    public void ActivateSlot(int index)
    {
        var apps = _items.Where(i => i.Kind == Kind.App && !i.Removing).ToList();
        if (index < 0 || index >= apps.Count || App.BossActive) return;
        var it = apps[index];
        App.ClosePopups();
        var wins = App.Windows.WindowsOf(it.App!).ToList();
        if (wins.Count == 0)
        {
            Launch(it);
            return;
        }
        // Already in front: go to its next window (or minimise a single one), like the taskbar.
        int fg = wins.FindIndex(w => w.Handle == App.Windows.Foreground);
        if (fg >= 0 && wins.Count == 1 && !Native.IsIconic(wins[0].Handle)) App.MinimizeWindow(wins[0]);
        else Bring(wins[(fg + 1) % wins.Count]);
        it.Bounce.Velocity = -160;
        Invalidate();
    }

    private void ClickApp(Item it, int anchorX)
    {
        Fx.Ripple(At(it.CenterX));
        Invalidate();
        var wins = App.Windows.WindowsOf(it.App!).ToList();
        _tipTimer = -0.9f; // don't pop the previews straight back up after a click
        if (wins.Count > 1)
        {
            App.ShowPreviews(it.App!, anchorX); // keeps hover previews open, toggles otherwise
            return;
        }
        App.ClosePopups();
        if (wins.Count == 0)
        {
            Launch(it);
        }
        else if (wins.Count == 1)
        {
            var w = wins[0];
            bool active = App.Windows.IsActive(w), iconic = Native.IsIconic(w.Handle);
            Log.Write($"Click on {it.App!.Name}: {(iconic ? "minimised, restoring" : active ? "in front, minimising" : "behind, bringing forward")}");
            if (active && !iconic) App.MinimizeWindow(w);
            else Bring(w);
        }
    }

    /// <summary>Activates a window; a minimised one grows back out of its icon (the genie).</summary>
    private static void Bring(TrackedWindow w)
    {
        if (Native.IsIconic(w.Handle) && App.GenieRestore(w)) return;
        w.Activate();
    }

    private void ShowAppMenu(Item it)
    {
        var app = it.App!;
        var wins = App.Windows.WindowsOf(app).ToList();
        var items = new List<MenuItem> { new(app.Name, Header: true, Icon: App.Icons.Get(app.IconSource, 32)) };
        foreach (var w in wins.Take(8))
        {
            var win = w;
            items.Add(new MenuItem(string.IsNullOrWhiteSpace(w.Title) ? app.Name : w.Title, Glyphs.Open, () => win.Activate()));
        }
        if (wins.Count > 0) items.Add(MenuItem.Sep);
        foreach (var w in wins.Take(6))
        {
            var win = w;
            string name = string.IsNullOrWhiteSpace(w.Title) ? app.Name : w.Title;
            items.Add(App.IsMini(w)
                ? new MenuItem(wins.Count == 1 ? L.T("mini.back") : L.T("mini.back.of", name), App.FullSizeGlyph, () => App.MiniBack(win))
                : new MenuItem(wins.Count == 1 ? L.T("mini") : L.T("mini.of", name), App.MiniGlyph, () => App.StartMini(win)));
        }
        if (App.Status.Media is { } media && media.IsFrom(app)) items.Add(new MenuItem(L.T("music.player"), Glyphs.Music, () => App.OpenPlayer()));
        if (wins.Count > 0) items.Add(MenuItem.Sep);
        // Recent files, from the app's own jump list: open one with this app.
        var recent = JumpList.Recent(app);
        if (recent.Count > 0)
        {
            items.Add(new MenuItem(L.T("recent"), Header: true));
            foreach (var file in recent)
            {
                var f = file;
                items.Add(new MenuItem(Path.GetFileName(f.TrimEnd('\\')), Glyphs.Document, () =>
                {
                    App.ClosePopups();
                    if (!OpenWith.Open(app, new DropPayload(new[] { f }, Array.Empty<string>()))) ShellFiles.Open(f);
                    if (!App.Windows.WindowsOf(app).Any()) StartLaunchBounce(it);
                }, Icon: App.Icons.Get(f, 32)));
            }
            items.Add(MenuItem.Sep);
        }
        items.Add(new MenuItem(wins.Count > 0 ? L.T("new.window") : L.T("open"), Glyphs.NewWindow, () => Launch(it)));
        if (app.Id != "exe:unknown")
        {
            items.Add(App.IsPinned(app)
                ? new MenuItem(L.T("unpin"), Glyphs.Unpin, () => App.Unpin(app))
                : new MenuItem(L.T("pin"), Glyphs.Pin, () => App.Pin(app)));
        }
        if (app.FilePath is not null)
        {
            if (app.FilePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                items.Add(new MenuItem(L.T("run.admin"), Glyphs.Shield, () => app.Launch(admin: true)));
            items.Add(new MenuItem(L.T("open.location"), Glyphs.Folder, app.OpenFileLocation));
        }
        AddPictureItems(items, app.Id);
        if (!app.IsExe)
        {
            items.Add(new MenuItem(L.T("uninstall"), "\uE74D", () => App.Uninstall(app)));
        }
        if (wins.Count > 0)
        {
            items.Add(MenuItem.Sep);
            items.Add(wins.Count == 1
                ? new MenuItem(L.T("close.window"), Glyphs.Close, () => App.CloseWindow(wins[0]), Danger: true)
                : new MenuItem(L.T("close.all"), Glyphs.Close, () => wins.ForEach(App.CloseWindow), Danger: true));
            items.Add(new MenuItem(L.T("force.quit"), "\uE711", () => App.ForceQuit(app), Danger: true));
        }
        App.ShowMenuAboveDock(items, AnchorX(it));
    }

    private static void AddPictureItems(List<MenuItem> items, string key)
    {
        items.Add(new MenuItem(L.T("picture.change"), Pictures.Glyph, () => App.PickPicture(key)));
        if (Pictures.Has(key)) items.Add(new MenuItem(L.T("picture.original"), "\uE7A7", () => App.SetPicture(key, null)));
    }

    private void ShowLauncherMenu(Item it)
    {
        var items = new List<MenuItem> { new(L.T("all.apps"), Header: true), new(L.T("open"), Glyphs.Open, () => App.ToggleLauncher()) };
        AddPictureItems(items, Pictures.Launcher);
        items.Add(MenuItem.Sep);
        items.Add(new(L.T("settings"), Glyphs.Settings, () => App.OpenSettings()));
        App.ShowMenuAboveDock(items, AnchorX(it));
    }

    private void ShowDockMenu(Vector2 p)
    {
        var items = new List<MenuItem>
        {
            new(L.T("settings"), Glyphs.Settings, () => App.OpenSettings()),
            new(L.T("extras"), Glyphs.Extras, () => App.OpenExtras()),
            new(L.T("fx"), "\uE945", () => App.OpenEffects()),
            new(L.T("modes"), Glyphs.Modes, () => App.OpenModes()),
            new(L.T("timer"), Glyphs.Timer, () => App.ShowTimerMenu()),
            new(L.T("undo.close"), "\uE7A7", () => App.UndoClose(), Enabled: App.CanUndoClose),
            new(L.T("screenshot"), Glyphs.Camera, () => App.TakeScreenshot()),
            new(L.T("task.manager"), Glyphs.TaskManager, () => SystemStatus.Run("taskmgr.exe")),
            MenuItem.Sep,
            new(L.T("quit.dock"), Glyphs.Exit, () => App.Quit(), Danger: true),
        };
        if (App.Settings.ClipboardHistory) items.Insert(4, new(L.T("clip"), Glyphs.Clipboard, () => App.OpenClipboard()));
        // The phone panel was closed but its files are still on offer: a way back to it.
        if (PhoneShare.Current is { Now.Phase: PhoneShare.Phase.Running })
            items.Insert(0, new MenuItem(L.T("phone.sharing"), PhoneView.PhoneGlyph, () => App.ShowPhone(AnchorAt(Along(p)))));
        // Offer the Downloads stack until it's on the dock.
        string? downloads = KnownFolders.Downloads;
        if (downloads is not null && App.Catalog.Loaded)
        {
            var entry = App.Catalog.ForExe(downloads);
            if (!App.IsPinned(entry)) items.Insert(0, new MenuItem(L.T("add.downloads"), Glyphs.Folder, () => App.Pin(entry)));
        }
        App.ShowMenuAboveDock(items, AnchorAt(Along(p)));
    }

    // ------------------------------------------------------------------ drag and drop from other apps

    private static bool IsPinnable(DropPayload p) => p.Paths.Count > 0 || p.App is not null;

    private bool _dropMove;
    private Item? _dropOver;
    private bool _dropTip;

    /// <summary>
    /// What a drop here is for: an app or folder to open it with, the bin, the phone, or
    /// nothing (null), which pins it to the dock. Programs and shortcuts are always pinned; other
    /// files open with an app when they are over the middle of its icon.
    /// </summary>
    private static Item? DropHit(Item? over, Vector2 p, DropPayload drop)
    {
        if (drop.App is not null) return over is { Kind: Kind.Trash } ? over : null; // always for the dock
        if (over is null || drop.Paths.Count == 0 || over.Kind is Kind.Trash or Kind.Phone) return over;
        if (over.Kind != Kind.App || over.App is not { } app || MathF.Abs(Along(p) - over.CenterX) > over.W * 0.34f) return null;
        if (app.IsFolder) return over;
        return drop.Paths.All(IsProgram) || !OpenWith.CanOpen(app, drop) ? null : over;
    }

    private static bool IsProgram(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".exe" or ".lnk" or ".url" or ".appref-ms";

    private static bool CanAccept(AppEntry app, DropPayload p) => p.App is null && (app.IsFolder ? p.Paths.Count > 0 : OpenWith.CanOpen(app, p));

    public uint DragEnter(DropPayload payload, Native.POINT screen, uint keys)
    {
        App.PointerOn(Panel, pressed: true);
        _drop = payload;
        _dropItem = null;
        _dropMove = false;
        _dropTip = false;
        if (payload.App is null) App.ClosePopups(); // the launcher stays open for the next one
        Rebuild(); // brings in the phone
        return DragOver(screen, keys);
    }

    public uint DragOver(Native.POINT screen, uint keys)
    {
        if (_drop is null) return DropTarget.DROPEFFECT_NONE;
        var p = Panel.FromScreen(screen.X, screen.Y);
        _mouse = p;
        var over = HitTest(p);
        var hit = DropHit(over, p, _drop);
        _hover = over;
        long now = Environment.TickCount64;
        if (over != _dropOver)
        {
            _dropOver = over;
            _dropSince = now;
            _dropSprung = false;
        }
        if (hit != _dropItem || !_dropTip)
        {
            _dropTip = true;
            _dropItem = hit;
            ShowDropTip();
        }
        _insertX = InsertionX(Along(p));
        Invalidate();

        if (hit is { Kind: Kind.App, App: { IsFolder: true } folder })
        {
            if (_drop.Paths.Count == 0) return DropTarget.DROPEFFECT_NONE;
            bool move = ShellFiles.ShouldMove(_drop.Paths, folder.Id[4..], keys);
            if (move != _dropMove) { _dropMove = move; ShowDropTip(); }
            return move ? DropTarget.DROPEFFECT_MOVE : DropTarget.DROPEFFECT_COPY;
        }
        if (over is { Kind: Kind.App, App: { IsFolder: false } held } && _drop.App is null && !_dropSprung && now - _dropSince > 650)
        {
            // Hold over a running app and its window comes forward, so you can drop right into it.
            _dropSprung = true;
            var wins = App.Windows.WindowsOf(held).ToList();
            if (wins.Count > 0)
            {
                (wins.FirstOrDefault(w => w.Handle == App.Windows.Foreground) ?? wins[^1]).Activate();
                over.Bounce.Velocity = -180;
            }
        }
        if (hit is { Kind: Kind.App, App: { } app })
        {
            return OpenWith.CanOpen(app, _drop) ? DropTarget.DROPEFFECT_COPY : DropTarget.DROPEFFECT_NONE;
        }
        if (hit is { Kind: Kind.Trash })
        {
            return _drop.Paths.Count > 0 ? DropTarget.DROPEFFECT_MOVE : DropTarget.DROPEFFECT_NONE;
        }
        if (hit is { Kind: Kind.Phone }) return DropTarget.DROPEFFECT_COPY;
        if (hit is null || hit.Kind == Kind.Launcher)
        {
            return IsPinnable(_drop) ? DropTarget.DROPEFFECT_LINK : DropTarget.DROPEFFECT_NONE;
        }
        return DropTarget.DROPEFFECT_NONE;
    }

    public void DragLeave()
    {
        EndDrop();
    }

    public uint Drop(DropPayload payload, Native.POINT screen, uint keys)
    {
        uint effect = DragOver(screen, keys);
        var target = _dropItem;
        var p = Panel.FromScreen(screen.X, screen.Y);
        EndDrop();
        if (effect == DropTarget.DROPEFFECT_NONE) return effect;

        if (target is { Kind: Kind.Trash })
        {
            App.SwallowFiles(payload.Paths, Panel.ToScreen(At(target.CenterX, GlassH / 2 + 104)), screen);
            target.Bounce.Velocity = -260;
            return DropTarget.DROPEFFECT_MOVE;
        }
        if (target is { Kind: Kind.Phone })
        {
            App.SendToPhone(payload.Paths, AnchorX(target));
            return DropTarget.DROPEFFECT_COPY;
        }
        if (target is { Kind: Kind.App, App: { IsFolder: true } folder })
        {
            // Into the folder, with Windows' own progress, conflict prompts and undo.
            bool move = effect == DropTarget.DROPEFFECT_MOVE;
            ShellFiles.CopyOrMove(payload.Paths, folder.Id[4..], move);
            target.Bounce.Velocity = -260;
            return effect;
        }
        if (target is { Kind: Kind.App, App: { } app })
        {
            if (OpenWith.Open(app, payload))
            {
                if (App.Windows.WindowsOf(app).Any()) target.Bounce.Velocity = -330;
                else StartLaunchBounce(target);
                return DropTarget.DROPEFFECT_COPY;
            }
            return DropTarget.DROPEFFECT_NONE;
        }

        // Dropped on the dock itself: pin what was dropped, where it was dropped.
        int index = InsertionIndex(Along(p));
        var order = _items.Where(i => i.Pinned && !i.Removing).Select(i => i.App!.Id).ToList();
        int added = 0;
        foreach (var entry in payload.App is { } dragged ? [dragged] : payload.Paths.Take(12).Select(AppForPath).ToArray())
        {
            if (entry is null) continue;
            order.RemoveAll(id => id.Equals(entry.Id, StringComparison.OrdinalIgnoreCase));
            order.Insert(Math.Clamp(index + added, 0, order.Count), entry.Id);
            if (!App.IsPinned(entry)) App.Pin(entry);
            added++;
        }
        if (added == 0) return DropTarget.DROPEFFECT_NONE;
        App.SetPinOrder(order);
        return DropTarget.DROPEFFECT_LINK;
    }

    private void EndDrop()
    {
        _drop = null;
        _dropItem = null;
        _dropOver = null;
        _hover = null;
        _mouse = new(-1000, -1000);
        App.HideTooltip();
        _tipItem = null;
        Rebuild(); // the phone leaves again
    }

    /// <summary>How many pinned apps sit left of x: where a dropped app goes.</summary>
    private int InsertionIndex(float x) => _items.Count(i => i.Pinned && !i.Removing && i.CenterX < x);

    private float InsertionX(float x)
    {
        var pinned = _items.Where(i => i.Pinned && !i.Removing).ToList();
        int n = pinned.Count(i => i.CenterX < x);
        if (pinned.Count == 0)
        {
            var launcher = _items.FirstOrDefault(i => i.Kind == Kind.Launcher);
            return launcher is null ? x : launcher.X + launcher.W + Gap / 2;
        }
        if (n == 0) return pinned[0].X - Gap / 2;
        var left = pinned[n - 1];
        return left.X + left.W + Gap / 2;
    }

    /// <summary>The app a dropped file stands for: a shortcut's program, an exe, or the file or folder itself.</summary>
    private static AppEntry? AppForPath(string path)
    {
        try
        {
            if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
            {
                var item = ShellInterop.CreateItem(path);
                try
                {
                    var aumid = ShellInterop.GetString(item, ShellInterop.PKEY_AppUserModel_ID);
                    if (aumid is not null && App.Catalog.FindById(aumid) is { } byId) return byId;
                    var target = ShellInterop.GetString(item, ShellInterop.PKEY_Link_TargetParsingPath);
                    if (target is not null && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(target))
                        return App.Catalog.ForWindow(null, target);
                }
                finally
                {
                    Marshal.ReleaseComObject(item);
                }
            }
            if (File.Exists(path) || Directory.Exists(path)) return App.Catalog.ForWindow(null, path);
        }
        catch (Exception ex)
        {
            Log.Write($"Could not pin {path}: {ex.Message}");
        }
        return null;
    }

    private void ShowDropTip()
    {
        if (_drop is null) return;
        var it = _dropItem;
        string? text = null;
        float x;
        if (it is { Kind: Kind.App, App: { IsFolder: true } folder } && _drop.Paths.Count > 0)
        {
            text = L.T(_dropMove ? "drop.move" : "drop.copy", folder.Name);
            x = it.CenterX;
        }
        else if (it is { Kind: Kind.App, App: { } app })
        {
            if (!OpenWith.CanOpen(app, _drop)) { App.HideTooltip(); _tipItem = null; return; }
            text = L.T("drop.open", app.Name);
            x = it.CenterX;
        }
        else if (it is { Kind: Kind.Trash } && _drop.Paths.Count > 0)
        {
            text = L.T("bin.drop");
            x = it.CenterX;
        }
        else if (it is { Kind: Kind.Phone })
        {
            text = L.T("phone.send");
            x = it.CenterX;
        }
        else if ((it is null || it.Kind == Kind.Launcher) && IsPinnable(_drop))
        {
            text = L.T("pin");
            x = Along(_mouse);
        }
        else
        {
            App.HideTooltip();
            _tipItem = null;
            return;
        }
        _tipItem = it;
        App.ShowTooltip(text, AnchorAt(x), FaceScreen);
    }

    // ------------------------------------------------------------------ tooltips

    private void UpdateTooltip(float dt)
    {
        if (_drop is not null) return; // the drop code shows its own tips
        // Resting on a running app shows its windows instead of a tooltip.
        if (_hover is { Kind: Kind.App, App: { } hoverApp } && _drag is null && _pressed is null
            && App.Windows.WindowsOf(hoverApp).Any() && (!App.AnyPopupOpen || App.HoverPreviewOpen))
        {
            _tipTimer += dt;
            if (_tipTimer > (App.HoverPreviewOpen ? 0.12f : 0.5f))
            {
                if (_tipItem is not null) App.HideTooltip();
                _tipItem = null;
                App.HoverPreview(hoverApp, AnchorX(_hover));
            }
            return;
        }
        if (_hover is null || _drag is not null || _pressed is not null || App.AnyPopupOpen)
        {
            if (_tipItem is not null && !App.AnyPopupOpen) App.HideTooltip();
            _tipItem = null;
            return;
        }
        _tipTimer += dt;
        if (_tipItem == _hover)
        {
            // Keep live text (volume, clock) fresh.
            if (_hover.Kind is Kind.Volume or Kind.Network or Kind.Battery) ShowTip(_hover, true);
            return;
        }
        if (_tipTimer > 0.45f || App.TooltipVisible) ShowTip(_hover, true);
    }

    private void ShowTip(Item it, bool immediate)
    {
        string text = it.Kind switch
        {
            Kind.Launcher => L.T("all.apps"),
            Kind.App => TipForApp(it.App!),
            Kind.Chevron => L.T("bg.apps"),
            Kind.Network => NetworkText(),
            Kind.Volume => App.Status.Muted ? $"{L.T("volume")}: {L.T("mute")}" : $"{L.T("volume")} {(int)Math.Round(App.Status.Volume * 100)} %",
            Kind.Battery => L.T("battery", App.Status.BatteryPercent) + (App.Status.Charging ? $" · {L.T("charging")}" : ""),
            Kind.Clock => DateTime.Now.ToString("D", L.Culture),
            Kind.Trash => App.Status.BinItems > 0 ? $"{L.T("bin")} · {L.T("bin.items", App.Status.BinItems)}" : L.T("bin"),
            Kind.Lang => SystemStatus.LayoutName(App.Status.CurrentLayout),
            Kind.Desktop => L.T("show.desktop"),
            _ => "",
        };
        if (text.Length == 0) return;
        _tipItem = it;
        App.ShowTooltip(text, AnchorX(it), FaceScreen);
    }

    private string TipForApp(AppEntry app)
    {
        int n = App.Windows.WindowsOf(app).Count();
        return n > 1 ? $"{app.Name} · {L.T("windows", n)}" : app.Name;
    }

    public static string NetworkText()
    {
        var s = App.Status;
        return s.Network switch
        {
            SystemStatus.NetKind.Wifi => L.T("connected.to", s.Ssid) + (s.Internet ? "" : $" · {L.T("no.internet")}"),
            SystemStatus.NetKind.Ethernet => L.T("ethernet") + (s.Internet ? "" : $" · {L.T("no.internet")}"),
            _ => L.T("not.connected"),
        };
    }

    public override nint CursorAt(Vector2 p) => 0;
}
