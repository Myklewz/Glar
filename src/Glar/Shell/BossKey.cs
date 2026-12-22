using System.Runtime.InteropServices;

namespace Glar;

/// <summary>
/// The boss key: one press and there is nothing on screen but a dull spreadsheet, in silence.
/// Another press and everything is back.
///
/// No window is hidden, moved or minimised. The spreadsheet simply lies on top of them, just
/// below the dock. So there is nothing to put back afterwards and nothing that could get lost,
/// whatever happens to Glar meanwhile; and it covers windows Glar isn't allowed to touch
/// (those running as administrator) like any other. What the cover alone wouldn't hide is
/// dealt with separately: the dock keeps its previews and menus shut, and the keyboard hook
/// holds back Alt+Tab.
///
/// The one thing that does change is the sound. The devices muted here are noted in boss.txt
/// first, so a crash can't leave the PC silent (see <see cref="Rescue"/>).
/// </summary>
internal sealed class BossKey
{
    public bool Active { get; private set; }

    private readonly List<SpreadsheetWindow> _sheets = new();
    private readonly Func<GlassPanel> _dock;
    private nint _front;
    private bool _frontWasMinimized;
    private long _nextCheck, _nextSound;

    public BossKey(Func<GlassPanel> dock) => _dock = dock;

    public void Begin(nint front)
    {
        if (Active) return;
        _front = front;
        _frontWasMinimized = Native.IsIconic(front);
        OpenSheets();
        if (_sheets.Count == 0) return;
        Active = true;
        InputHooks.HoldSwitcher = true;
        BossSound.Mute();
        _nextSound = Environment.TickCount64 + 1000;
        Log.Write("Boss key: covered");
    }

    public void End()
    {
        if (!Active) return;
        Active = false;
        InputHooks.HoldSwitcher = false;
        // While the spreadsheet still has the focus, Glar may hand it on.
        if (Native.IsWindow(_front))
        {
            // A game that owned the screen exclusively minimises itself when something covers it.
            if (!_frontWasMinimized && Native.IsIconic(_front)) Native.ShowWindow(_front, Native.SW_RESTORE);
            Native.SetForegroundWindow(_front);
        }
        CloseSheets();
        BossSound.Restore();
        Log.Write("Boss key: back to work");
    }

    /// <summary>Called on every pass of the loop.</summary>
    public void Tick(long now)
    {
        if (!Active) return;
        if (now >= _nextCheck)
        {
            _nextCheck = now + 100;
            StayInFront();
        }
        if (now >= _nextSound)
        {
            // Headphones plugged in (or out) meanwhile bring their own, unmuted device.
            _nextSound = now + 1000;
            BossSound.Mute();
        }
    }

    /// <summary>The monitors changed: cover the new ones.</summary>
    public void Relayout()
    {
        if (!Active) return;
        var old = _sheets.ToList();
        _sheets.Clear();
        OpenSheets();
        foreach (var s in old) s.Dispose();
    }

    private void OpenSheets()
    {
        var monitors = new List<Native.RECT>();
        Native.EnumDisplayMonitors(0, 0, (nint m, nint _, ref Native.RECT r, nint _) =>
        {
            monitors.Add(r);
            return true;
        }, 0);
        // The one that takes the keyboard is on the dock's monitor.
        var home = Native.GetMonitorInfo(Native.MonitorFromWindow(_dock().InputHandle, Native.MONITOR_DEFAULTTONEAREST)).rcMonitor;
        foreach (var r in monitors.OrderBy(r => r.Equals(home) ? 0 : 1))
        {
            try
            {
                _sheets.Add(new SpreadsheetWindow(r, _sheets.Count, _dock().VisualHandle));
            }
            catch (Exception ex)
            {
                Log.Write($"Spreadsheet on {r}: {ex.Message}");
            }
        }
        if (_sheets.Count > 0) _sheets[0].Activate();
    }

    private void CloseSheets()
    {
        foreach (var s in _sheets) s.Dispose();
        _sheets.Clear();
    }

    /// <summary>Another always-on-top window (a pinned video, a player's mini window) may climb above the spreadsheet.</summary>
    private void StayInFront()
    {
        foreach (var s in _sheets)
            if (Native.IsIconic(s.Handle)) Native.ShowWindow(s.Handle, Native.SW_SHOWNOACTIVATE);
        if (!_sheets.Any(Covered)) return;
        var dock = _dock();
        const uint keep = Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE;
        Native.SetWindowPos(dock.InputHandle, Native.HWND_TOPMOST, 0, 0, 0, 0, keep);
        Native.SetWindowPos(dock.VisualHandle, dock.InputHandle, 0, 0, 0, 0, keep);
        foreach (var s in _sheets) Native.SetWindowPos(s.Handle, dock.VisualHandle, 0, 0, 0, 0, keep);
    }

    private static bool Covered(SpreadsheetWindow sheet)
    {
        uint own = (uint)Environment.ProcessId;
        nint h = sheet.Handle;
        for (int i = 0; i < 500 && (h = Native.GetWindow(h, 3 /* GW_HWNDPREV */)) != 0; i++)
        {
            if (!Native.IsWindowVisible(h)) continue;
            Native.GetWindowThreadProcessId(h, out uint pid);
            if (pid == own || Native.IsCloaked(h)) continue;
            // Click-through overlays (graphics drivers, chat apps) are always up there and show nothing.
            if ((Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE) & Native.WS_EX_TRANSPARENT) != 0) continue;
            if (!Native.GetWindowRect(h, out var r) || r.Width < 8 || r.Height < 8) continue;
            var m = sheet.Bounds;
            if (r.Right <= m.Left || r.Left >= m.Right || r.Bottom <= m.Top || r.Top >= m.Bottom) continue;
            return true;
        }
        return false;
    }
}

/// <summary>Mutes the sound for the boss key and remembers which devices to turn back on.</summary>
internal static class BossSound
{
    private static string StateFile => Path.Combine(AppPaths.Folder, "boss.txt");

    /// <summary>Mutes the default outputs that aren't muted already. Safe to call repeatedly.</summary>
    public static void Mute()
    {
        // Calls can use another default device than music and videos: silence both.
        foreach (int role in new[] { 1 /* multimedia */, 2 /* communications */ })
        {
            try
            {
                MuteDefault(role);
            }
            catch (Exception ex)
            {
                Log.Write($"Boss key, sound: {ex.Message}");
            }
        }
    }

    private static readonly HashSet<string> Seen = new();

    private static void MuteDefault(int role)
    {
        var devices = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        IMMDevice? device = null;
        try
        {
            if (devices.GetDefaultAudioEndpoint(0 /* render */, role, out device) < 0 || device is null) return;
            // Once per device: whoever turns the sound back on by hand meant it.
            if (device.GetId(out var id) < 0 || !Seen.Add(id)) return;
            WithVolume(device, v =>
            {
                v.GetMute(out bool muted);
                if (muted) return;
                Directory.CreateDirectory(AppPaths.Folder);
                File.AppendAllLines(StateFile, new[] { id });
                var ctx = Guid.Empty;
                v.SetMute(true, ref ctx);
            });
        }
        finally
        {
            if (device is not null) Marshal.ReleaseComObject(device);
            Marshal.ReleaseComObject(devices);
        }
    }

    /// <summary>Turns the sound back on where the boss key turned it off.</summary>
    public static void Restore()
    {
        Seen.Clear();
        try
        {
            if (!File.Exists(StateFile)) return;
            var left = new List<string>();
            foreach (var id in File.ReadAllLines(StateFile).Where(l => l.Length > 0).Distinct())
                if (!Unmute(id)) left.Add(id);
            // A device that is unplugged right now gets its sound back the next time Glar starts.
            if (left.Count > 0) File.WriteAllLines(StateFile, left);
            else File.Delete(StateFile);
        }
        catch (Exception ex)
        {
            Log.Write($"Boss key, sound back: {ex.Message}");
        }
    }

    private static bool Unmute(string id)
    {
        IMMDeviceEnumerator? devices = null;
        IMMDevice? device = null;
        try
        {
            devices = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            int hr = devices.GetDevice(id, out device);
            if (hr < 0 || device is null) return hr == unchecked((int)0x80070490) /* not found: it is gone for good */;
            WithVolume(device, v =>
            {
                var ctx = Guid.Empty;
                v.SetMute(false, ref ctx);
            });
            return true;
        }
        catch (Exception ex)
        {
            Log.Write($"Sound device still muted: {ex.Message}");
            return false;
        }
        finally
        {
            if (device is not null) Marshal.ReleaseComObject(device);
            if (devices is not null) Marshal.ReleaseComObject(devices);
        }
    }

    private static void WithVolume(IMMDevice device, Action<IAudioEndpointVolume> use)
    {
        var iid = typeof(IAudioEndpointVolume).GUID;
        device.Activate(ref iid, 23 /* CLSCTX_ALL */, 0, out object o);
        try { use((IAudioEndpointVolume)o); }
        finally { Marshal.ReleaseComObject(o); }
    }
}
