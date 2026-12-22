using System.Runtime.InteropServices;
using System.Text.Json;

namespace Glar;

/// <summary>Where a window was before it was moved out of sight, and how to recognise it again.</summary>
internal sealed class ParkedWindow
{
    public long Handle { get; set; }
    public uint ProcessId { get; set; }
    public string Class { get; set; } = "";
    /// <summary>The window as it was on screen, in pixels.</summary>
    public int Left { get; set; }
    public int Top { get; set; }
    public int Right { get; set; }
    public int Bottom { get; set; }
    /// <summary>For a maximised window: the place and size it returns to when it is no longer maximised.</summary>
    public bool Maximized { get; set; }
    public int NormalLeft { get; set; }
    public int NormalTop { get; set; }
    public int NormalRight { get; set; }
    public int NormalBottom { get; set; }
    public bool Topmost { get; set; }
}

/// <summary>
/// Moves windows off the screen while a mini window stands in for them, and back.
///
/// Off the screen, not minimised: Windows stops drawing minimised windows. One pixel of the
/// window's invisible border stays in a corner of the screen, and the window goes above the
/// others there, because browsers check whether they can be seen and stop their videos when
/// they can't.
///
/// Every place is written to mini.json before its window moves, so whatever happens to Glar,
/// the watchdog or the next start brings the windows back (see <see cref="Rescue"/>).
/// </summary>
internal static class Parking
{
    private static string StateFile => Path.Combine(AppPaths.Folder, "mini.json");

    private static readonly List<ParkedWindow> Parked = new();

    /// <summary>Moves a window away. Null when it can't be moved; it is then where it was.</summary>
    public static ParkedWindow? Park(nint hwnd)
    {
        if (!Native.IsWindow(hwnd) || Native.IsIconic(hwnd) || IsHungAppWindow(hwnd) || !Native.GetWindowRect(hwnd, out var r)) return null;
        var wp = new Native.WINDOWPLACEMENT { length = (uint)Marshal.SizeOf<Native.WINDOWPLACEMENT>() };
        if (!Native.GetWindowPlacement(hwnd, ref wp)) return null;
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        var n = wp.rcNormalPosition;
        // An old note that couldn't be settled still knows the right place; the window may not be in it.
        var p = Parked.Find(x => x.Handle == hwnd && x.ProcessId == pid);
        if (p is not null) Parked.Remove(p);
        p ??= new ParkedWindow
        {
            Handle = hwnd,
            ProcessId = pid,
            Class = Native.GetClassName(hwnd),
            Left = r.Left, Top = r.Top, Right = r.Right, Bottom = r.Bottom,
            Maximized = Native.IsZoomed(hwnd),
            NormalLeft = n.Left, NormalTop = n.Top, NormalRight = n.Right, NormalBottom = n.Bottom,
            Topmost = (Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE) & Native.WS_EX_TOPMOST) != 0,
        };
        Parked.Add(p);
        if (!Save()) // no note, no move
        {
            Parked.Remove(p);
            return null;
        }
        bool moved = MoveAway(p), away = IsAway(p);
        if (moved && away) return p;
        if (!moved && !away && Native.IsZoomed(hwnd) == p.Maximized)
        {
            Parked.Remove(p); // Windows refused: nothing happened to it
            Save();
        }
        else Return(p);
        return null;
    }

    /// <summary>Moves the window to its parking spot (again).</summary>
    public static bool MoveAway(ParkedWindow p)
    {
        nint h = (nint)p.Handle;
        if (IsHungAppWindow(h)) return false;
        int w = p.Right - p.Left, t = p.Bottom - p.Top;
        var spot = Spot(new Native.RECT(p.Left, p.Top, p.Right, p.Bottom));
        if (Native.IsZoomed(h))
        {
            // A maximised window is tied to its monitor, so it stops being maximised, at the same
            // size. Going straight to the new place keeps it from flashing at its smaller size.
            var wp = new Native.WINDOWPLACEMENT
            {
                length = (uint)Marshal.SizeOf<Native.WINDOWPLACEMENT>(),
                showCmd = Native.SW_SHOWNOACTIVATE,
                ptMinPosition = new Native.POINT(-1, -1),
                ptMaxPosition = new Native.POINT(-1, -1),
                rcNormalPosition = new Native.RECT(spot.X, spot.Y, spot.X + w, spot.Y + t),
            };
            if (!SetWindowPlacement(h, ref wp)) return false;
        }
        return Native.SetWindowPos(h, Native.HWND_TOPMOST, spot.X, spot.Y, w, t, Native.SWP_NOACTIVATE);
    }

    /// <summary>Is the window (still) out of sight? A minimised one counts as away too.</summary>
    public static bool IsAway(ParkedWindow p) =>
        Native.IsIconic((nint)p.Handle) || !Native.GetWindowRect((nint)p.Handle, out var r) || !Visible(r, 12, 12);

    /// <summary>
    /// Puts the window back exactly where it was, maximised if it was. A window that was
    /// minimised meanwhile stays minimised and comes back to the right place later.
    /// </summary>
    public static bool Return(ParkedWindow p)
    {
        bool ok = PutBack(p);
        if (!ok) Log.Write($"Could not put a window back ({p.Class}): trying again at the next start");
        if (ok) Parked.Remove(p);
        Save();
        return ok;
    }

    /// <summary>Takes the window's note away without touching it: it is gone, or was moved by someone else.</summary>
    public static void Forget(ParkedWindow p)
    {
        nint h = (nint)p.Handle;
        if (!p.Topmost && Native.IsWindow(h))
            Native.SetWindowPos(h, HWND_NOTOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
        Parked.Remove(p);
        Save();
    }

    private static bool PutBack(ParkedWindow p)
    {
        nint h = (nint)p.Handle;
        if (!Native.IsWindow(h)) return true;
        bool hung = IsHungAppWindow(h); // then only leave the request with it: waiting would hang Glar too
        nint layer = p.Topmost ? Native.HWND_TOPMOST : HWND_NOTOPMOST;
        uint flags = Native.SWP_NOACTIVATE | (hung ? SWP_ASYNCWINDOWPOS : 0);
        var normal = p.Maximized
            ? new Native.RECT(p.NormalLeft, p.NormalTop, p.NormalRight, p.NormalBottom)
            : new Native.RECT(p.Left, p.Top, p.Right, p.Bottom);
        var wp = new Native.WINDOWPLACEMENT
        {
            length = (uint)Marshal.SizeOf<Native.WINDOWPLACEMENT>(),
            flags = hung ? WPF_ASYNCWINDOWPLACEMENT : 0,
            ptMinPosition = new Native.POINT(-1, -1),
            ptMaxPosition = new Native.POINT(-1, -1),
            rcNormalPosition = normal,
        };
        if (Native.IsIconic(h))
        {
            wp.showCmd = SW_SHOWMINNOACTIVE;
            if (p.Maximized) wp.flags |= Native.WPF_RESTORETOMAXIMIZED;
            Native.SetWindowPos(h, layer, 0, 0, 0, 0, flags | Native.SWP_NOMOVE | Native.SWP_NOSIZE);
            return SetWindowPlacement(h, ref wp);
        }
        if (!Native.SetWindowPos(h, layer, p.Left, p.Top, p.Right - p.Left, p.Bottom - p.Top, flags)) return !Native.IsWindow(h);
        // Moving between monitors of different scaling, a window may resize itself on arrival.
        if (!hung && Native.GetWindowRect(h, out var now) && (now.Width != p.Right - p.Left || now.Height != p.Bottom - p.Top))
            Native.SetWindowPos(h, 0, p.Left, p.Top, p.Right - p.Left, p.Bottom - p.Top, flags | Native.SWP_NOZORDER);
        if (p.Maximized && Native.IsWindowVisible(h)) // (this would show a window its app has hidden)
        {
            wp.showCmd = SW_SHOWMAXIMIZED;
            SetWindowPlacement(h, ref wp);
        }
        // Its monitor may be gone: then the main one, where the title bar can be reached.
        if (!hung && Native.GetWindowRect(h, out now) && !Visible(new Native.RECT(now.Left, now.Top, now.Right, Math.Min(now.Bottom, now.Top + 60)), 100, 24))
        {
            var work = Native.PrimaryMonitor().rcWork;
            Native.SetWindowPos(h, 0, work.Left + 40, work.Top + 40, Math.Min(now.Width, work.Width - 80), Math.Min(now.Height, work.Height - 80), flags | Native.SWP_NOZORDER);
        }
        return true;
    }

    // ------------------------------------------------------------------ after a crash

    /// <summary>Brings back every window noted in mini.json. For when no running Glar looks after them.</summary>
    public static void Rescue()
    {
        try
        {
            if (!File.Exists(StateFile)) return;
            var left = JsonSerializer.Deserialize<List<ParkedWindow>>(File.ReadAllText(StateFile), Json.Options) ?? new();
            Parked.Clear();
            foreach (var p in left)
            {
                nint h = (nint)p.Handle;
                Native.GetWindowThreadProcessId(h, out uint pid);
                // Windows reuses handles: only touch the same window, and only if it is still away.
                if (!Native.IsWindow(h) || pid != p.ProcessId || Native.GetClassName(h) != p.Class) continue;
                if (!IsAway(p) || PutBack(p)) { Log.Write($"Brought a window back ({p.Class})"); continue; }
                Parked.Add(p);
            }
            Save();
        }
        catch (Exception ex)
        {
            Log.Write($"Could not bring the mini windows back: {ex.Message}");
        }
    }

    private static bool Save()
    {
        try
        {
            if (Parked.Count == 0)
            {
                File.Delete(StateFile);
                return true;
            }
            Directory.CreateDirectory(AppPaths.Folder);
            string tmp = StateFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Parked, Json.Options));
            File.Move(tmp, StateFile, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            Log.Write($"Could not save {StateFile}: {ex.Message}");
            return false;
        }
    }

    // ------------------------------------------------------------------ geometry

    public static List<Native.RECT> Monitors()
    {
        var list = new List<Native.RECT>();
        Native.EnumDisplayMonitors(0, 0, (nint m, nint _, ref Native.RECT r, nint _) =>
        {
            list.Add(r);
            return true;
        }, 0);
        return list;
    }

    /// <summary>Does at least this much of the rectangle show on some monitor?</summary>
    private static bool Visible(Native.RECT r, int width, int height) => Monitors().Any(m =>
        Math.Min(r.Right, m.Right) - Math.Max(r.Left, m.Left) >= width && Math.Min(r.Bottom, m.Bottom) - Math.Max(r.Top, m.Top) >= height);

    /// <summary>
    /// Where the window's top-left corner goes: beyond a bottom corner of its own monitor if no
    /// other monitor is there, or else beyond the bottom right of them all. One pixel stays inside.
    /// </summary>
    private static Native.POINT Spot(Native.RECT window)
    {
        var all = Monitors();
        var own = Native.GetMonitorInfo(MonitorFromRect(ref window, Native.MONITOR_DEFAULTTONEAREST)).rcMonitor;
        foreach (var at in new[] { new Native.POINT(own.Right - 1, own.Bottom - 1), new Native.POINT(own.Left - window.Width + 1, own.Bottom - 1) })
        {
            var r = new Native.RECT(at.X, at.Y, at.X + window.Width, at.Y + window.Height);
            if (!all.Any(m => !m.Equals(own) && m.Left < r.Right && m.Right > r.Left && m.Top < r.Bottom && m.Bottom > r.Top)) return at;
        }
        return new Native.POINT(all.Max(m => m.Right) - 1, all.Max(m => m.Bottom) - 1);
    }

    // ------------------------------------------------------------------ Win32

    private static readonly nint HWND_NOTOPMOST = -2;
    private const uint SWP_ASYNCWINDOWPOS = 0x4000, WPF_ASYNCWINDOWPLACEMENT = 0x4;
    private const uint SW_SHOWMAXIMIZED = 3, SW_SHOWMINNOACTIVE = 7;
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPlacement(nint hwnd, ref Native.WINDOWPLACEMENT placement);
    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint MonitorFromRect(ref Native.RECT rect, uint flags);
}
