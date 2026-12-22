using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Glar;

/// <summary>A notification-area ("system tray") icon of a background app.</summary>
internal sealed class TrayIcon
{
    public nint Window { get; set; }
    public uint Id { get; set; }
    public Guid Guid { get; init; }
    public uint CallbackMessage { get; set; }
    public uint Version { get; set; }
    public string Tip { get; set; } = "";
    public IconImage? Icon { get; set; }
    public bool Hidden { get; set; }
    public uint ProcessId { get; set; }
    public string ProcessName { get; set; } = "";
    public string? ExePath { get; set; }
    /// <summary>
    /// The app runs and normally has a tray icon, but never sent it to us (one running as
    /// administrator doesn't hear us ask, for example). It can be opened and closed, not more.
    /// </summary>
    public bool StandIn => Window == 0;

    /// <summary>The app's name: the first line of its tooltip, else its program name.</summary>
    public string Name
    {
        get
        {
            string t = Tip.Split('\n')[0].Trim();
            return t.Length > 0 ? t : ProcessName;
        }
    }

    public bool Matches(nint hwnd, uint id, Guid guid) =>
        guid != Guid.Empty ? Guid == guid : Window == hwnd && Id == id;
}

/// <summary>
/// Collects tray icons the way replacement shells do. Apps find the tray with
/// FindWindow("Shell_TrayWnd") and send it WM_COPYDATA. We create our own
/// window of that class, keep it above Explorer's in the z-order so it is found
/// first, and ask every app to re-add its icons ("TaskbarCreated"). Every message
/// is also passed on to Explorer's real tray, so nothing breaks and Explorer is
/// up to date if Glar quits.
/// </summary>
internal sealed class TrayHost : IDisposable
{
    private const int NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    private const uint NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4, NIF_STATE = 0x8, NIF_GUID = 0x20;
    private const uint NIS_HIDDEN = 0x1;
    private const uint NIN_SELECT = Native.WM_USER;
    private const int TrayDataSignature = 0x34753423;

    private readonly Native.WndProc _proc;
    private nint _hwnd;
    private readonly uint _taskbarCreated;
    private readonly int _iconSize;

    /// <summary>Only touched on the tray thread, or under <see cref="_sync"/>.</summary>
    private List<TrayIcon> Icons { get; } = new();
    private readonly object _sync = new();
    private volatile int _version;
    public int Version { get => _version; private set => _version = value; }
    private Thread? _thread;
    private const uint WM_TRAY_STOP = Native.WM_APP + 5;
    private const nint TimerKeep = 1;

    /// <summary>A copy of the visible icons, safe to use from the UI thread.</summary>
    public List<TrayIcon> Snapshot()
    {
        lock (_sync)
        {
            var list = Icons.Where(i => !i.Hidden).ToList();
            list.AddRange(_missing.Where(m => !Known(m.ExePath)));
            return list;
        }
    }

    /// <summary>Has this program sent us an icon (even one it keeps hidden)?</summary>
    private bool Known(string? exe) => (exe is not null && _withdrawn.Contains(exe)) || Icons.Any(i => string.Equals(i.ExePath, exe, StringComparison.OrdinalIgnoreCase));

    // ------------------------------------------------------------------ apps we haven't heard from

    // Programs that took their icon away themselves, while they keep running.
    private readonly HashSet<string> _withdrawn = new(StringComparer.OrdinalIgnoreCase);
    private List<TrayIcon> _missing = new();
    private readonly Dictionary<string, (int Times, long Last)> _asked = new(StringComparer.OrdinalIgnoreCase);
    private int _searching;

    /// <summary>
    /// Looks for running apps that should have a tray icon but haven't sent one, asks each of
    /// them again, and lists those that still don't answer. <paramref name="windowed"/> are
    /// programs with a window on the dock: they are asked, but not listed.
    /// </summary>
    public void FindMissing(HashSet<string> windowed)
    {
        if (_hwnd == 0 || Interlocked.Exchange(ref _searching, 1) == 1) return;
        Task.Run(() =>
        {
            try
            {
                var running = TrayRegistry.Running();
                lock (_sync)
                {
                    _withdrawn.RemoveWhere(w => !running.Any(r => r.Exe.Equals(w, StringComparison.OrdinalIgnoreCase)));
                    running.RemoveAll(r => Known(r.Exe));
                }
                foreach (var gone in _asked.Keys.Where(k => !running.Any(r => r.Exe.Equals(k, StringComparison.OrdinalIgnoreCase))).ToList()) _asked.Remove(gone);
                var windows = running.Count == 0 ? new() : TopWindows();
                var list = new List<TrayIcon>();
                foreach (var app in running)
                {
                    var asked = _asked.GetValueOrDefault(app.Exe);
                    long now = Environment.TickCount64;
                    if (asked.Times < 4 && (asked.Times == 0 || now - asked.Last > 12000))
                    {
                        foreach (var (hwnd, pid) in windows)
                            if (app.Pids.Contains(pid)) Native.PostMessageW(hwnd, _taskbarCreated, 0, 0);
                        _asked[app.Exe] = (asked.Times + 1, now);
                        if (asked.Times == 3) Log.Write($"Tray: no icon from {Path.GetFileName(app.Exe)}; listing the app itself");
                    }
                    // Give the app a moment to answer before standing in for it.
                    if (asked.Times == 0 || windowed.Contains(app.Exe)) continue;
                    uint main = windows.Select(w => w.Pid).FirstOrDefault(app.Pids.Contains);
                    list.Add(new TrayIcon { ExePath = app.Exe, ProcessId = main != 0 ? main : app.Pids[0], ProcessName = FriendlyName(app.Exe) });
                }
                list.Sort((a, b) => string.Compare(a.ProcessName, b.ProcessName, StringComparison.CurrentCultureIgnoreCase));
                lock (_sync)
                {
                    if (list.Select(i => i.ProcessId).SequenceEqual(_missing.Select(i => i.ProcessId))) return;
                    _missing = list;
                    Version++;
                }
            }
            catch (Exception ex)
            {
                Log.Write($"Tray search: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _searching, 0);
            }
        });
    }

    private static List<(nint Hwnd, uint Pid)> TopWindows()
    {
        var list = new List<(nint, uint)>();
        Native.EnumWindows((h, _) =>
        {
            Native.GetWindowThreadProcessId(h, out uint pid);
            list.Add((h, pid));
            return true;
        }, 0);
        return list;
    }

    // ------------------------------------------------------------------ staying first in line

    private long _askAllAt, _askedAllAt;
    private int _ticks;

    /// <summary>
    /// Apps send their icon to the first tray window Windows finds. When Explorer's gets in
    /// front of ours (it does when it starts or shows its taskbar), take the place back, and
    /// ask everyone again, for the icons that went past us in the meantime.
    /// </summary>
    private void StayFirst()
    {
        long now = Environment.TickCount64;
        if (Native.FindWindowW("Shell_TrayWnd", null) != _hwnd)
        {
            KeepOnTop();
            // Wait for things to settle, and don't ask more than twice a minute.
            if (_askAllAt == 0) _askAllAt = Math.Max(now + 1500, _askedAllAt + 30000);
        }
        if (_askAllAt != 0 && now >= _askAllAt)
        {
            _askAllAt = 0;
            _askedAllAt = now;
            Log.Write("Tray: Explorer was in front for a moment; asking apps for their icons again");
            Native.SendNotifyMessageW(Native.HWND_BROADCAST, _taskbarCreated, 0, 0);
        }
    }

    /// <summary>
    /// Runs the tray window on its own thread. Apps that update their tray icon
    /// (Discord, Steam, NVIDIA...) wait for an answer, so it must never wait on
    /// the dock's rendering.
    /// </summary>
    public void StartThread()
    {
        _thread = new Thread(() =>
        {
            Start();
            if (_hwnd == 0) return;
            Native.SetTimer(_hwnd, TimerKeep, 250, 0);
            while (Native.GetMessageW(out var msg, 0, 0, 0) > 0)
            {
                Native.TranslateMessage(ref msg);
                Native.DispatchMessageW(ref msg);
            }
        })
        { IsBackground = true, Name = "Tray host" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }
    public bool Running => _hwnd != 0;

    public TrayHost(int iconSizePx)
    {
        _proc = WndProc;
        _iconSize = iconSizePx;
        _taskbarCreated = Native.RegisterWindowMessageW("TaskbarCreated");
    }

    public void Start()
    {
        nint instance = Native.GetModuleHandleW(null);
        var wc = new Native.WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<Native.WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
            hInstance = instance,
            lpszClassName = "Shell_TrayWnd",
        };
        Native.RegisterClassExW(ref wc);
        _hwnd = Native.CreateWindowExW(Native.WS_EX_TOOLWINDOW | Native.WS_EX_TOPMOST | Native.WS_EX_NOACTIVATE,
            "Shell_TrayWnd", "", Native.WS_POPUP, 0, 0, 0, 0, 0, 0, instance, 0);
        if (_hwnd == 0)
        {
            Log.Write("Tray host window could not be created.");
            return;
        }
        Elevation.Accept(_hwnd, Native.WM_COPYDATA, _taskbarCreated);
        KeepOnTop();
        // Ask every app to add its icons again; they will now reach us first.
        Native.SendNotifyMessageW(Native.HWND_BROADCAST, _taskbarCreated, 0, 0);
        Log.Write("Tray host started");
    }

    /// <summary>Stays above Explorer's tray window, so FindWindow keeps returning ours.</summary>
    public void KeepOnTop()
    {
        if (_hwnd != 0)
        {
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }
    }

    private static nint ExplorerTray()
    {
        nint found = 0;
        uint own = (uint)Environment.ProcessId;
        Native.EnumWindows((h, _) =>
        {
            Native.GetWindowThreadProcessId(h, out uint pid);
            if (pid != own && Native.GetClassName(h) == "Shell_TrayWnd") { found = h; return false; }
            return true;
        }, 0);
        return found;
    }

    private nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == Native.WM_TIMER && wParam == TimerKeep)
        {
            StayFirst();
            if (++_ticks % 8 == 0) Prune();
            return 0;
        }
        if (msg == WM_TRAY_STOP)
        {
            Native.KillTimer(hwnd, TimerKeep);
            Native.DestroyWindow(hwnd);
            _hwnd = 0;
            Native.PostQuitMessage(0);
            return 0;
        }
        if (msg == Native.WM_COPYDATA)
        {
            nint explorer = ExplorerTray();
            nint result = 0;
            if (explorer != 0)
            {
                Native.SendMessageTimeoutW(explorer, msg, wParam, lParam, Native.SMTO_ABORTIFHUNG, 1000, out result);
            }
            try
            {
                var cds = Marshal.PtrToStructure<Native.COPYDATASTRUCT>(lParam);
                if (cds.dwData == 1 && cds.lpData != 0)
                {
                    return HandleNotify(cds) ? 1 : 0;
                }
            }
            catch (Exception ex)
            {
                Log.Write($"Tray message failed: {ex.Message}");
            }
            return result;
        }
        return Native.DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private bool HandleNotify(Native.COPYDATASTRUCT cds)
    {
        lock (_sync) return HandleNotifyLocked(cds);
    }

    private unsafe bool HandleNotifyLocked(Native.COPYDATASTRUCT cds)
    {
        byte* p = (byte*)cds.lpData;
        int len = (int)cds.cbData;
        if (len < 32 || *(int*)p != TrayDataSignature) return false;
        int message = *(int*)(p + 4);
        byte* nid = p + 8;
        int nidLen = len - 8;

        nint window = (nint)(*(int*)(nid + 4));
        uint id = *(uint*)(nid + 8);
        uint flags = *(uint*)(nid + 12);
        uint callback = *(uint*)(nid + 16);
        nint hicon = (nint)(*(int*)(nid + 20));
        Guid guid = (flags & NIF_GUID) != 0 && nidLen >= 952 ? *(Guid*)(nid + 936) : Guid.Empty;

        var icon = Icons.FirstOrDefault(i => i.Matches(window, id, guid));
        switch (message)
        {
            case NIM_ADD:
            case NIM_MODIFY:
                if (icon is null)
                {
                    if (message == NIM_MODIFY && Icons.Count > 0 && guid == Guid.Empty && window == 0) return false;
                    Native.GetWindowThreadProcessId(window, out uint pid);
                    string? path = Native.GetProcessPath(pid);
                    string pname = path is null ? "" : FriendlyName(path);
                    icon = new TrayIcon { Window = window, Id = id, Guid = guid, ProcessId = pid, ProcessName = pname, ExePath = path };
                    Icons.Add(icon);
                    if (path is not null) _withdrawn.Remove(path);
                    // Only a change to an icon we never saw being added: its picture and name
                    // are missing, so ask the app for the whole thing.
                    if (message == NIM_MODIFY && window != 0) Native.PostMessageW(window, _taskbarCreated, 0, 0);
                }
                else if (window != 0 && icon.Window != window)
                {
                    // The same icon (known by its GUID) from a new window: the app was restarted.
                    Native.GetWindowThreadProcessId(window, out uint pid);
                    icon.Window = window;
                    icon.Id = id;
                    icon.ProcessId = pid;
                    icon.ExePath = Native.GetProcessPath(pid) ?? icon.ExePath;
                }
                if ((flags & NIF_MESSAGE) != 0) icon.CallbackMessage = callback;
                if ((flags & NIF_ICON) != 0)
                {
                    try { icon.Icon = IconLoader.FromHIcon(hicon, _iconSize); }
                    catch (Exception ex) { Log.Write($"Tray icon image failed: {ex.Message}"); }
                }
                if ((flags & NIF_TIP) != 0 && nidLen >= 24 + 256)
                {
                    icon.Tip = new string((char*)(nid + 24), 0, 128).Split('\0')[0];
                }
                if ((flags & NIF_STATE) != 0 && nidLen >= 288)
                {
                    uint state = *(uint*)(nid + 280), mask = *(uint*)(nid + 284);
                    if ((mask & NIS_HIDDEN) != 0) icon.Hidden = (state & NIS_HIDDEN) != 0;
                }
                Version++;
                return true;

            case NIM_DELETE:
                if (icon is not null)
                {
                    Icons.Remove(icon);
                    if (icon.ExePath is { } gone) _withdrawn.Add(gone);
                    Version++;
                }
                return true;

            case NIM_SETVERSION:
                if (icon is not null && nidLen >= 804)
                {
                    icon.Version = *(uint*)(nid + 800);
                }
                return true;
        }
        return true;
    }

    private static string FriendlyName(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            if (!string.IsNullOrWhiteSpace(info.FileDescription)) return info.FileDescription!;
        }
        catch { }
        return Path.GetFileNameWithoutExtension(path);
    }

    /// <summary>Drops icons whose app window no longer exists (the app crashed).</summary>
    public void Prune()
    {
        lock (_sync)
        {
            if (Icons.RemoveAll(i => !Native.IsWindow(i.Window)) > 0) Version++;
        }
    }

    // ------------------------------------------------------------------ clicking icons

    private void Send(TrayIcon icon, uint mouseMsg)
    {
        Native.GetCursorPos(out var pt);
        Native.AllowSetForegroundWindow((int)icon.ProcessId);
        if (icon.Version >= 4)
        {
            Native.PostMessageW(icon.Window, icon.CallbackMessage, Native.MakeLParam(pt.X, pt.Y), Native.MakeLParam((int)mouseMsg, (int)icon.Id));
        }
        else
        {
            Native.PostMessageW(icon.Window, icon.CallbackMessage, (nint)icon.Id, (nint)mouseMsg);
        }
    }

    /// <summary>What a left click on the real tray icon does (usually opens the app).</summary>
    public void LeftClick(TrayIcon icon)
    {
        if (icon.StandIn) { OpenApp(icon); return; }
        Send(icon, Native.WM_LBUTTONDOWN);
        Send(icon, Native.WM_LBUTTONUP);
        if (icon.Version >= 3) Send(icon, NIN_SELECT);
    }

    public void DoubleClick(TrayIcon icon)
    {
        if (icon.StandIn) { OpenApp(icon); return; }
        Send(icon, Native.WM_LBUTTONDBLCLK);
        Send(icon, Native.WM_LBUTTONUP);
    }

    /// <summary>Starts the program again, which for a background app brings up its window.</summary>
    private static void OpenApp(TrayIcon icon)
    {
        try
        {
            if (icon.ExePath is { } exe) UserLaunch.Open(exe);
        }
        catch (Exception ex)
        {
            Log.Write($"Could not open {icon.Name}: {ex.Message}");
        }
    }

    /// <summary>Opens the app's own tray menu at the mouse.</summary>
    public void RightClick(TrayIcon icon)
    {
        Send(icon, Native.WM_RBUTTONDOWN);
        Send(icon, Native.WM_RBUTTONUP);
        if (icon.Version >= 3) Send(icon, Native.WM_CONTEXTMENU);
    }

    /// <summary>Asks the app to close all its windows; if it is still running after a few seconds, ends it.</summary>
    public static void QuitApp(uint pid)
    {
        if (pid == 0 || pid == Environment.ProcessId) return;
        Native.EnumWindows((h, _) =>
        {
            Native.GetWindowThreadProcessId(h, out uint wpid);
            if (wpid == pid) Native.PostMessageW(h, Native.WM_CLOSE, 0, 0);
            return true;
        }, 0);
        Task.Run(async () =>
        {
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                proc.CloseMainWindow();
                await Task.Delay(8000);
                if (!proc.HasExited)
                {
                    Log.Write($"{proc.ProcessName} did not close; ending it.");
                    if (Native.GetProcessPath(pid) is { } path) Glar.App.Post(() => AppProcesses.End(Glar.App.Catalog.ForWindow(null, path.ToLowerInvariant()), [pid]));
                    else proc.Kill();
                }
            }
            catch (Exception ex)
            {
                Log.Write($"Quit app {pid}: {ex.Message}");
            }
        });
    }

    public void Dispose()
    {
        if (_hwnd == 0) return;
        Native.PostMessageW(_hwnd, WM_TRAY_STOP, 0, 0);
        _thread?.Join(1500);
        // Let apps hand their icons back to Explorer.
        Native.SendNotifyMessageW(Native.HWND_BROADCAST, _taskbarCreated, 0, 0);
    }
}
