namespace Glar;

/// <summary>The boss key and its shortcut.</summary>
internal sealed partial class App
{
    private const int HotkeyBoss = 21;

    private BossKey? _boss;

    /// <summary>The boss key's spreadsheet covers the screen: nothing may show what is behind it.</summary>
    public static bool BossActive => Current._boss is { Active: true };

    private void StartTools()
    {
        Rescue.Run(); // anything a crash left behind
        Rescue.Live = true;
        _boss = new BossKey(() => _dock);
        AddHotkey(HotkeyBoss, 'B');
    }

    private void AddHotkey(int id, char key)
    {
        if (!Native.RegisterHotKey(_hwnd, id, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, key))
            Log.Write($"Ctrl+Alt+{key} is taken by another app.");
    }

    private void OnToolHotkey(int id)
    {
        if (id == HotkeyBoss) ToggleBoss();
    }

    /// <summary>Called on every pass of the loop.</summary>
    private void ToolsTimer(long t) => _boss?.Tick(t);

    private void StopTools()
    {
        _boss?.End();
        Rescue.Live = false;
        Native.UnregisterHotKey(_hwnd, HotkeyBoss);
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

    /// <summary>The frontmost app window that isn't minimised, or 0.</summary>
    private nint TopWindow(nint except = 0)
    {
        var known = _windows.Windows.Select(w => w.Handle).ToHashSet();
        nint top = 0;
        Native.EnumWindows((h, _) =>
        {
            if (h == except || !known.Contains(h) || !Native.IsWindowVisible(h) || Native.IsIconic(h)) return true;
            top = h;
            return false;
        }, 0);
        return top;
    }
}
