using System.Runtime.InteropServices;

namespace Glar;

/// <summary>
/// Gets the Windows taskbar out of the way, and puts it back on quit.
///
/// It uses Windows' own "automatically hide the taskbar" setting, so Explorer
/// itself gives windows the whole screen; Glar never changes the work
/// area. (Changing it directly made Explorer fight back, which resized every
/// maximised window over and over.) On top of that, only the main monitor's
/// taskbar windows are hidden (on every monitor), so they don't slide up under the dock.
///
/// The taskbar's original setting is saved in taskbar-state.txt before it is
/// changed. Quitting restores it. So does the watchdog process
/// (Glar.exe --watchdog) if Glar crashes, and so does
/// Glar.exe --restore-taskbar.
/// </summary>
internal static class TaskbarControl
{
    private static readonly uint OwnPid = (uint)Environment.ProcessId;
    private static string StateFile => Path.Combine(AppPaths.Folder, "taskbar-state.txt");

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA
    {
        public uint cbSize;
        public nint hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public Native.RECT rc;
        public nint lParam;
    }

    [DllImport("shell32.dll")] private static extern nuint SHAppBarMessage(uint msg, ref APPBARDATA data);
    private const uint ABM_GETSTATE = 4, ABM_SETSTATE = 10;
    private const int ABS_AUTOHIDE = 1;

    /// <summary>Explorer's taskbar windows (main and secondary monitors), not our tray host.</summary>
    public static List<nint> FindTaskbars(bool primaryOnly = false)
    {
        var list = new List<nint>();
        Native.EnumWindows((h, _) =>
        {
            string cls = Native.GetClassName(h);
            if (cls == "Shell_TrayWnd" || (!primaryOnly && cls == "Shell_SecondaryTrayWnd"))
            {
                Native.GetWindowThreadProcessId(h, out uint pid);
                if (pid != OwnPid) list.Add(h);
            }
            return true;
        }, 0);
        return list;
    }

    private static nint PrimaryTaskbar() => FindTaskbars(primaryOnly: true).FirstOrDefault();

    private static int GetState(nint taskbar)
    {
        var abd = new APPBARDATA { cbSize = (uint)Marshal.SizeOf<APPBARDATA>(), hWnd = taskbar };
        return (int)SHAppBarMessage(ABM_GETSTATE, ref abd);
    }

    private static void SetState(nint taskbar, int state)
    {
        var abd = new APPBARDATA { cbSize = (uint)Marshal.SizeOf<APPBARDATA>(), hWnd = taskbar, lParam = state };
        SHAppBarMessage(ABM_SETSTATE, ref abd);
    }

    /// <summary>Turns on auto-hide (remembering the old setting) and hides the main taskbar. Safe to call repeatedly.</summary>
    public static void Enforce()
    {
        nint tb = PrimaryTaskbar();
        if (tb == 0) return;
        try
        {
            int state = GetState(tb);
            if ((state & ABS_AUTOHIDE) == 0)
            {
                if (!File.Exists(StateFile))
                {
                    Directory.CreateDirectory(AppPaths.Folder);
                    File.WriteAllText(StateFile, state.ToString());
                }
                SetState(tb, state | ABS_AUTOHIDE);
                Log.Write("Taskbar set to auto-hide");
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Taskbar auto-hide failed: {ex.Message}");
        }
        if (Native.IsWindowVisible(tb)) Native.ShowWindow(tb, Native.SW_HIDE);
        // Taskbars on other monitors too, now that the dock can move there: an auto-hidden
        // one would slide up under it at the bottom edge.
        foreach (var t in FindTaskbars())
            if (t != tb && Native.IsWindowVisible(t)) Native.ShowWindow(t, Native.SW_HIDE);
    }

    /// <summary>Shows the taskbar again and puts its auto-hide setting back.</summary>
    public static void Restore()
    {
        // Every way out (quit, crash watchdog, --restore-taskbar, uninstall) passes here.
        MinimizeAnimation.Restore();
        Rescue.Run();
        foreach (var t in FindTaskbars()) Native.ShowWindow(t, Native.SW_SHOWNOACTIVATE);
        nint tb = PrimaryTaskbar();
        if (tb == 0) return;
        try
        {
            if (File.Exists(StateFile) && int.TryParse(File.ReadAllText(StateFile).Trim(), out int original))
            {
                SetState(tb, original);
                File.Delete(StateFile);
                Log.Write("Taskbar restored");
            }
            else if ((GetState(tb) & ABS_AUTOHIDE) == 0)
            {
                // Nothing saved (an older version hid the taskbar differently): flick auto-hide
                // on and off so Explorer recalculates the screen space it needs.
                int s = GetState(tb);
                SetState(tb, s | ABS_AUTOHIDE);
                Thread.Sleep(300);
                SetState(tb, s);
                Log.Write("Taskbar re-laid out");
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Taskbar restore failed: {ex.Message}");
        }
    }

    private static bool _watched;

    /// <summary>Starts a second copy of Glar that waits for this one to end, then restores the taskbar.</summary>
    public static void StartWatchdog()
    {
        if (_watched) return;
        try
        {
            string? exe = Environment.ProcessPath;
            if (exe is null) return;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, $"--watchdog {Environment.ProcessId}{(CrashReport.SafeMode ? " --safe" : "")}")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            _watched = true;
        }
        catch (Exception ex)
        {
            Log.Write($"Watchdog not started: {ex.Message}");
        }
    }

    /// <summary>Runs in the watchdog process.</summary>
    public static void RunWatchdog(int pid, bool safe)
    {
        nint h = Native.OpenProcess(Native.SYNCHRONIZE | Native.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (h == 0) return;
        Native.TrimWorkingSet(); // it only waits, so it needs almost no memory
        Native.WaitForSingleObject(h, Native.INFINITE);
        if (!Native.GetExitCodeProcess(h, out uint code)) code = 0;
        Native.CloseHandle(h);
        Restore();
        // A crash (an error status, not a normal quit or End task): find out why, then come back.
        if (code >= 0x80000000 && code != 0xFFFFFFFF)
        {
            CrashReport.AfterExit(code, safe);
            CrashReport.Restart(safe);
        }
    }
}
