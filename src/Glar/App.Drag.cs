using System.Numerics;
using System.Runtime.InteropServices;

namespace Glar;

/// <summary>Dragging an app from the launcher onto the dock, and keeping the dock alive during file drags.</summary>
internal sealed partial class App
{
    private DropPayload? _appDrag;
    private DragGhost? _ghost;
    private bool _appDragOver;

    public static bool DraggingApp => Current._appDrag is not null;

    public static void BeginAppDrag(AppEntry app)
    {
        var a = Current;
        a.EndAppDrag(false);
        int size = (int)(52 * a.Scale);
        // In the sizes the launcher shows them, which are loaded already.
        IconImage? Loaded(int dip) => Icons.Get(app.IconSource, (int)(MathF.Ceiling(dip * a.Scale / 16f) * 16));
        a._appDrag = new DropPayload([], [], app);
        a._ghost = new DragGhost(Loaded(48) ?? Loaded(32), size, GlassPanel.SeenByCapture);
        MoveAppDrag();
    }

    public static void MoveAppDrag()
    {
        var a = Current;
        if (a._appDrag is null || !Native.GetCursorPos(out var pt)) return;
        a._ghost?.MoveTo(pt);
        var dock = a.DockOn(a._monitor);
        bool over = dock.W > 0 && dock.Inflate(10 * a.Scale, 16 * a.Scale).Contains(new Vector2(pt.X, pt.Y));
        if (over && dock.W > 0) pt = Into(dock, pt);
        if (over && !a._appDragOver) a._dockView.DragEnter(a._appDrag, pt, 0);
        else if (over) a._dockView.DragOver(pt, 0);
        else if (a._appDragOver) a._dockView.DragLeave();
        a._appDragOver = over;
    }

    /// <summary>A point close to the dock counts as on it.</summary>
    private static Native.POINT Into(RectF dock, Native.POINT p) =>
        new((int)Math.Clamp(p.X, dock.X + 1, dock.Right - 1), (int)Math.Clamp(p.Y, dock.Y + 1, dock.Bottom - 1));

    public static void DropApp()
    {
        MoveAppDrag();
        Current.EndAppDrag(true);
    }

    public static void CancelAppDrag() => Current.EndAppDrag(false);

    private void EndAppDrag(bool drop)
    {
        if (_appDrag is not { } what) return;
        bool over = _appDragOver;
        _appDrag = null;
        _appDragOver = false;
        _ghost?.Dispose();
        _ghost = null;
        if (!over || !Native.GetCursorPos(out var pt)) return;
        var dock = DockOn(_monitor);
        pt = Into(dock, pt);
        if (drop) _dockView.Drop(what, pt, 0);
        else _dockView.DragLeave();
    }

    /// <summary>The button came up somewhere we didn't hear about it.</summary>
    private void WatchAppDrag()
    {
        if (_appDrag is not null && Native.GetKeyState(0x01) >= 0) EndAppDrag(false);
    }

    private delegate void TimerProc(nint hwnd, uint msg, nint id, uint time);
    [DllImport("user32.dll", EntryPoint = "SetTimer")] private static extern nint StartTimer(nint hwnd, nint id, uint ms, TimerProc proc);
    [DllImport("user32.dll")] private static extern bool KillTimer(nint hwnd, nint id);

    /// <summary>Windows runs file drags in a loop of its own; this keeps the glass moving meanwhile.</summary>
    public static uint WhileDragging(Func<uint> drag)
    {
        bool busy = false;
        long last = Environment.TickCount64;
        TimerProc tick = (_, _, _, _) =>
        {
            if (busy) return;
            busy = true;
            long now = Environment.TickCount64;
            try { Current.Pass(Math.Clamp((now - last) / 1000f, 0, 0.05f)); }
            finally { last = now; busy = false; }
        };
        nint id = StartTimer(0, 0, 15, tick);
        try { return drag(); }
        finally
        {
            KillTimer(0, id);
            GC.KeepAlive(tick);
        }
    }
}
