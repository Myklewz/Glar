namespace Glar;

/// <summary>The boss key, the mini windows and their shortcuts.</summary>
internal sealed partial class App
{
    private const int HotkeyBoss = 21, HotkeyMini = 22;

    private BossKey? _boss;

    /// <summary>The boss key's spreadsheet covers the screen: nothing may show what is behind it.</summary>
    public static bool BossActive => Current._boss is { Active: true };

    private void StartTools()
    {
        Rescue.Run(); // anything a crash left behind
        Rescue.Live = true;
        _boss = new BossKey(() => _dock);
        AddHotkey(HotkeyBoss, 'B');
        AddHotkey(HotkeyMini, 'M');
    }

    private void AddHotkey(int id, char key)
    {
        if (!Native.RegisterHotKey(_hwnd, id, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, key))
            Log.Write($"Ctrl+Alt+{key} is taken by another app.");
    }

    private void OnToolHotkey(int id)
    {
        if (id == HotkeyBoss) ToggleBoss();
        else if (id == HotkeyMini) MiniForeground();
    }

    /// <summary>Called on every pass of the loop.</summary>
    private void ToolsTimer(long t)
    {
        _boss?.Tick(t);
        CheckMinis(t);
    }

    /// <summary>Monitors came, went or changed: the windows behind the mini windows go back to where they belong first.</summary>
    private void OnMonitorsChanged()
    {
        EndAllMinis();
        OnDisplayChanged();
        _boss?.Relayout();
    }

    private void StopTools()
    {
        _boss?.End();
        EndAllMinis();
        Rescue.Live = false;
        Native.UnregisterHotKey(_hwnd, HotkeyBoss);
        Native.UnregisterHotKey(_hwnd, HotkeyMini);
    }

    // ------------------------------------------------------------------ boss key

    public static void ToggleBoss()
    {
        var app = Current;
        if (app._boss is not { } boss) return;
        if (boss.Active)
        {
            boss.End();
            return;
        }
        TaskbarControl.StartWatchdog(); // it turns the sound back on if Glar crashes meanwhile
        ClosePopups();
        app._osd.Hide(false);
        app.StopEffects();
        nint front = Native.GetForegroundWindow();
        boss.Begin(front == 0 || GetPid(front) == (uint)Environment.ProcessId ? app.TopWindow() : front);
        // Out of fullscreen mode at once: the dock belongs on the spreadsheet, and the
        // keyboard hook has to be back to hold Alt+Tab.
        if (app._fullscreen)
        {
            app._fullscreenVotes = 100;
            app.CheckFullscreen();
        }
    }

    /// <summary>The frontmost app window that isn't minimised or shrunk to a mini window, or 0.</summary>
    private nint TopWindow()
    {
        var known = _windows.Windows.Select(w => w.Handle).ToHashSet();
        foreach (var (_, m) in _minis) if (!m.Ending) known.Remove(m.Window.Handle);
        nint top = 0;
        Native.EnumWindows((h, _) =>
        {
            if (!known.Contains(h) || !Native.IsWindowVisible(h) || Native.IsIconic(h)) return true;
            top = h;
            return false;
        }, 0);
        return top;
    }

    // ------------------------------------------------------------------ mini windows

    private const int MaxMinis = 4;
    private readonly List<(GlassPanel Panel, MiniView View)> _minis = new();

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern nint GetShellWindow();

    private MiniView? MiniOf(nint hwnd) => _minis.FirstOrDefault(m => !m.View.Ending && m.View.Window.Handle == hwnd).View;

    public static bool IsMini(TrackedWindow w) => Current.MiniOf(w.Handle) is not null;

    /// <summary>If this window is a mini window right now, brings it back to full size (true).</summary>
    public static bool MiniBack(TrackedWindow w)
    {
        if (Current.MiniOf(w.Handle) is not { } mini) return false;
        EndMini(mini);
        return true;
    }

    /// <summary>Ctrl+Alt+M: shrinks the window in use.</summary>
    private void MiniForeground()
    {
        _windows.Refresh();
        nint fg = Native.GetForegroundWindow();
        nint owner = Native.GetAncestor(fg, 3 /* GA_ROOTOWNER */);
        var w = _windows.Windows.FirstOrDefault(x => x.Handle == fg) ?? _windows.Windows.FirstOrDefault(x => x.Handle == owner);
        if (w is not null) StartMini(w);
    }

    /// <summary>Shrinks a window into a small live tile that stays on top.</summary>
    public static void StartMini(TrackedWindow w)
    {
        var app = Current;
        if (app._fullscreen || BossActive || !app.Engine.Ready || MiniBack(w)) return;
        ClosePopups();
        if (app._minis.Count(m => !m.View.Ending) >= MaxMinis)
        {
            Osd.Show(MiniGlyph, L.T("mini"), L.T("mini.max", MaxMinis), false);
            return;
        }
        nint h = w.Handle;
        if (Native.IsElevated(w.ProcessId) && !Elevation.IsSelfElevated)
        {
            Elevated(w); // Windows doesn't let a normal app move it
            return;
        }
        if (Native.IsIconic(h))
        {
            var wp = new Native.WINDOWPLACEMENT { length = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.WINDOWPLACEMENT>() };
            bool maximized = Native.GetWindowPlacement(h, ref wp) && (wp.flags & Native.WPF_RESTORETOMAXIMIZED) != 0;
            Native.ShowWindow(h, maximized ? Native.SW_RESTORE : Native.SW_SHOWNOACTIVATE); // only the first knows about maximised
        }
        if (!Native.IsWindow(h) || Native.IsIconic(h)
            || Native.DwmGetWindowAttribute(h, Native.DWMWA_EXTENDED_FRAME_BOUNDS, out Native.RECT from, System.Runtime.InteropServices.Marshal.SizeOf<Native.RECT>()) != 0)
        {
            MiniFailed(w);
            return;
        }

        var view = new MiniView(w);
        GlassPanel panel;
        try
        {
            panel = new GlassPanel(view, "Mini window", false);
        }
        catch (Exception ex)
        {
            Log.Write($"Mini window: {ex.Message}");
            return;
        }
        app._panels.Add(panel);
        app.Engine.Register(panel);
        if (app._settings.VisibleInCapture) panel.SetCaptureVisible(true);
        app._minis.Add((panel, view));

        // The picture is connected first: a window that has none stays as it is.
        TaskbarControl.StartWatchdog(); // it brings the window back if Glar crashes
        bool inUse = Native.GetAncestor(Native.GetForegroundWindow(), 3 /* GA_ROOTOWNER */) == h;
        if (!view.Connect() || (view.Place = Parking.Park(h)) is null)
        {
            app.RemoveMini(panel, view);
            MiniFailed(w);
            return;
        }
        view.StartFrom(from, app._minis.Where(m => m.View != view && !m.View.Ending).Select(m => m.View));
        panel.Show();
        if (inUse)
        {
            // Typing goes to the next window now, not to the one that isn't there any more.
            nint next = app.TopWindow();
            Native.NudgeInput();
            Native.SetForegroundWindow(next != 0 ? next : GetShellWindow());
        }
        Log.Write($"Mini window: {w.App.Name}, from {from}{(view.Place.Maximized ? " (maximised)" : "")}");
    }

    public const string MiniGlyph = "\uE73F", FullSizeGlyph = "\uE740";

    private static void MiniFailed(TrackedWindow w)
    {
        Log.Write($"No mini window for {w.App.Name} ({Native.GetClassName(w.Handle)})");
        Osd.Show(MiniGlyph, w.App.Name, L.T("mini.failed"), false);
    }

    /// <summary>Back to full size: the window returns to where it was, in front.</summary>
    public static void EndMini(MiniView mini)
    {
        if (mini.Ending) return;
        Current.Release(mini);
        mini.Window.Activate();
    }

    /// <summary>Every window back at once, without bringing them to the front.</summary>
    private void EndAllMinis()
    {
        foreach (var (_, view) in _minis.ToArray())
            if (!view.Ending) Release(view);
    }

    /// <summary>Ends a mini window; the tile fades out by itself.</summary>
    private void Release(MiniView mini)
    {
        mini.Ending = true;
        if (mini.Place is { } place) Parking.Return(place);
        mini.Place = null;
        mini.Panel.Hide();
    }

    private void RemoveMini(GlassPanel panel, MiniView view)
    {
        _minis.RemoveAll(m => m.View == view);
        _panels.Remove(panel);
        view.Disconnect();
        Engine.Unregister(panel);
        panel.Dispose();
    }

    private void CheckMinis(long t)
    {
        if (_minis.Count == 0) return;
        nint fg = Native.GetForegroundWindow();
        nint inUse = Native.GetAncestor(fg, 3 /* GA_ROOTOWNER */); // a dialog counts as its window
        bool show = !_fullscreen && !BossActive;
        foreach (var (panel, view) in _minis.ToArray())
        {
            if (view.Ending)
            {
                if (!panel.IsShown) RemoveMini(panel, view);
                continue;
            }
            nint h = view.Window.Handle;
            if (fg != h && inUse != h) view.Armed = true;
            else if (view.Armed && !BossActive)
            {
                // Someone switched to the window itself, with Alt+Tab or from the dock.
                Release(view);
                continue;
            }
            if (t >= view.NextCheck)
            {
                view.NextCheck = t + 250;
                if (!Native.IsWindow(h) || !Native.IsWindowVisible(h) || Native.IsIconic(h))
                {
                    Release(view); // closed, or put away by its app or by Win+D
                    continue;
                }
                if (view.Place is { } place && !Parking.IsAway(place) && (++view.Escapes > 3 || !Parking.MoveAway(place)))
                {
                    // It insists on being on the screen: then that is where it is.
                    Parking.Forget(place);
                    view.Place = null;
                    Release(view);
                    continue;
                }
            }
            if (show == panel.Wanted) continue;
            if (show) panel.Show();
            else panel.Hide(false);
        }
    }
}
