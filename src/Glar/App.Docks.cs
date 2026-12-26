using System.Numerics;
using System.Runtime.InteropServices;

namespace Glar;

internal enum Edge { Bottom, Top, Left, Right }

/// <summary>One dock, on one monitor.</summary>
internal sealed class DockSlot
{
    public nint Monitor;
    public Native.RECT Rect;
    public float Scale = 1;
    public GlassPanel Panel = null!;
    public DockView View = null!;
    public DropTarget? Drop;

    public bool Fullscreen, Maximized, Revealed;
    public int FullscreenVotes, MaximizedVotes;
    public long RevealLeaveAt;
    /// <summary>What makes it think a fullscreen app is there, for the log.</summary>
    public string Why = "";
}

/// <summary>The docks: one that follows the mouse or stays on the main monitor, or one on every monitor.</summary>
internal sealed partial class App
{
    // The first is always there. Popups, tooltips and everything else that belongs to "the dock"
    // go with the one in use, which is the one the pointer was on last.
    private readonly List<DockSlot> _docks = [new DockSlot()];
    private DockSlot _at;
    private DockSlot _dropDock;

    private static float ScaleOf(nint monitor)
    {
        try
        {
            if (GetDpiForMonitor(monitor, 0, out uint dx, out _) == 0 && dx > 0) return dx / 96f;
        }
        catch (Exception ex)
        {
            Log.Write($"DPI query failed: {ex.Message}");
        }
        return 1;
    }

    /// <summary>Pixels per DIP on the monitor with this rectangle.</summary>
    private static float ScaleOf(Native.RECT monitor) => ScaleOf(Native.MonitorFromPoint(
        new Native.POINT((monitor.Left + monitor.Right) / 2, (monitor.Top + monitor.Bottom) / 2), Native.MONITOR_DEFAULTTONEAREST));

    /// <summary>Finds the first dock's monitor, and how large it is now.</summary>
    private void UpdateMonitor()
    {
        var home = _docks[0];
        nint primary = Native.MonitorFromPoint(new Native.POINT(0, 0), Native.MONITOR_DEFAULTTOPRIMARY);
        nint hmon = home.Monitor;
        Native.MONITORINFO mi = default;
        // The monitor the dock was moved to, if it is still there; otherwise the main one.
        if (hmon == 0 || _settings.DockMonitor != "follow" || !Native.TryGetMonitorInfo(hmon, out mi))
        {
            hmon = primary;
            mi = Native.GetMonitorInfo(primary);
        }
        home.Monitor = hmon;
        home.Rect = mi.rcMonitor;
        home.Scale = ScaleOf(hmon);
        Engine.TargetMonitor = home.Rect;
        _monitorsSeen = MonitorsNow();
    }

    /// <summary>Makes and removes docks until every monitor that should have one does.</summary>
    private void SyncDocks()
    {
        var home = _docks[0];
        if (home.Panel is null) MakeDock(home);
        var want = _settings.DockMonitor == "all" ? Monitors().Where(m => m != home.Monitor).ToList() : [];
        foreach (var d in _docks.Skip(1).Where(d => !want.Contains(d.Monitor)).ToList())
        {
            if (_at == d) UseDock(home);
            _docks.Remove(d);
            if (d.Drop is not null) DropTarget.Unregister(d.Panel.InputHandle);
            Engine.Unregister(d.Panel);
            _panels.Remove(d.Panel);
            d.Panel.Dispose();
        }
        foreach (nint m in want)
        {
            var d = _docks.FirstOrDefault(x => x.Monitor == m);
            if (d is null)
            {
                d = new DockSlot { Monitor = m };
                _docks.Add(d);
            }
            d.Rect = Native.GetMonitorInfo(m).rcMonitor;
            d.Scale = ScaleOf(m);
            if (d.Panel is null) MakeDock(d);
        }
        foreach (var d in _docks) d.Panel.Scale = d.Scale;
        Engine.WatchAll = _docks.Count > 1;
        Engine.SetQuiet(_docks.Where(d => d.Fullscreen).Select(d => d.Rect));
        if (_docks.Count > 1) Log.Write("Docks on " + string.Join(", ", _docks.Select(d => $"{d.Rect} at {d.Scale * 100:0} %")));
    }

    private void MakeDock(DockSlot d)
    {
        d.View = new DockView();
        d.Panel = Add(d.View, "Dock", false);
        d.Panel.Scale = d.Scale;
        // Drop files on a dock app to open them with it, or on the dock to pin them.
        if (!CrashReport.SafeMode) d.Drop = DropTarget.Register(d.Panel.InputHandle, d.View);
    }

    private static List<nint> Monitors()
    {
        var list = new List<nint>();
        Native.EnumDisplayMonitors(0, 0, (nint m, nint _, ref Native.RECT _, nint _) => { list.Add(m); return true; }, 0);
        return list;
    }

    /// <summary>The edge of the screen the docks are at.</summary>
    public static Edge Edge => Current._settings.DockEdge switch { "top" => Edge.Top, "left" => Edge.Left, "right" => Edge.Right, _ => Edge.Bottom };

    /// <summary>How many pixels a point is from the docks' edge of this monitor.</summary>
    private static int FromEdge(Native.RECT m, Native.POINT p) => Edge switch
    {
        Edge.Top => p.Y - m.Top,
        Edge.Left => p.X - m.Left,
        Edge.Right => m.Right - 1 - p.X,
        _ => m.Bottom - 1 - p.Y,
    };

    /// <summary>The dock's place in screen pixels, down to the edge of the screen, with some room (DIPs) at its ends and beside it.</summary>
    private static Native.RECT ZoneOf(DockSlot d, float ends, float beside)
    {
        var g = d.Panel.Glass;
        var b = d.Panel.Bounds;
        float s = d.Scale;
        var r = new Native.RECT(b.Left + (int)(g.X * s), b.Top + (int)(g.Y * s), b.Left + (int)(g.Right * s), b.Top + (int)(g.Bottom * s));
        int e = (int)(ends * s), o = (int)(beside * s);
        return Edge switch
        {
            Edge.Top => new(r.Left - e, d.Rect.Top, r.Right + e, r.Bottom + o),
            Edge.Left => new(d.Rect.Left, r.Top - e, r.Right + o, r.Bottom + e),
            Edge.Right => new(r.Left - o, r.Top - e, d.Rect.Right, r.Bottom + e),
            _ => new(r.Left - e, r.Top - o, r.Right + e, d.Rect.Bottom),
        };
    }

    /// <summary>Each dock's window spans its edge of the monitor; the glass inside it sizes itself.</summary>
    private void LayoutDock()
    {
        foreach (var d in _docks)
        {
            int h = (int)Math.Ceiling(DockView.WindowDepth * d.Scale);
            var m = d.Rect;
            float w = m.Width / d.Scale, t = m.Height / d.Scale;
            var (at, from) = Edge switch
            {
                Edge.Top => (new Native.RECT(m.Left, m.Top, m.Right, m.Top + h), new Vector2(w / 2, 0)),
                Edge.Left => (new Native.RECT(m.Left, m.Top, m.Left + h, m.Bottom), new Vector2(0, t / 2)),
                Edge.Right => (new Native.RECT(m.Right - h, m.Top, m.Right, m.Bottom), new Vector2(DockView.WindowDepth, t / 2)),
                _ => (new Native.RECT(m.Left, m.Bottom - h, m.Right, m.Bottom), new Vector2(w / 2, DockView.WindowDepth)),
            };
            d.Panel.SetBounds(at);
            d.Panel.ZoomOrigin = from;
        }
    }

    /// <summary>Above every other always-on-top window, the boss key's spreadsheets included.</summary>
    public static void RaiseDocks()
    {
        foreach (var d in Current._docks) if (d.Panel.Wanted) d.Panel.Raise();
    }

    // ------------------------------------------------------------------ which one

    /// <summary>From here on this is "the dock": popups open above it.</summary>
    private void UseDock(DockSlot d)
    {
        if (d == _at) return;
        if (_tooltip is not null) ClosePopups();
        _at = d;
    }

    /// <summary>The pointer is on one of the panels. A dock is taken into use then, but moving across one doesn't close what is open above another.</summary>
    public static void PointerOn(GlassPanel panel, bool pressed)
    {
        var app = Current;
        if (panel == app._at.Panel || panel.View is not DockView || app._docks.FirstOrDefault(d => d.Panel == panel) is not { } d) return;
        if (pressed || app._stack.Count == 0 || app._previewByHover) app.UseDock(d);
    }

    /// <summary>The dock on the monitor the pointer is on, or the one in use if there is none to see there.</summary>
    private DockSlot DockAtPointer()
    {
        if (_docks.Count == 1 || !Native.GetCursorPos(out var pt)) return _at;
        return _docks.FirstOrDefault(d => !d.Fullscreen && d.Rect.Contains(pt.X, pt.Y)) ?? _at;
    }

    /// <summary>The dock a window belongs to: the one on its monitor, or the one in use.</summary>
    private DockSlot DockFor(nint hwnd)
    {
        if (_docks.Count == 1) return _at;
        // A minimised window has no place on screen; the one it goes back to is what counts.
        nint m = Native.IsIconic(hwnd) && WindowRestoreRect(hwnd, out var r)
            ? Native.MonitorFromPoint(new Native.POINT((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2), Native.MONITOR_DEFAULTTONEAREST)
            : Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
        return _docks.FirstOrDefault(d => d.Monitor == m && !d.Fullscreen) ?? _at;
    }

    private static bool FullscreenAt(nint monitor)
    {
        var probe = new DockSlot { Monitor = monitor, Rect = Native.GetMonitorInfo(monitor).rcMonitor };
        return DetectFullscreen(probe);
    }

    // ------------------------------------------------------------------ monitors that come, go and wake up

    private string _monitorsSeen = "";
    private long _settleAt, _nextMonitorCheck;

    private static string MonitorsNow() => string.Join(";", Monitors().Select(m => $"{m}:{Native.GetMonitorInfo(m).rcMonitor}@{ScaleOf(m)}"));

    /// <summary>Looks again once the monitors have settled: right after a change or waking up Windows still reports sizes on their way.</summary>
    private void SettleSoon(int ms)
    {
        _settleAt = Environment.TickCount64 + ms;
        _nextMonitorCheck = Math.Min(_nextMonitorCheck, _settleAt);
    }

    private void CheckMonitors(long t)
    {
        if (t < _nextMonitorCheck) return;
        _nextMonitorCheck = t + 2000;
        if (_settleAt != 0 && t < _settleAt) { _nextMonitorCheck = _settleAt; return; }
        _settleAt = 0;
        string now = MonitorsNow();
        if (now.Length == 0) return; // all of them asleep
        if (now != _monitorsSeen)
        {
            Log.Write("The monitors are different now");
            OnMonitorsChanged();
            SettleSoon(1500);
            return;
        }
        foreach (var d in _docks) if (!d.Fullscreen) d.Panel.KeepInPlace();
    }

    // ------------------------------------------------------------------ the colour behind the glass

    /// <summary>Any colour, from Windows' own dialog; the settings come back afterwards.</summary>
    public static void PickGlassColor()
    {
        ClosePopups();
        ColorPicker.Ask(Settings.GlassColor, picked => Post(() =>
        {
            if (picked is not null)
            {
                Settings.GlassColor = picked;
                ApplySettings();
                SaveSettings();
            }
            OpenSettings();
        }));
    }

    // ------------------------------------------------------------------ screenshots

    private long _shotUntil;
    private volatile bool _shotAsked;

    /// <summary>
    /// A screenshot key went down (on the hook's thread, before anyone else hears of it): the
    /// panels become visible to it, and the glass stands still until it is over.
    /// </summary>
    private void OnScreenshotKey()
    {
        if (!_settings.InScreenshots || Engine.StreamingMode || _fullscreen) return;
        Engine.Held = true;
        GlassPanel.SeenByCapture = true;
        foreach (var p in _seenList) p.ApplySeen();
        _shotAsked = true;
        Native.DwmFlush(); // and on screen that way, before the key is passed on
    }

    /// <summary>The panels as the hook's thread sees them.</summary>
    private volatile GlassPanel[] _seenList = [];

    private void WatchScreenshot(long t)
    {
        if (_seenList.Length != _panels.Count || !_seenList.SequenceEqual(_panels)) _seenList = _panels.ToArray();
        if (_shotAsked)
        {
            _shotAsked = false;
            _shotUntil = t + 1500;
            Log.Write("Screenshot: visible for a moment");
        }
        if (_shotUntil == 0) return;
        if (SnippingNow()) _shotUntil = Math.Max(_shotUntil, t + 700);
        if (t < _shotUntil) return;
        if (GlassPanel.SeenByCapture)
        {
            GlassPanel.SeenByCapture = false;
            foreach (var p in _panels) p.ApplySeen();
            _shotUntil = t + 150; // a moment for it to take effect: the next picture must not have the glass in it
            return;
        }
        _shotUntil = 0;
        Engine.Held = false;
        MarkAllDirty();
    }

    private nint _snipWindow;
    private bool _snipping;

    /// <summary>Is Windows' own snipping tool in front?</summary>
    private bool SnippingNow()
    {
        nint fg = Native.GetForegroundWindow();
        if (fg == _snipWindow) return _snipping;
        _snipWindow = fg;
        string exe = fg == 0 ? "" : Path.GetFileName(Native.GetProcessPath(GetPid(fg)) ?? "");
        return _snipping = exe.Equals("SnippingTool.exe", StringComparison.OrdinalIgnoreCase) || exe.Equals("ScreenClippingHost.exe", StringComparison.OrdinalIgnoreCase);
    }
}
