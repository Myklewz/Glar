using System.Diagnostics;

namespace Glar;

/// <summary>A top-level window that the taskbar would show.</summary>
internal sealed class TrackedWindow
{
    public required nint Handle { get; init; }
    public string Title { get; set; } = "";
    public uint ProcessId { get; init; }
    public string? ExePath { get; init; }
    public required AppEntry App { get; set; }
    public bool Minimized { get; set; }
    public bool Flashing { get; set; }
    public long Order { get; init; }

    private int _restore; // counts restores and minimises, so a late retry can tell it is out of date

    public void Activate()
    {
        if (Glar.App.MiniBack(this)) return; // it is a mini window: that brings it back and activates it
        Native.AllowSetForegroundWindow(-1);
        bool wasIconic = Native.IsIconic(Handle);
        if (wasIconic) Native.ShowWindow(Handle, Native.SW_RESTORE);
        else if (!Native.IsWindowVisible(Handle)) Native.ShowWindow(Handle, Native.SW_SHOW);
        Native.NudgeInput();
        Native.SetForegroundWindow(Handle);
        Flashing = false;
        int attempt = ++_restore;
        if (wasIconic) Task.Delay(350).ContinueWith(_ => EnsureRestored(attempt));
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern void SwitchToThisWindow(nint hwnd, bool altTab);

    /// <summary>
    /// Some windows ignore the first restore (consoles while busy, windows of other
    /// sessions' tools). Try the other ways Windows offers, and log what happened.
    /// </summary>
    private void EnsureRestored(int attempt)
    {
        if (attempt != _restore) return; // minimised again in the meantime
        if (!Native.IsWindow(Handle) || !Native.IsIconic(Handle)) return;
        SwitchToThisWindow(Handle, true);
        Thread.Sleep(200);
        if (!Native.IsIconic(Handle)) { Log.Write($"Restored {App.Name} on the second try"); return; }
        Native.ShowWindowAsync(Handle, Native.SW_RESTORE);
        Thread.Sleep(200);
        if (!Native.IsIconic(Handle)) { Log.Write($"Restored {App.Name} on the third try"); return; }
        bool elevated = Native.IsElevated(ProcessId);
        Log.Write($"Could not restore {App.Name} ({Native.GetClassName(Handle)}, elevated: {elevated})");
        if (elevated && !Native.IsElevated((uint)Environment.ProcessId)) Glar.App.Elevated(this);
    }

    public void Minimize()
    {
        int attempt = ++_restore;
        Native.ShowWindow(Handle, Native.SW_MINIMIZE);
        Task.Delay(250).ContinueWith(_ =>
        {
            if (attempt != _restore || !Native.IsWindow(Handle) || Native.IsIconic(Handle)) return;
            // Ask the way its own minimise button does.
            Native.PostMessageW(Handle, 0x0112 /* WM_SYSCOMMAND */, 0xF020 /* SC_MINIMIZE */, 0);
            Thread.Sleep(250);
            if (attempt != _restore || !Native.IsWindow(Handle) || Native.IsIconic(Handle)) return;
            bool elevated = Native.IsElevated(ProcessId);
            Log.Write($"Could not minimise {App.Name} ({Native.GetClassName(Handle)}, elevated: {elevated})");
            if (elevated && !Elevation.IsSelfElevated) Glar.App.Elevated(this);
        });
    }
    public void Close()
    {
        // A mini window goes back to its place first: apps remember where they were closed,
        // and may have a question to ask ("Save changes?").
        Glar.App.MiniBack(this);
        Native.PostMessageW(Handle, Native.WM_CLOSE, 0, 0);
    }
}

/// <summary>
/// Keeps the list of open app windows, grouped by app the way the taskbar does
/// (by AppUserModelID, else by program). It refreshes on shell-hook events and
/// once a second as a backup.
/// </summary>
internal sealed class WindowTracker
{
    // Shell hook codes
    public const int HSHELL_WINDOWCREATED = 1, HSHELL_WINDOWDESTROYED = 2, HSHELL_WINDOWACTIVATED = 4,
        HSHELL_REDRAW = 6, HSHELL_RUDEAPPACTIVATED = 0x8004, HSHELL_FLASH = 0x8006;

    private readonly AppCatalog _catalog;
    private readonly Dictionary<nint, TrackedWindow> _known = new();
    private readonly Dictionary<uint, string?> _exeByPid = new();
    private long _order;
    private readonly uint _ownPid = (uint)Environment.ProcessId;

    public List<TrackedWindow> Windows { get; private set; } = new();
    public nint Foreground { get; private set; }

    private nint _lastActive; // the last foreground window that wasn't ours

    /// <summary>
    /// Is this the window in use? Asked fresh, and not fooled when one of its dialogs, or one
    /// of Glar's own windows, holds the focus at the moment.
    /// </summary>
    public bool IsActive(TrackedWindow w)
    {
        nint fg = Native.GetForegroundWindow();
        Native.GetWindowThreadProcessId(fg, out uint pid);
        if (fg == 0 || pid == _ownPid) fg = _lastActive;
        return fg == w.Handle || (fg != 0 && Native.GetAncestor(fg, 3 /* GA_ROOTOWNER */) == w.Handle);
    }
    public int Version { get; private set; }

    public WindowTracker(AppCatalog catalog) => _catalog = catalog;

    public void OnShellHook(int code, nint hwnd)
    {
        switch (code)
        {
            case HSHELL_FLASH:
                if (_known.TryGetValue(hwnd, out var w) && Native.GetForegroundWindow() != hwnd)
                {
                    w.Flashing = true;
                    Version++;
                }
                break;
            case HSHELL_WINDOWACTIVATED:
            case HSHELL_RUDEAPPACTIVATED:
                if (_known.TryGetValue(hwnd, out var a) && a.Flashing)
                {
                    a.Flashing = false;
                }
                Refresh();
                break;
            default:
                Refresh();
                break;
        }
    }

    /// <summary>Re-reads all windows. Bumps Version when anything visible changed.</summary>
    public void Refresh()
    {
        var seen = new List<nint>();
        Native.EnumWindows((hwnd, _) =>
        {
            if (IsTaskbarWindow(hwnd)) seen.Add(hwnd);
            return true;
        }, 0);

        bool changed = false;
        var set = new HashSet<nint>(seen);
        foreach (var gone in _known.Keys.Where(k => !set.Contains(k)).ToList())
        {
            _known.Remove(gone);
            changed = true;
        }

        foreach (var hwnd in seen)
        {
            string title = Native.GetWindowText(hwnd);
            bool minimized = Native.IsIconic(hwnd);
            if (_known.TryGetValue(hwnd, out var w))
            {
                if (w.Title != title || w.Minimized != minimized)
                {
                    w.Title = title;
                    w.Minimized = minimized;
                    changed = true;
                }
                // Re-match windows that appeared before the app list finished loading.
                if (_catalog.Loaded && (w.App.IsExe || IsExplorer(w.ExePath)))
                {
                    var better = _catalog.ForWindow(ShellInterop.WindowAppId(hwnd), w.ExePath?.ToLowerInvariant());
                    if (!ReferenceEquals(better, w.App)) { w.App = better; changed = true; }
                }
                continue;
            }

            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            if (!_exeByPid.TryGetValue(pid, out var exe))
            {
                exe = Native.GetProcessPath(pid);
                _exeByPid[pid] = exe;
            }
            string? appId = ShellInterop.WindowAppId(hwnd);
            _known[hwnd] = new TrackedWindow
            {
                Handle = hwnd,
                Title = title,
                ProcessId = pid,
                ExePath = exe,
                App = _catalog.ForWindow(appId, exe?.ToLowerInvariant()),
                Minimized = minimized,
                Order = ++_order,
            };
            changed = true;
        }

        var fg = Native.GetForegroundWindow();
        if (fg != Foreground)
        {
            Foreground = fg;
            Native.GetWindowThreadProcessId(fg, out uint fgPid);
            if (fg != 0 && fgPid != _ownPid) _lastActive = fg;
            if (_known.TryGetValue(fg, out var f)) f.Flashing = false;
            changed = true;
        }

        if (changed)
        {
            Windows = _known.Values.OrderBy(w => w.Order).ToList();
            Version++;
        }
        if (_exeByPid.Count > 500) _exeByPid.Clear();
    }

    private bool IsTaskbarWindow(nint hwnd)
    {
        if (!Native.IsWindowVisible(hwnd)) return false;
        long ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE);
        bool appWindow = (ex & Native.WS_EX_APPWINDOW) != 0;
        if (!appWindow)
        {
            if ((ex & Native.WS_EX_TOOLWINDOW) != 0) return false;
            if ((ex & Native.WS_EX_NOACTIVATE) != 0) return false;
            if (Native.GetWindow(hwnd, Native.GW_OWNER) != 0) return false;
        }
        if (Native.IsCloaked(hwnd)) return false;
        if (Native.GetWindowTextLengthW(hwnd) == 0) return false;
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == _ownPid) return false;
        string cls = Native.GetClassName(hwnd);
        // "Ghost" is the pale copy Windows shows of a window that stopped answering; its app is listed already.
        return cls is not ("Ghost" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Progman" or "WorkerW" or "Windows.UI.Core.CoreWindow");
    }

    public IEnumerable<TrackedWindow> WindowsOf(AppEntry app) => Windows.Where(w => ReferenceEquals(w.App, app) || w.App.Id.Equals(app.Id, StringComparison.OrdinalIgnoreCase));

    private static bool IsExplorer(string? exe) => exe is not null
        && exe.EndsWith(@"\explorer.exe", StringComparison.OrdinalIgnoreCase)
        && exe.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase);
}
