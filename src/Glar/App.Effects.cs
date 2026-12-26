using System.Numerics;
using System.Runtime.InteropServices;

namespace Glar;

/// <summary>What sets the effects off, and what follows from them.</summary>
internal sealed partial class App
{
    /// <summary>Every effect that can be switched off, in the order the panel shows them.</summary>
    public static readonly (string Key, string Glyph)[] EffectList =
    [
        ("shatter", "\uE711"), ("throw", "\uE7C2"), ("stone", "\uE783"), ("crush", "\uE73F"),
        ("hole", "\uEA3A"), ("shredder", "\uE74D"), ("compactor", "\uF0E2"), ("stamp", "\uE718"),
        ("dust", "\uE9CA"), ("lockdown", "\uE72E"), ("shutdown", "\uE7E8"),
    ];

    /// <summary>The ones that are on until somebody chooses: the others happen too often for everyone to like them.</summary>
    public static readonly string[] EffectsAtFirst = ["hole", "shutdown"];

    public static bool EffectOn(string key) =>
        Settings.Effects && !Settings.EffectsOff.Contains(key) && !BossActive && !Current._fullscreen && Current.Engine.Ready;

    // ------------------------------------------------------------------ places

    private static Native.RECT MonitorRect(Native.RECT of) => Native.GetMonitorInfo(Native.MonitorFromPoint(
        new Native.POINT((of.Left + of.Right) / 2, (of.Top + of.Bottom) / 2), Native.MONITOR_DEFAULTTONEAREST)).rcMonitor;

    private static bool FrameOf(nint hwnd, out Native.RECT r) =>
        Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_EXTENDED_FRAME_BOUNDS, out r, Marshal.SizeOf<Native.RECT>()) == 0 && r.Width > 60 && r.Height > 40;

    /// <summary>The dock's glass in screen px, or nothing where it isn't showing.</summary>
    private RectF DockOn(Native.RECT monitor)
    {
        if (_docks.FirstOrDefault(d => d.Panel.Wanted && d.Rect.Equals(monitor)) is not { } d) return default;
        var g = d.Panel.Glass;
        float s = d.Scale;
        return new RectF(d.Panel.Bounds.Left + g.X * s, d.Panel.Bounds.Top + g.Y * s, g.W * s, g.H * s);
    }

    /// <summary>The height things come to rest at: on top of the dock, or the bottom of the screen where there is none.</summary>
    private float GroundOf(Native.RECT monitor)
    {
        var dock = DockOn(monitor);
        return dock.W > 0 && Edge == Edge.Bottom ? dock.Y - monitor.Top : monitor.Height;
    }

    /// <summary>What stands on the ground of this monitor: the dock, or a strip along the bottom.</summary>
    private RectF FloorOf(Native.RECT monitor)
    {
        var dock = DockOn(monitor);
        return dock.W > 0 && Edge == Edge.Bottom ? Local(dock, monitor) : new RectF(monitor.Width * 0.3f, monitor.Height, monitor.Width * 0.4f, 0);
    }

    private static RectF Local(RectF r, Native.RECT monitor) => r.W <= 0 ? new RectF(-10, 1e6f, 0, 0) : r.Offset(-monitor.Left, -monitor.Top);
    private static RectF Local(Native.RECT r, Native.RECT monitor) => new(r.Left - monitor.Left, r.Top - monitor.Top, r.Width, r.Height);

    // Small jobs that wait for something (a thumbnail, a window), looked at every frame.
    private readonly List<(Func<bool> Done, long Until)> _waiting = new();
    private void WaitFor(Func<bool> done, int ms) => _waiting.Add((done, Environment.TickCount64 + ms));

    private bool EffectsFrame(float dt)
    {
        for (int i = _waiting.Count - 1; i >= 0; i--)
        {
            bool over = true;
            try { over = _waiting[i].Done(); } catch (Exception ex) { Log.Write($"Effects: {ex.Message}"); }
            if (over || Environment.TickCount64 > _waiting[i].Until) _waiting.RemoveAt(i);
        }
        bool busy = WatchClosing();
        if (_throw is not null)
        {
            if (_throw.Dragging) { _throw.Track(); busy = true; }
            busy |= _throw.Step(dt);
        }
        busy |= WatchStone();
        return busy;
    }

    /// <summary>Drops everything in progress: a game took over, or the screens changed.</summary>
    private void StopEffects()
    {
        foreach (var c in _closing) c.Drop();
        _closing.Clear();
        _throw?.Stop();
        _stone = null;
        Engine.EndEffects();
    }

    // ------------------------------------------------------------------ shattering

    /// <summary>A still of a window laid exactly over it.</summary>
    private sealed class Cover(EffectPicture picture, RectF at) : Effect
    {
        public bool Lifted;
        public override float Length => Lifted ? 0 : 30;
        public override string[] Shaders => ["PSSprite"];
        public override void Draw(EffectRenderer r) { if (!Lifted) r.Quad("PSSprite", at.X, at.Y, at.Right, at.Bottom, picture, Time); }
    }

    private sealed class Closing
    {
        public required nint Hwnd;
        public required EffectPicture Picture;
        public required Native.RECT Rect, Monitor;
        public required Vector2 Hit;      // from the window's top left
        public required ClosedWindow Closed;
        public Cover? Cover;
        public long CoverUntil, Until;
        public bool Used;

        public void Drop()
        {
            if (Cover is not null) Cover.Lifted = true;
            if (!Used) Picture.Dispose();
            SetTransitions(Hwnd, true);
        }
    }

    private readonly List<Closing> _closing = new();
    private readonly List<ClosedWindow> _closed = new();

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);

    /// <summary>Windows' own fade when a window closes would show through the pieces.</summary>
    private static void SetTransitions(nint hwnd, bool on)
    {
        int off = on ? 0 : 1;
        DwmSetWindowAttribute(hwnd, 3 /* DWMWA_TRANSITIONS_FORCEDISABLED */, ref off, sizeof(int));
    }

    /// <summary>
    /// The mouse went down on a window's close button: keep its picture and lay it over the
    /// window. If the window then really goes, the picture breaks. A question ("Save changes?")
    /// stays in view: the picture is taken away again a moment after the click.
    /// </summary>
    private void ArmCloseAt(int x, int y)
    {
        if (!EffectOn("shatter")) return;
        nint hwnd = Native.GetAncestor(Native.WindowFromPoint(new Native.POINT(x, y)), Native.GA_ROOT);
        if (hwnd == 0 || !FrameOf(hwnd, out var r)) return;
        float s = ScaleOf(MonitorRect(r));
        bool corner = x > r.Right - 58 * s && y < r.Top + 44 * s && y >= r.Top;
        if (!corner && y > r.Top + 60 * s) return;
        bool button = Native.SendMessageTimeoutW(hwnd, Native.WM_NCHITTEST, 0, Native.MakeLParam(x, y), Native.SMTO_ABORTIFHUNG, 40, out nint hit) != 0 && (int)hit == 20 /* HTCLOSE */;
        // Apps that draw their own title bar don't say where their button is: then the corner counts.
        if (button || corner) ArmClose(hwnd, new Vector2(x, y), byUser: true);
    }

    /// <param name="at">Where it was hit, screen px; the close button's corner if nothing hit it.</param>
    private void ArmClose(nint hwnd, Vector2? at, bool byUser)
    {
        if (!EffectOn("shatter")) return;
        var w = _windows.Windows.FirstOrDefault(x => x.Handle == hwnd);
        if (w is null || IsMini(w) || Native.IsIconic(hwnd) || !FrameOf(hwnd, out var r)) return;
        foreach (var old in _closing.Where(c => c.Hwnd == hwnd).ToList()) { old.Drop(); _closing.Remove(old); }
        var monitor = MonitorRect(r);
        float s = ScaleOf(monitor);
        var seen = new Native.RECT(Math.Max(r.Left, monitor.Left), Math.Max(r.Top, monitor.Top), Math.Min(r.Right, monitor.Right), Math.Min(r.Bottom, monitor.Bottom));
        if (seen.Width < 60 || seen.Height < 40) return;
        EffectPicture? pic = null;
        // Behind other windows the screen shows them, not it: ask the window itself.
        if (Native.GetForegroundWindow() != hwnd && ScreenGrab.Window(hwnd, seen) is { } own) pic = Engine.Fx.Upload(own, seen.Width, seen.Height, seen);
        pic ??= Engine.GrabScreen(seen);
        if (pic is null) return;
        var closed = new ClosedWindow { App = w.App, Monitor = monitor, Scale = s, At = Environment.TickCount64 };
        closed.Placement.length = (uint)Marshal.SizeOf<Native.WINDOWPLACEMENT>();
        Native.GetWindowPlacement(hwnd, ref closed.Placement);
        uint pid = w.ProcessId;
        Task.Run(() => { try { closed.Remember(hwnd, pid); } catch (Exception ex) { Log.Write($"Closing {w.App.Name}: {ex.Message}"); } });
        var hit = (at ?? new Vector2(seen.Right - 24 * s, seen.Top + 16 * s)) - new Vector2(seen.Left, seen.Top);
        long now = Environment.TickCount64;
        var c = new Closing { Hwnd = hwnd, Picture = pic, Rect = seen, Monitor = monitor, Hit = hit, Closed = closed, Until = now + 20000, CoverUntil = now + (byUser ? 5000 : 260) };
        SetTransitions(hwnd, false);
        c.Cover = new Cover(pic, Local(seen, monitor));
        _closing.Add(c);
        Engine.PlayEffect(c.Cover, monitor, s);
        Engine.Commit();
    }

    /// <summary>The button came up: the window has a moment to go before it shows again.</summary>
    private void CloseReleased()
    {
        long t = Environment.TickCount64 + 260;
        foreach (var c in _closing) c.CoverUntil = Math.Min(c.CoverUntil, t);
    }

    private bool WatchClosing()
    {
        if (_closing.Count == 0) return false;
        long now = Environment.TickCount64;
        bool fast = false;
        foreach (var c in _closing.ToArray())
        {
            // Store apps are cloaked first and end later. But so is everything on a virtual desktop
            // one leaves, so that only counts right after the click.
            bool gone = !Native.IsWindow(c.Hwnd) || !Native.IsWindowVisible(c.Hwnd) || (c.Cover is not null && Native.IsCloaked(c.Hwnd));
            if (gone) { _closing.Remove(c); Break(c); continue; }
            if (c.Cover is not null && now > c.CoverUntil) { c.Cover.Lifted = true; c.Cover = null; }
            if (now > c.Until || Native.IsIconic(c.Hwnd)) { _closing.Remove(c); c.Drop(); continue; }
            fast |= c.Cover is not null;
        }
        return fast;
    }

    private void Break(Closing c)
    {
        if (!EffectOn("shatter")) { c.Drop(); return; }
        var at = Local(c.Rect, c.Monitor);
        var flight = ShatterFlight.Make(new(at.X, at.Y), new(at.W, at.H), c.Hit, Local(DockOn(c.Monitor), c.Monitor), c.Monitor.Height, c.Closed.Scale, Environment.TickCount);
        foreach (var older in _closed) older.Forget();
        c.Closed.Flight = flight;
        c.Closed.Picture = c.Picture;
        c.Closed.At = Environment.TickCount64;
        _closed.Add(c.Closed);
        if (_closed.Count > 10) _closed.RemoveAt(0);
        var closed = c.Closed;
        c.Used = true;
        // The picture belongs to the undo from here on; it is let go after a while.
        Engine.PlayEffect(new Shatter(flight, c.Picture) { KeepPicture = true }, c.Monitor, c.Closed.Scale);
        c.Drop();
        WaitFor(() =>
        {
            if (Environment.TickCount64 - closed.At < 60_000 || Engine.FxBusy) return false;
            closed.Forget();
            return true;
        }, 120_000);
        Log.Write($"Shattered {closed.App.Name}");
    }

    /// <summary>Closes a window from the dock, with its picture ready before it goes.</summary>
    public static void CloseWindow(TrackedWindow w)
    {
        try { Current.ArmClose(w.Handle, null, byUser: false); }
        catch (Exception ex) { Log.Write($"Close: {ex.Message}"); }
        w.Close();
    }

    public static bool CanUndoClose => Current._closed.Count > 0;

    /// <summary>The last window that was closed comes back: the pieces rise and join, and the app opens underneath.</summary>
    public static void UndoClose()
    {
        var app = Current;
        if (BossActive) return;
        if (app._closed.Count == 0) { app.Toast(L.T("undo.none")); return; }
        var c = app._closed[^1];
        app._closed.RemoveAt(app._closed.Count - 1);
        var before = app._windows.Windows.Select(w => w.Handle).ToHashSet();
        long placedAt = 0;
        app.WaitFor(() =>
        {
            if (placedAt != 0) return Environment.TickCount64 - placedAt > 400;
            var w = app._windows.Windows.FirstOrDefault(x => !before.Contains(x.Handle) && x.App.Id.Equals(c.App.Id, StringComparison.OrdinalIgnoreCase));
            if (w is null) return false;
            if (c.Placement.length != 0) Native.SetWindowPlacement(w.Handle, ref c.Placement);
            w.Activate();
            placedAt = Environment.TickCount64;
            return false;
        }, 12_000);
        c.Open();
        if (c is { Flight: { } flight, Picture: { } pic } && !app._fullscreen && app.Engine.Ready)
        {
            c.Picture = null;
            app.Engine.PlayEffect(new Rebuild(flight, pic) { Ready = () => placedAt != 0 && Environment.TickCount64 - placedAt > 160 }, c.Monitor, c.Scale);
        }
        Log.Write($"Undo close: {c.App.Name}{(c.Folder is not null ? $" ({c.Folder})" : c.Args.Length > 0 ? $" with {c.Args.Length} argument(s)" : "")}");
    }

    // ------------------------------------------------------------------ throwing

    private WindowThrow? _throw;
    private nint _moveHook;

    private void StartThrowing()
    {
        _throw = new WindowThrow
        {
            Windows = () => _windows.Windows.Where(w => !w.Minimized && !IsMini(w)).Select(w => w.Handle),
            World = h =>
            {
                Native.GetWindowRect(h, out var r);
                var m = MonitorRect(r);
                return (m, DockOn(m), ScaleOf(m));
            },
            Hit = (at, hard, normal) =>
            {
                var m = MonitorRect(new Native.RECT((int)at.X, (int)at.Y, (int)at.X + 1, (int)at.Y + 1));
                float s = ScaleOf(m);
                Engine.PlayEffect(new Impact(at - new Vector2(m.Left, m.Top), normal, hard / (4500 * s)), m, s);
            },
            Smash = (h, at) =>
            {
                if (!EffectOn("shatter")) return;
                ArmClose(h, at, byUser: false);
                // Politely: with unsaved work the app asks, and the window stays.
                Native.PostMessageW(h, Native.WM_CLOSE, 0, 0);
            },
        };
        _moveHook = Native.SetWinEventHook(0x000A /* MOVESIZESTART */, 0x000B /* MOVESIZEEND */, 0, _winEventProc!, 0, 0,
            Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS);
    }

    private void OnMoveSize(bool start, nint hwnd)
    {
        if (_throw is null) return;
        if (start) { if (EffectOn("throw")) _throw.MoveStart(hwnd); }
        else _throw.MoveEnd(hwnd);
    }

    // ------------------------------------------------------------------ stone, and crushing it

    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(nint hwnd);

    private sealed class StoneWindow
    {
        public required nint Hwnd;
        public required uint Pid;
        public required Petrify Effect;
        public required Native.RECT Rect, Monitor;
        public required EffectPicture Picture;
    }
    private StoneWindow? _stone;
    private readonly Dictionary<nint, long> _hungSince = new();
    private long _nextHungCheck;

    /// <summary>
    /// Windows swaps a window that stopped answering for a pale stand-in of its own ("Ghost").
    /// The window in front counts as this one if it is that stand-in.
    /// </summary>
    private static bool InFront(nint hwnd, Native.RECT rect)
    {
        nint fg = Native.GetForegroundWindow();
        if (fg == hwnd) return true;
        return Native.GetClassName(fg) == "Ghost" && FrameOf(fg, out var g) && Math.Abs(g.Left - rect.Left) < 40 && Math.Abs(g.Top - rect.Top) < 40;
    }

    private bool WatchStone()
    {
        long now = Environment.TickCount64;
        if (_stone is { } s)
        {
            if (s.Effect.Ending) { _stone = null; return true; }
            bool alive = Native.IsWindow(s.Hwnd);
            if (!alive) { s.Effect.Finish(Petrify.End.Dies); return true; }
            if (!IsHungAppWindow(s.Hwnd)) { s.Effect.Finish(Petrify.End.Wakes); return true; }
            // Behind something else, or moved: the stone would lie on top of the wrong thing.
            if (!InFront(s.Hwnd, s.Rect)) { s.Effect.Cancelled = true; _stone = null; _hungSince[s.Hwnd] = now + 1500; }
            return true;
        }
        if (now < _nextHungCheck || !EffectOn("stone")) return false;
        _nextHungCheck = now + 500;
        foreach (var gone in _hungSince.Keys.Where(h => !Native.IsWindow(h)).ToList()) _hungSince.Remove(gone);
        foreach (var w in _windows.Windows)
        {
            if (!IsHungAppWindow(w.Handle)) { _hungSince.Remove(w.Handle); continue; }
            if (!_hungSince.TryGetValue(w.Handle, out long since)) { _hungSince[w.Handle] = now; continue; }
            if (now - since < 2500 || !FrameOf(w.Handle, out var r) || !InFront(w.Handle, r) || Native.IsIconic(w.Handle)) continue;
            var monitor = MonitorRect(r);
            r = new Native.RECT(Math.Max(r.Left, monitor.Left), Math.Max(r.Top, monitor.Top), Math.Min(r.Right, monitor.Right), Math.Min(r.Bottom, monitor.Bottom));
            if (Engine.GrabScreen(r) is not { } pic) continue;
            Native.GetCursorPos(out var pt);
            var at = Local(r, monitor);
            var from = new Vector2(Math.Clamp(pt.X - monitor.Left, at.X, at.Right), Math.Clamp(pt.Y - monitor.Top, at.Y, at.Bottom));
            var fx = new Petrify(pic, at, from) { Ground = monitor.Height, Floor = Local(DockOn(monitor), monitor) };
            _stone = new StoneWindow { Hwnd = w.Handle, Pid = w.ProcessId, Effect = fx, Rect = r, Monitor = monitor, Picture = pic };
            Engine.PlayEffect(fx, monitor, ScaleOf(monitor));
            Log.Write($"{w.App.Name} doesn't answer: stone");
            return true;
        }
        return false;
    }

    /// <summary>Ends an app that won't close: the window in front is crushed, and then the process ends.</summary>
    public static void ForceQuit(AppEntry entry)
    {
        var app = Current;
        var wins = app._windows.WindowsOf(entry).ToList();
        if (wins.Count == 0) return;
        foreach (var w in wins) MiniBack(w);
        var pids = wins.Select(w => w.ProcessId).Distinct().ToList();
        void Kill() => AppProcesses.End(entry, pids, () => Elevated(wins[0]));
        var w0 = wins.FirstOrDefault(w => !Native.IsIconic(w.Handle) && (app._windows.IsActive(w) || app._stone?.Hwnd == w.Handle)) ?? wins.FirstOrDefault(w => !Native.IsIconic(w.Handle));
        if (w0 is null || !EffectOn("crush") || !FrameOf(w0.Handle, out var r)) { Kill(); return; }
        bool stone = false;
        if (app._stone is { } st && st.Hwnd == w0.Handle) { st.Effect.Cancelled = true; app._stone = null; stone = true; }
        var monitor = MonitorRect(r);
        r = new Native.RECT(Math.Max(r.Left, monitor.Left), Math.Max(r.Top, monitor.Top), Math.Min(r.Right, monitor.Right), Math.Min(r.Bottom, monitor.Bottom));
        var pic = app._windows.IsActive(w0) || stone ? app.Engine.GrabScreen(r)
            : ScreenGrab.Window(w0.Handle, r) is { } own ? app.Engine.Fx.Upload(own, r.Width, r.Height, r) : app.Engine.GrabScreen(r);
        if (pic is null) { Kill(); return; }
        SetTransitions(w0.Handle, false);
        app.Engine.PlayEffect(new Crush(pic, Local(r, monitor), stone), monitor, ScaleOf(monitor));
        // Its picture is over it now, so the window can go while the picture shakes.
        long at = Environment.TickCount64 + 200;
        app.WaitFor(() => { if (Environment.TickCount64 < at) return false; Kill(); return true; }, 5000);
    }

    // ------------------------------------------------------------------ files

    private RecycleWatch? _recycleWatch;
    private long _ownRecycleUntil, _shredAt;

    /// <summary>A file's thumbnail as a page: a photo fills it, an icon sits on white paper.</summary>
    private static EffectPicture Page(IconImage image)
    {
        bool photo = image.Pixels[3] == 255 && image.Pixels[^1] == 255 && image.Pixels[(image.Width - 1) * 4 + 3] == 255;
        if (photo) return Current.Engine.Fx.Upload(image.Pixels, image.Width, image.Height);
        const int W = 240, H = 312;
        var px = new byte[W * H * 4];
        for (int i = 0; i < px.Length; i += 4) { px[i] = 246; px[i + 1] = 249; px[i + 2] = 250; px[i + 3] = 255; }
        int size = 136, ox = (W - size) / 2, oy = 58;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                int s = (y * image.Height / size * image.Width + x * image.Width / size) * 4, d = ((oy + y) * W + ox + x) * 4, inv = 255 - image.Pixels[s + 3];
                for (int c = 0; c < 3; c++) px[d + c] = (byte)Math.Min(255, image.Pixels[s + c] + px[d + c] * inv / 255);
            }
        for (int l = 0; l < 4; l++)
            for (int y = 0; y < 3; y++)
                for (int x = 28; x < (l == 3 ? 140 : W - 28); x++) { int d = ((226 + l * 17 + y) * W + x) * 4; px[d] = 190; px[d + 1] = 180; px[d + 2] = 175; }
        return Current.Engine.Fx.Upload(px, W, H);
    }

    private void OnRecycled(string path)
    {
        long now = Environment.TickCount64;
        // One page for a whole armful of files.
        if (now < _ownRecycleUntil || now < _shredAt || !EffectOn("shredder")) return;
        _shredAt = now + 3200;
        string source = "thumb:" + path;
        WaitFor(() =>
        {
            if (Icons.Get(source, 256) is not { } img) return false;
            Shred(img);
            return true;
        }, 2500);
    }

    private void Shred(IconImage img)
    {
        var pic = Page(img);
        float s = Scale, h = 196 * s, w = Math.Clamp(h * pic.Width / pic.Height, 90 * s, 300 * s);
        float ground = GroundOf(_monitor);
        float cx = _monitor.Width / 2f, slot = ground - 236 * s;
        Engine.PlayEffect(new Shredder(pic, new RectF(cx - w / 2, slot - h, w, h), _monitor.Height), _monitor, s);
    }

    /// <summary>Files dropped on the bin: a black hole takes them.</summary>
    public static void SwallowFiles(IReadOnlyList<string> paths, Native.POINT hole, Native.POINT from)
    {
        var app = Current;
        app._ownRecycleUntil = Environment.TickCount64 + 6000;
        if (!EffectOn("hole")) { Status.Recycle(paths); return; }
        var some = paths.Take(3).ToList();
        void Go()
        {
            var files = new List<(EffectPicture, RectF)>();
            float s = app.Scale;
            var m = app._monitor;
            for (int i = 0; i < some.Count; i++)
            {
                if (Icons.Get("thumb:" + some[i], 256) is not { } img) continue;
                var pic = Page(img);
                float h = 128 * s, w = Math.Clamp(h * pic.Width / pic.Height, 60 * s, 200 * s);
                files.Add((pic, new RectF(from.X - m.Left - w / 2 - (90 - i * 34) * s, from.Y - m.Top - h - (190 + i * 26) * s, w, h)));
            }
            app.PlayOverDock(new BlackHole(new Vector2(hole.X - m.Left, hole.Y - m.Top), files));
            Status.Recycle(paths);
        }
        long give = Environment.TickCount64 + 450; // the pictures have to be read before the files move
        app.WaitFor(() =>
        {
            if (Environment.TickCount64 < give && some.Any(p => Icons.Get("thumb:" + p, 256) is null)) return false;
            Go();
            return true;
        }, 3000);
    }

    /// <summary>The bin was emptied from the dock.</summary>
    public static void PressBin()
    {
        var app = Current;
        if (!EffectOn("compactor")) return;
        var m = app._monitor;
        float s = app.Scale;
        var floor = app.FloorOf(m);
        app.Engine.PlayEffect(new Compactor(new Vector2(m.Width / 2f, floor.Y - 235 * s), floor, m.Width), m, s);
    }

    // ------------------------------------------------------------------ the dock

    /// <summary>An app was added to the dock: it is stamped into place.</summary>
    private void StampOn(AppEntry entry)
    {
        if (!EffectOn("stamp")) return;
        long at = Environment.TickCount64 + 420; // once the dock has made room
        WaitFor(() =>
        {
            var img = Icons.Get(entry.IconSource, 128);
            if (Environment.TickCount64 < at || img is null || !_dockView.IconScreenRect(entry, out var r)) return false;
            Engine.PlayEffect(new Stamp(Engine.Fx.Upload(img.Pixels, img.Width, img.Height), Local(r, _monitor)), _monitor, Scale);
            long hit = Environment.TickCount64 + (long)(Stamp.Hit * 1000);
            WaitFor(() => { if (Environment.TickCount64 < hit) return false; _dockView.Receive(entry); return true; }, 2000);
            return true;
        }, 3000);
    }

    /// <summary>Starts an app's uninstaller and waits to see it go; then its icon turns to dust.</summary>
    public static void Uninstall(AppEntry entry)
    {
        var app = Current;
        Icons.Get(entry.IconSource, 128); // while there still is one
        Uninstaller.Start(entry);
        long next = Environment.TickCount64 + 3000;
        Task<bool>? check = null;
        app.WaitFor(() =>
        {
            if (check is { IsCompleted: true })
            {
                bool gone = check.IsCompletedSuccessfully && check.Result;
                check = null;
                next = Environment.TickCount64 + 2000;
                if (gone) { app.TurnToDust(entry); return true; }
            }
            if (check is null && Environment.TickCount64 >= next) check = Task.Run(() => Uninstaller.Gone(entry));
            return false;
        }, 15 * 60_000);
    }

    private void TurnToDust(AppEntry entry)
    {
        Log.Write($"{entry.Name} is uninstalled");
        if (EffectOn("dust") && Icons.Get(entry.IconSource, 128) is { } img && _dockView.IconScreenRect(entry, out var r))
        {
            Engine.PlayEffect(new Dust(Engine.Fx.Upload(img.Pixels, img.Width, img.Height), Local(r, _monitor)), _monitor, Scale);
        }
        Unpin(entry);
        _catalog.LoadAsync(() => Native.PostMessageW(_hwnd, WM_CATALOG_LOADED, 0, 0));
    }

    // ------------------------------------------------------------------ the whole screen

    public enum Power { Lock, Restart, ShutDown }

    /// <summary>Locks, restarts or shuts down, with what belongs to it first.</summary>
    public static void PowerOff(Power how)
    {
        var app = Current;
        ClosePopups();
        void Do()
        {
            switch (how)
            {
                case Power.Lock: SystemStatus.Lock(); break;
                case Power.Restart: SystemStatus.Restart(); break;
                default: SystemStatus.ShutDown(); break;
            }
        }
        if (!EffectOn(how == Power.Lock ? "lockdown" : "shutdown") || !app.PlayWholeScreen(() => how == Power.Lock ? new Lockdown() : new Drain { Hold = true })) { Do(); return; }
        long at = Environment.TickCount64 + (long)((how == Power.Lock ? Lockdown.Slam + 1.25f : 3.3f) * 1000);
        app.WaitFor(() => { if (Environment.TickCount64 < at) return false; Do(); return true; }, 8000);
    }

    /// <summary>Plays something on every monitor that needs them exactly as they look, docks included.</summary>
    private bool PlayWholeScreen(Func<Effect> make)
    {
        // All the pictures first: the first overlay going up must not be in the next one.
        var screens = new List<(Native.RECT Rect, byte[] Pixels)>();
        foreach (nint m in Monitors())
        {
            var rect = Native.GetMonitorInfo(m).rcMonitor;
            try { if (Engine.ScreenPixels(rect) is { } px) screens.Add((rect, px)); }
            catch (Exception ex) { Log.Write($"Screen picture: {ex.Message}"); }
        }
        bool any = false;
        foreach (var (rect, px) in screens) any |= Engine.PlayEffect(make(), rect, ScaleOf(rect), px);
        if (screens.Count > 1) Log.Write($"Playing on {screens.Count} monitors");
        return any;
    }

    /// <summary>For what bends the dock too, which the live picture of the desktop leaves out.</summary>
    private void PlayOverDock(Effect e)
    {
        byte[]? px = null;
        try { px = Engine.ScreenPixels(_monitor); } catch (Exception ex) { Log.Write($"Screen picture: {ex.Message}"); }
        Engine.PlayEffect(e, _monitor, Scale, px);
    }

    // ------------------------------------------------------------------ trying them out

    /// <summary>Shows an effect without doing anything to files, apps or the PC.</summary>
    public static bool Demo(string key)
    {
        var app = Current;
        if (app._fullscreen || !app.Engine.Ready) return false;
        ClosePopups();
        var m = app._monitor;
        float s = app.Scale;
        float ground = app.GroundOf(m);
        var pinned = Settings.Pinned.Select(Catalog.FindById).OfType<AppEntry>().FirstOrDefault(a => app._dockView.IconScreenRect(a, out _));
        IconImage? icon = pinned is null ? null : Icons.Get(pinned.IconSource, 128);
        switch (key)
        {
            case "hole" when icon is not null:
                app.PlayOverDock(new BlackHole(new Vector2(m.Width / 2f, ground - 150 * s), [(Page(icon), new RectF(m.Width / 2f - 330 * s, ground - 480 * s, 100 * s, 130 * s))]));
                break;
            case "shredder" when icon is not null: app.Shred(icon); return true;
            case "compactor":
                app.Engine.PlayEffect(new Compactor(new Vector2(m.Width / 2f, ground - 235 * s), app.FloorOf(m), m.Width), m, s);
                break;
            case "stamp" when icon is not null && app._dockView.IconScreenRect(pinned!, out var r):
                app.Engine.PlayEffect(new Stamp(app.Engine.Fx.Upload(icon.Pixels, icon.Width, icon.Height), Local(r, m)), m, s);
                break;
            case "dust" when icon is not null && app._dockView.IconScreenRect(pinned!, out var r2):
                app.Engine.PlayEffect(new Dust(app.Engine.Fx.Upload(icon.Pixels, icon.Width, icon.Height), Local(r2, m)), m, s);
                break;
            case "lockdown": app.PlayWholeScreen(() => new Lockdown()); break;
            case "shutdown": app.PlayWholeScreen(() => new Drain()); break;
            default: return false;
        }
        return true;
    }

    /// <summary>For tools/try.ps1: the things that otherwise take a menu or dragging files.</summary>
    private void TryOut(int what)
    {
        var front = _windows.Windows.FirstOrDefault(_windows.IsActive)?.App;
        string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "try.txt");
        int middle = (_monitor.Left + _monitor.Right) / 2;
        switch (what)
        {
            case 101 when front is not null: ForceQuit(front); break;
            case 102: SendToPhone([file], middle); break;
            case 103 when front is not null: Pin(front); break;
            case 104: SwallowFiles([file], new Native.POINT(middle, _monitor.Top + (int)(GroundOf(_monitor) - 104 * Scale)), new Native.POINT(middle, _monitor.Bottom - 60)); break;
        }
    }

    /// <summary>For tools/try.ps1: opens the extras.</summary>
    private void TryExtra(int what)
    {
        if (!_tracing) return;
        switch (what)
        {
            case 106: OpenExtras(); break;
            case 107: OpenModes(); break;
            case 108: OpenClipboard(); break;
            case 109: TogglePlayer(); break;
            case 110: Countdowns.Start(12); break;
            case 111: Toasts.New.Enqueue(new Toasts.Note(0, "Mail", "", "Ann", "Are we still on for tonight? I can be there at eight.")); break;
            case 112: TogglePopup(_control, DockMiddle); break;
            case 113: _status.PretendSong(); break;
            case 114: ModeSwitch.Toggle(ModeSwitch.All[0]); break;
            case 115: TogglePopup(_volume, DockMiddle); break;
        }
    }

    /// <summary>Which effects can be shown any time; the others need a window to happen to.</summary>
    public static bool CanDemo(string key) => key is "hole" or "shredder" or "compactor" or "stamp" or "dust" or "lockdown" or "shutdown";
}
