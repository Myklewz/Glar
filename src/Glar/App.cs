using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Glar;

/// <summary>
/// The whole app on one thread: a hidden message window, every glass panel, the
/// shell services (apps, windows, tray, taskbar, status) and the frame loop.
///
/// The loop renders only when something changed: the screen behind a visible
/// panel (from Desktop Duplication), a panel's content, or an animation. While
/// animating it paces itself to the display with DwmFlush; otherwise it sleeps
/// until there is input or 16 ms have passed.
/// </summary>
internal sealed partial class App : IDisposable
{
    public static App Current { get; private set; } = null!;

    public static AppSettings Settings => Current._settings;
    public static GlassLook Look { get => Current._look; set => Current._look = value; }
    public static SystemStatus Status => Current._status;
    public static AppCatalog Catalog => Current._catalog;
    public static IconLoader Icons => Current._icons;
    public static WindowTracker Windows => Current._windows;
    public static TrayHost? Tray => Current._tray;
    public static int PinsVersion => Current._pinsVersion;

    public GlassEngine Engine { get; } = new();
    /// <summary>Pixels per DIP on the monitor of the dock in use.</summary>
    public float Scale => _at.Scale;

    private AppSettings _settings;
    private GlassLook _look;
    private readonly SystemStatus _status = new();
    private readonly AppCatalog _catalog = new();
    private readonly IconLoader _icons = new();
    private readonly WindowTracker _windows;
    private TrayHost? _tray;
    private InputHooks? _hooks;
    private int _pinsVersion;

    // Panels
    private readonly List<GlassPanel> _panels = new();
    private GlassPanel _dock => _at.Panel;
    private DockView _dockView => _at.View;
    private GlassPanel _launcher = null!, _menu = null!, _tooltip = null!, _tray_ = null!, _volume = null!, _network = null!,
        _calendar = null!, _preview = null!, _settingsPanel = null!, _folderStack = null!, _welcome = null!, _control = null!, _osd = null!, _effectsPanel = null!, _phone = null!;
    private long _osdHideAt;
    private readonly List<GlassPanel> _stack = new(); // open popups, bottom to top

    public static GlassPanel TrayPopup => Current._tray_;
    public static GlassPanel VolumePopup => Current._volume;
    public static GlassPanel NetworkPopup => Current._network;
    public static GlassPanel ControlPopup => Current._control;
    public static GlassPanel CalendarPopup => Current._calendar;

    // Main window & messages
    private nint _hwnd;
    private Native.WndProc? _wndProc;
    private uint _shellHookMsg, _taskbarCreatedMsg, _playMsg;
    private const uint WM_CATALOG_LOADED = Native.WM_APP + 31;
    private long _trimAt;
    private DropBridge? _drops;
    private bool _previewByHover;
    private long _welcomeAt, _tourAt, _nextUpdateCheck;
    private bool _updateToastShown;
    private long _previewLeaveAt;
    private const uint WM_CHECK_FOCUS = Native.WM_APP + 32;
    private const int HotkeyScreenshot = 1;
    private const int HotkeyUndoClose = 71;

    // State
    private bool _running = true;
    /// <summary>A fullscreen app on every monitor that has a dock: nothing of ours shows.</summary>
    private bool _fullscreen;
    private Native.RECT _monitor => _at.Rect;
    private DateTime _lookStamp, _settingsStamp;
    private long _nextWindowRefresh, _nextEnforce, _nextFullscreenCheck, _nextTrayKeep, _nextFileCheck, _nextStatus, _nextEngineRetry;
    private long _tooltipHideAt;
    private bool _capturePending;
    private long _lastCaptureRender, _nextStats;
    private int _renders;
    private long _nextGpuTrim;
    private long _switchAt;
    private long _popupOpenedAt;

    public App()
    {
        Current = this;
        _at = _dropDock = _docks[0];
        _settings = AppSettings.Load();
        _look = GlassLook.LoadOrCreate();
        _lookStamp = Json.Stamp(GlassLook.FilePath);
        _settingsStamp = Json.Stamp(AppSettings.FilePath);
        L.SetLanguage(_settings.Language);
        _windows = new WindowTracker(_catalog);
    }

    // ------------------------------------------------------------------ startup

    public int Run()
    {
        CreateMainWindow();
        UpdateMonitor();

        Engine.Initialize();
        CreatePanels();
        StartTools();
        ApplyCaptureMode();
        LoadWallpaper();
        if (!CrashReport.SafeMode && Elevation.IsSelfElevated) _drops = new DropBridge(_hwnd);
        _trimAt = Environment.TickCount64 + 10000;

        _catalog.LoadAsync(() => Native.PostMessageW(_hwnd, WM_CATALOG_LOADED, 0, 0));
        _windows.Refresh();
        _status.Start();

        if (_settings.ReplaceTaskbar || _settings.GenieMinimize) TaskbarControl.StartWatchdog();
        if (_settings.ReplaceTaskbar) TaskbarControl.Enforce();
        ApplyGenie();
        // Minimise events, for the genie. Out of context: delivered through this thread's messages.
        _winEventProc = OnWinEvent;
        _winEventHook = Native.SetWinEventHook(Native.EVENT_SYSTEM_MINIMIZESTART, Native.EVENT_SYSTEM_MINIMIZESTART + 1, 0, _winEventProc, 0, 0,
            Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS);
        StartThrowing();
        if (_settings.Effects) EffectRenderer.CompileAhead();
        Engine.EffectsLost = () =>
        {
            // The graphics were rebuilt: pictures kept for later went with them.
            _closing.Clear();
            _stone = null;
            foreach (var c in _closed) { c.Picture = null; c.Flight = null; }
        };
        try { _recycleWatch = new RecycleWatch(p => Post(() => OnRecycled(p))); }
        catch (Exception ex) { Log.Write($"Recycle Bin watch: {ex.Message}"); }
        if (_settings.HostTrayIcons)
        {
            try
            {
                _tray = new TrayHost((int)Math.Round(20 * Scale));
                _tray.StartThread();
            }
            catch (Exception ex)
            {
                Log.Write($"Tray host failed: {ex}");
                _tray = null;
            }
        }
        _hooks = new InputHooks(_hwnd) { Screenshot = OnScreenshotKey };
        _hooks.InterceptWinKey = _settings.WinKeyOpensLauncher;
        ApplyExtras();
        _hooks.Start();
        // Only the installed copy starts with Windows: a copy tried from Downloads mustn't register itself.
        if (Installer.RunningInstalled || !_settings.StartWithWindows || _settings.RunAsAdmin && Elevation.IsSelfElevated) SystemStatus.SetStartWithWindows(_settings.StartWithWindows);
        else SystemStatus.KeepStartup(_settings.StartWithWindows);

        foreach (var d in _docks) d.Panel.Show(animate: true);
        long now0 = Environment.TickCount64;
        if (!_settings.WelcomeShown) _welcomeAt = now0 + 1200;
        if (_settings.TourPending) _tourAt = now0 + 3500; // once the dock has arrived
        _nextUpdateCheck = now0 + 60_000;
        Log.Write("Running");
        Loop();
        Shutdown();
        return 0;
    }

    private void CreateMainWindow()
    {
        _wndProc = MainProc;
        var wc = new Native.WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<Native.WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = Native.GetModuleHandleW(null),
            lpszClassName = "Glar.Main",
        };
        Native.RegisterClassExW(ref wc);
        _hwnd = Native.CreateWindowExW(Native.WS_EX_TOOLWINDOW, "Glar.Main", "Glar", Native.WS_POPUP, 0, 0, 0, 0, 0, 0, wc.hInstance, 0);
        _shellHookMsg = Native.RegisterWindowMessageW("SHELLHOOK");
        _taskbarCreatedMsg = Native.RegisterWindowMessageW("TaskbarCreated");
        _playMsg = Native.RegisterWindowMessageW("Glar.Play");
        Elevation.Accept(_hwnd, _shellHookMsg, _taskbarCreatedMsg, _playMsg);
        Native.RegisterShellHookWindow(_hwnd);
        if (!Native.RegisterHotKey(_hwnd, HotkeyScreenshot, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, 'S'))
        {
            Log.Write("Ctrl+Alt+S is taken by another app; use the dock menu for screenshots.");
        }
        if (!Native.RegisterHotKey(_hwnd, HotkeyUndoClose, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, 'Z'))
            Log.Write("Ctrl+Alt+Z is taken by another app; use the dock menu to undo a close.");
    }

    private void CreatePanels()
    {
        SyncDocks();
        _launcher = Add(new LauncherView(), "Launcher", true);
        _tray_ = Add(new TrayView(), "Background apps", false);
        _volume = Add(new VolumeView(), "Volume", false);
        _network = Add(new NetworkView(), "Network", true);
        _calendar = Add(new CalendarView(), "Calendar", false);
        _control = Add(new ControlView(), "Control Center", false);
        _osd = Add(new OsdView(), "Notice", false);
        _effectsPanel = Add(new EffectsView(), "Effects", true);
        _phone = Add(new PhoneView(), "Send to phone", false);
        _preview = Add(new PreviewView(), "Windows", false);
        _folderStack = Add(new StackView(), "Folder", false);
        _welcome = Add(new WelcomeView(), "Welcome", true);
        _settingsPanel = Add(new SettingsView(), "Settings", true);
        CreateExtras();
        _menu = Add(new MenuView(), "Menu", false);
        _tooltip = Add(new TooltipView(), "Tooltip", false);
        LayoutDock();
    }

    private GlassPanel Add(PanelView view, string name, bool activatable)
    {
        var p = new GlassPanel(view, name, activatable);
        _panels.Add(p);
        Engine.Register(p);
        return p;
    }

    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(nint monitor, int type, out uint dpiX, out uint dpiY);

    // ------------------------------------------------------------------ main loop

    private void Loop()
    {
        var clock = Stopwatch.StartNew();
        double last = 0;
        while (_running)
        {
            while (Native.PeekMessageW(out var msg, 0, 0, 0, Native.PM_REMOVE))
            {
                if (msg.message == Native.WM_QUIT) { _running = false; break; }
                Native.TranslateMessage(ref msg);
                Native.DispatchMessageW(ref msg);
            }
            if (!_running) break;

            double now = clock.Elapsed.TotalSeconds;
            float dt = (float)Math.Clamp(now - last, 0, 0.05);
            last = now;

            if (Pass(dt)) Native.DwmFlush();
            else Native.MsgWaitForMultipleObjectsEx(0, 0, 16, Native.QS_ALLINPUT, Native.MWMO_INPUTAVAILABLE);
        }
    }

    /// <summary>One round of the loop. Returns whether something is moving.</summary>
    private bool Pass(float dt)
    {
        try
        {
            Timers();
            return Frame(dt);
        }
        catch (Exception ex)
        {
            Log.Write($"Frame failed, rebuilding the GPU state: {ex}");
            Engine.Reset();
            _nextEngineRetry = Environment.TickCount64 + 1000;
            EngineFailedOnMonitor();
            return false;
        }
    }

    private bool Frame(float dt)
    {
        if (!Engine.Ready)
        {
            if (Environment.TickCount64 < _nextEngineRetry) return false;
            try
            {
                Engine.Initialize();
            }
            catch (Exception ex)
            {
                Log.Write($"GPU not ready yet: {ex.Message}");
                _nextEngineRetry = Environment.TickCount64 + 2000;
                EngineFailedOnMonitor();
                return false;
            }
            _engineFailures = 0;
        }

        // A new screen image redraws the glass, at most about 60 times a second (high
        // refresh-rate monitors would otherwise push it to 144 or 240).
        if (Engine.PollCapture()) _capturePending = true;
        long nowTicks = Environment.TickCount64;
        bool screenChanged = _capturePending && nowTicks - _lastCaptureRender >= 15;
        if (screenChanged)
        {
            _capturePending = false;
            _lastCaptureRender = nowTicks;
        }
        if (_icons.TakeChanged()) MarkAllDirty();

        bool animating = Album.Step(dt);
        if (animating) foreach (var p in _panels) { p.Dirty = true; p.NextLumaTicks = 0; }
        foreach (var p in _panels)
        {
            if (!p.IsShown) continue;
            animating |= p.StepTransition(dt);
            if (!p.IsShown) continue;
            if (p.View.TakesAlbum) Album.Light(p);
            if (p.View.Update(dt))
            {
                animating = true;
                p.Dirty = true;
            }
            if (p.View is PopupView pv)
            {
                if (pv.StepAnims(dt))
                {
                    animating = true;
                    p.Dirty = true;
                }
                animating |= GlideSize(p, pv, dt);
            }
        }

        foreach (var p in _panels)
        {
            if (!p.IsShown) continue;
            if (p.Dirty || (screenChanged && Engine.CaptureTouches(p)))
            {
                Engine.Render(p);
                _renders++;
                animating |= p.Ink.Value != p.Ink.Target || p.Veil.Value != p.Veil.Target;
            }
            Engine.UpdateComposition(p);
        }
        if (screenChanged) Engine.ClearCaptureChanges();
        animating |= Engine.GenieStep(dt);
        animating |= EffectsFrame(dt);
        animating |= Engine.EffectStep(dt);
        Engine.Commit();

        return animating;
    }

    // ------------------------------------------------------------------ streaming mode

    private void LoadWallpaper()
    {
        Engine.KeepWallpapers(_docks.Select(d => d.Rect).ToList());
        foreach (var rect in _docks.Select(d => d.Rect).ToList())
            WallpaperSource.LoadAsync(rect, img => Post(() =>
            {
                if (!_docks.Any(d => d.Rect.Equals(rect))) return; // that monitor changed meanwhile
                Engine.SetWallpaper(rect, img);
                if (img is not null) Log.Write($"Wallpaper: {img.Width}x{img.Height} ({img.Source})");
            }));
    }

    private (string, string) _shownAs;

    private void ApplyCaptureMode()
    {
        bool visible = _settings.GlassShows != "screen";
        _shownAs = (_settings.GlassShows, _settings.GlassColor);
        _shotUntil = 0;
        Engine.Held = false;
        GlassPanel.SeenByCapture = visible;
        foreach (var p in _panels) p.ApplySeen();
        Engine.SetBehind(visible, _settings.GlassShows == "color" ? _settings.GlassColour : null);
        Log.Write(visible ? $"Visible to screen capture, glass over {(_settings.GlassShows == "color" ? _settings.GlassColor : "the wallpaper")}" : "Hidden from screen capture, glass bends the live screen");
    }

    private readonly System.Collections.Concurrent.ConcurrentQueue<Action> _posted = new();

    /// <summary>Runs an action on the UI thread, on the next pass of the loop.</summary>
    public static void Post(Action a) => Current._posted.Enqueue(a);

    /// <summary>
    /// A window running as administrator can't be restored by a program that isn't: Windows
    /// keeps them apart. Say so instead of failing silently.
    /// </summary>
    public static void Elevated(TrackedWindow w) => Post(() =>
        Osd.Show(Glyphs.Shield, w.App.Name, L.T("needs.admin"), false));

    private void Timers()
    {
        long t = Environment.TickCount64;
        while (_posted.TryDequeue(out var a))
        {
            try { a(); } catch (Exception ex) { Log.Write($"Posted action: {ex.Message}"); }
        }
        ToolsTimer(t);
        ExtrasTimer(t);
        WatchAppDrag();
        foreach (var d in _docks) UpdateDockVisibility(d, t);
        WatchScreenshot(t);
        WatchClicks();
        if (_drops is not null && (!_fullscreen || _drops.Shown))
        {
            if (!_drops.Shown) _dropDock = DockAtPointer();
            if (!_docks.Contains(_dropDock)) _dropDock = _at;
            _drops.Tick(t, _fullscreen ? default : DockOn(_dropDock.Rect));
        }
        CheckHoverPreview(t);

        if (t >= _nextStats)
        {
            // Once a minute, so a log from a slow PC shows how busy the dock was.
            if (_nextStats != 0) Log.Write($"Stats: {_renders / 60.0:0.0} panel redraws/s, {GC.GetTotalMemory(false) / 1048576} MB managed, {Environment.WorkingSet / 1048576} MB working set, {Engine.GpuMemoryMB} MB graphics memory{(_fullscreen ? ", fullscreen" : "")}");
            _renders = 0;
            _nextStats = t + 60000;
        }
        if (_welcomeAt != 0 && t >= _welcomeAt && !_fullscreen && _stack.Count == 0)
        {
            _welcomeAt = 0;
            Open(_welcome, Placement.Center, default, child: false);
            _welcome.Activate();
        }
        if (_tourAt != 0 && t >= _tourAt && !_fullscreen)
        {
            _tourAt = 0;
            _settings.TourPending = false;
            SaveSettings();
            OpenTour(installed: true);
        }
        if (t >= _nextUpdateCheck && !_fullscreen)
        {
            _nextUpdateCheck = t + 6 * 3600_000L;
            if (!Updater.IsDevBuild) Updater.CheckAsync();
        }
        if (Updater.State == Updater.UpdateState.Ready && !_updateToastShown && !_fullscreen)
        {
            _updateToastShown = true;
            Toast(L.T("update.ready", Updater.ReadyVersion ?? ""));
        }
        if (_trimAt != 0 && t >= _trimAt)
        {
            // Hand back the start-up memory (catalog scan, icon loading) that isn't needed any more.
            _trimAt = 0;
            GC.Collect(2, GCCollectionMode.Optimized, false);
            Native.TrimWorkingSet();
        }
        if (t >= _nextWindowRefresh)
        {
            _nextWindowRefresh = t + 1000;
            _windows.Refresh();
        }
        if (t >= _nextStatus)
        {
            _nextStatus = t + 250;
            int v = _status.Version;
            _status.Poll();
            if (v != _status.Version) foreach (var d in _docks) d.Panel.Dirty = true;
        }
        if (t >= _nextFullscreenCheck)
        {
            _nextFullscreenCheck = t + 250;
            CheckFullscreen();
            foreach (var d in _docks)
            {
                if (d.Fullscreen) continue;
                CheckMaximized(d);
                if (_drops is not { Shown: true }) d.Panel.KeepOnTop();
            }
        }
        if (_settings.ReplaceTaskbar && !_fullscreen && t >= _nextEnforce)
        {
            _nextEnforce = t + 2000;
            TaskbarControl.Enforce();
        }
        if (_tray is not null && t >= _nextTrayKeep)
        {
            // Now and then; more often while the panel is open.
            _nextTrayKeep = t + (_tray_.Wanted ? 3000 : 15000);
            if (!_fullscreen) FindTrayApps();
        }
        CheckMonitorSwitch(t);
        CheckMonitors(t);
        if (t >= _nextGpuTrim)
        {
            _nextGpuTrim = t + 3000;
            // Panels that have been closed a while give their swap chains and textures back;
            // they are rebuilt (in a few milliseconds) the next time they open.
            bool released = false;
            foreach (var p in _panels)
            {
                if (!p.IsShown && p.SwapChain is not null && t - p.HiddenAt > 8000)
                {
                    Engine.ReleasePanel(p);
                    released = true;
                }
            }
            if (released) Native.TrimWorkingSet();
        }
        if (t >= _nextFileCheck)
        {
            if (_tracing) File.WriteAllLines(Path.Combine(AppPaths.Folder, "trace.txt"), _docks[0].View.Trace().Concat(_docks.Skip(1).SelectMany(d => d.View.Trace().Select(l => "On2 " + l))).Concat(_stack.Contains(_launcher) ? ((LauncherView)_launcher.View).Trace() : []).Append("Phone\t" + PhoneShare.Current?.Url));
            _nextFileCheck = t + 1000;
            ReloadFiles();
        }
        if (_tooltipHideAt != 0 && t >= _tooltipHideAt)
        {
            _tooltipHideAt = 0;
            _tooltip.Hide();
        }
        if (_osdHideAt != 0 && t >= _osdHideAt)
        {
            _osdHideAt = 0;
            _osd.Hide();
        }
    }

    /// <summary>Looks for background apps whose tray icon hasn't reached us.</summary>
    public static void FindTrayApps() =>
        Current._tray?.FindMissing(Windows.Windows.Select(w => w.ExePath).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase));

    internal static readonly bool _tracing = Environment.GetEnvironmentVariable("GLAR_TRACE") == "1";

    private void ReloadFiles()
    {
        var ls = Json.Stamp(GlassLook.FilePath);
        if (ls != _lookStamp)
        {
            _lookStamp = ls;
            _look = GlassLook.LoadOrCreate(_look);
            MarkAllDirty();
            Log.Write("Glass look reloaded");
        }
        var ss = Json.Stamp(AppSettings.FilePath);
        if (ss != _settingsStamp)
        {
            _settingsStamp = ss;
            _settings = AppSettings.Load();
            _pinsVersion++;
            ApplySettings();
        }
    }

    // ------------------------------------------------------------------ dock visibility

    /// <summary>
    /// Over a maximised window the dock gets out of the way; push the mouse against
    /// the bottom of the screen to bring it back. Over normal windows it always shows.
    /// </summary>
    private void UpdateDockVisibility(DockSlot d, long t)
    {
        if (d.Fullscreen) return; // fully hidden, handled by CheckFullscreen
        bool want = true;
        bool autoHide = _settings.AutoHide switch
        {
            "always" => true,
            "never" => false,
            _ => d.Maximized,
        };
        if (autoHide)
        {
            Native.GetCursorPos(out var pt);
            var m = d.Rect;
            bool onMonitor = pt.X >= m.Left && pt.X < m.Right && pt.Y >= m.Top && pt.Y < m.Bottom;
            float s = d.Scale;
            // "Almost touching" the edge is enough: the last few pixels of the screen.
            bool atEdge = onMonitor && FromEdge(m, pt) < (int)Math.Ceiling(6 * s);
            bool overDock = onMonitor && ZoneOf(d, 40, 30).Contains(pt.X, pt.Y);
            bool popup = AnyPopupOpen && d == _at;
            if (atEdge || overDock && d.Revealed)
            {
                d.Revealed = true;
                d.RevealLeaveAt = 0;
            }
            else if (d.Revealed && !popup)
            {
                if (d.RevealLeaveAt == 0) d.RevealLeaveAt = t + 500;
                else if (t >= d.RevealLeaveAt) d.Revealed = false;
            }
            want = d.Revealed || popup;
        }
        else
        {
            d.Revealed = false;
        }
        if (want && !d.Panel.Wanted) d.Panel.Show();
        else if (!want && d.Panel.Wanted)
        {
            d.Panel.Hide();
            if (d == _at) HideTooltipNow();
        }
    }

    // ------------------------------------------------------------------ fullscreen games

    private void CheckFullscreen(bool now = false)
    {
        bool changed = false;
        foreach (var d in _docks)
        {
            bool raw = !BossActive && DetectFullscreen(d); // the boss key's spreadsheet fills the screen, but the dock stays
            // Switch only once the answer has been steady for a moment (0.5 s in, 1 s out),
            // so a window flashing past never makes the dock flicker.
            d.FullscreenVotes = raw == d.Fullscreen ? 0 : d.FullscreenVotes + 1;
            if (raw == d.Fullscreen || !now && d.FullscreenVotes < (raw ? 2 : 4)) continue;
            d.FullscreenVotes = 0;
            d.Fullscreen = raw;
            changed = true;
            string where = _docks.Count > 1 || Parking.Monitors().Count() > 1 ? $" on the monitor at {d.Rect.Left},{d.Rect.Top}" : "";
            Log.Write(raw ? $"Fullscreen app{where} ({d.Why}): dock steps aside" : $"Fullscreen app gone{where}: dock back");
            if (!raw) continue; // UpdateDockVisibility brings the dock back (unless a maximised window is in front)
            if (d == _at) { ClosePopups(); _tooltip.Hide(false); }
            d.Panel.Hide(false); // gone at once, not faded
        }

        // A game in use on a monitor without a dock counts for the keyboard and mouse too.
        nint fg = Native.GetForegroundWindow();
        bool playing = !BossActive && fg != 0 && GetPid(fg) != (uint)Environment.ProcessId && IsFullscreenWindow(fg);
        bool all = _docks.All(d => d.Fullscreen);
        bool hold = all || playing;
        _hookVotes = hold == _hooksOff ? 0 : _hookVotes + 1;
        Engine.SetQuiet(_docks.Where(d => d.Fullscreen).Select(d => d.Rect));
        if (all != _fullscreen)
        {
            _fullscreen = all;
            if (all) StopEffects();
            Engine.SetPaused(all);
            if (all) Native.TrimWorkingSet();
        }
        if (!all && _at.Fullscreen) UseDock(_docks.First(d => !d.Fullscreen));
        if (hold != _hooksOff && (now || all && changed || _hookVotes >= (hold ? 2 : 4)))
        {
            // In a game, unhook the keyboard and mouse entirely: nothing of ours watches or sends input.
            _hooksOff = hold;
            _hookVotes = 0;
            if (_hooks is not null)
            {
                _hooks.InterceptWinKey = _settings.WinKeyOpensLauncher && !hold;
                _hooks.SetSuspended(hold);
            }
        }
    }

    private bool _hooksOff, _buttonWasDown;
    private int _hookVotes;

    /// <summary>With the mouse hook off (a game on another monitor), clicks beside an open panel are noticed this way.</summary>
    private void WatchClicks()
    {
        if (!_hooksOff || _stack.Count == 0) { _buttonWasDown = true; return; }
        bool down = Native.GetAsyncKeyState(1) < 0 || Native.GetAsyncKeyState(2) < 0;
        if (down && !_buttonWasDown && Native.GetCursorPos(out var pt)) OnGlobalMouseDown(pt.X, pt.Y);
        _buttonWasDown = down;
    }

    private static bool DetectFullscreen(DockSlot d)
    {
        nint fg = Native.GetForegroundWindow();
        bool here = fg == 0 || Native.MonitorFromWindow(fg, Native.MONITOR_DEFAULTTONEAREST) == d.Monitor;
        // Windows' own signal: 2 = busy (a fullscreen app), 3 = Direct3D exclusive fullscreen, 4 = presentation mode.
        // It doesn't say on which monitor: with several only a game that owns its screen (3) is sure to be the one in use.
        if (Native.SHQueryUserNotificationState(out int state) == 0 && (state == 3 && here || state is 2 or 4 && Parking.Monitors().Count() == 1))
        {
            d.Why = $"Windows reports state {state}";
            return true;
        }

        if (fg != 0 && here)
        {
            if (GetPid(fg) == (uint)Environment.ProcessId) return d.Fullscreen; // our own launcher/menus have focus
            if (IsFullscreenWindow(fg))
            {
                d.Why = Native.GetClassName(fg);
                return true;
            }
        }

        // Focus may be on another monitor while a fullscreen video or game fills the dock's monitor.
        // Walk the windows from the top: the first real window on the dock's monitor decides.
        var m = d.Rect;
        bool found = false;
        uint own = (uint)Environment.ProcessId;
        Native.EnumWindows((h, _) =>
        {
            if (!Native.IsWindowVisible(h) || Native.IsIconic(h) || IsOverlay(h) || Native.IsCloaked(h)) return true;
            Native.GetWindowThreadProcessId(h, out uint pid);
            if (pid == own) return true;
            string cls = Native.GetClassName(h);
            if (cls is "Progman" or "WorkerW") return false; // reached the desktop
            if (!Native.GetWindowRect(h, out var r)) return true;
            if (r.Right <= m.Left || r.Left >= m.Right || r.Bottom <= m.Top || r.Top >= m.Bottom) return true;
            if (r.Width < 50 || r.Height < 50) return true;
            long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE);
            bool covers = r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
            if (!covers && (ex & Native.WS_EX_TOPMOST) != 0) return true; // small always-on-top window (picture-in-picture)
            found = IsFullscreenWindow(h);
            if (found) d.Why = cls;
            return false;
        }, 0);
        return found;
    }

    /// <summary>
    /// Is a maximised window behind the dock? Only windows that reach the dock's strip at the
    /// bottom count, from the top of the stack down: a dialog or small window floating above
    /// a maximised app doesn't bring the dock back, and a normal window down by the dock
    /// keeps it in front. The answer must hold for a moment before it changes anything,
    /// so windows opening and closing don't make the dock jump.
    /// </summary>
    private static void CheckMaximized(DockSlot d)
    {
        if (BossActive) { d.Maximized = false; return; }
        var strip = ZoneOf(d, 20, 8);
        bool zoomed = false;
        uint own = (uint)Environment.ProcessId;
        var mon = d.Rect;
        Native.EnumWindows((h, _) =>
        {
            if (!Native.IsWindowVisible(h) || Native.IsIconic(h) || IsOverlay(h) || Native.IsCloaked(h)) return true;
            Native.GetWindowThreadProcessId(h, out uint pid);
            if (pid == own) return true;
            string cls = Native.GetClassName(h);
            if (cls is "Progman" or "WorkerW") return false; // reached the desktop
            if (cls is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;
            if (Native.DwmGetWindowAttribute(h, Native.DWMWA_EXTENDED_FRAME_BOUNDS, out Native.RECT r, Marshal.SizeOf<Native.RECT>()) != 0
                && !Native.GetWindowRect(h, out r)) return true;
            if (r.Width < 50 || r.Height < 50) return true;
            if (r.Right <= strip.Left || r.Left >= strip.Right || r.Bottom <= strip.Top || r.Top >= strip.Bottom) return true; // doesn't reach the dock
            long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE);
            // Fills the screen like a maximised window, even if the app maximises its own way.
            const int tol = 8;
            bool fills = r.Left <= mon.Left + tol && r.Right >= mon.Right - tol && r.Top <= mon.Top + tol && r.Bottom >= mon.Bottom - tol;
            if (!fills && (ex & Native.WS_EX_TOPMOST) != 0) return true; // small always-on-top window (picture-in-picture)
            zoomed = Native.IsZoomed(h) || fills;
            return false;
        }, 0);

        if (zoomed == d.Maximized) { d.MaximizedVotes = 0; return; }
        if (++d.MaximizedVotes < 2) return; // the same answer twice in a row (about a third of a second)
        d.MaximizedVotes = 0;
        d.Maximized = zoomed;
    }

    /// <summary>
    /// Overlays (NVIDIA, Steam, Discord, Xbox Game Bar) are invisible, click-through
    /// windows the size of the screen. They must never count as fullscreen apps.
    /// </summary>
    private static bool IsOverlay(nint h)
    {
        long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE);
        if ((ex & (Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE)) != 0) return true;
        if ((ex & Native.WS_EX_LAYERED) != 0 && (ex & Native.WS_EX_TOPMOST) != 0) return true;
        return false;
    }

    /// <summary>Fills its whole monitor, has no title bar, isn't simply maximised and isn't an overlay or the desktop.</summary>
    private static bool IsFullscreenWindow(nint h)
    {
        if (IsOverlay(h)) return false;
        string cls = Native.GetClassName(h);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Windows.UI.Core.CoreWindow") return false;
        if (!Native.GetWindowRect(h, out var r)) return false;
        var m = Native.GetMonitorInfo(Native.MonitorFromWindow(h, Native.MONITOR_DEFAULTTONEAREST)).rcMonitor;
        if (!(r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom)) return false;
        // The taskbar auto-hides, so maximised windows fill the screen too; they keep the dock.
        if (Native.IsZoomed(h)) return false;
        long style = Native.GetWindowLongPtr(h, Native.GWL_STYLE);
        return (style & Native.WS_CAPTION) != Native.WS_CAPTION;
    }

    // ------------------------------------------------------------------ main window messages

    private nint MainProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        try
        {
            if (msg == _shellHookMsg && _shellHookMsg != 0)
            {
                if ((int)wParam == HSHELL_GETMINRECT) return MinimizeTarget(lParam);
                _windows.OnShellHook((int)wParam, lParam);
                return 0;
            }
            if (msg == _taskbarCreatedMsg && _taskbarCreatedMsg != 0)
            {
                // Explorer restarted: hide its new taskbar again.
                if (_settings.ReplaceTaskbar) TaskbarControl.Enforce();
                return 0;
            }
            if (msg == _playMsg && _playMsg != 0)
            {
                if ((int)wParam == 100) OpenEffects();
                else if ((int)wParam == 105) OpenSettings();
                else if ((int)wParam is >= 106 and <= 115) TryExtra((int)wParam);
                else if ((int)wParam > 100) { if (_tracing) TryOut((int)wParam); }
                else if ((int)wParam >= 0 && (int)wParam < EffectList.Length) Demo(EffectList[(int)wParam].Key);
                return 0;
            }
            switch (msg)
            {
                case Native.WM_COPYDATA when _drops is not null:
                    return _drops.Receive(lParam, _dropDock.View);
                case InputHooks.WM_HOOK_WINKEY:
                    if (!_fullscreen) { if (_stack.Count == 0) UseDock(DockAtPointer()); ToggleLauncher(); }
                    return 0;
                case InputHooks.WM_HOOK_WINNUM:
                    if (!_fullscreen) { if (_stack.Count == 0) UseDock(DockAtPointer()); _dockView.ActivateSlot((int)wParam); }
                    return 0;
                case InputHooks.WM_HOOK_SWITCH:
                    OnSwitchKey((InputHooks.Switch)(int)wParam);
                    return 0;
                case InputHooks.WM_HOOK_WINV:
                    if (!_fullscreen && !BossActive) { if (_stack.Count == 0) UseDock(DockAtPointer()); OpenClipboard(); }
                    return 0;
                case InputHooks.WM_HOOK_MOUSEDOWN:
                    OnGlobalMouseDown(Native.LoWordSigned(lParam), Native.HiWordSigned(lParam));
                    if ((uint)wParam == Native.WM_LBUTTONDOWN)
                    {
                        ArmGenieAt(Native.LoWordSigned(lParam), Native.HiWordSigned(lParam));
                        ArmCloseAt(Native.LoWordSigned(lParam), Native.HiWordSigned(lParam));
                    }
                    return 0;
                case InputHooks.WM_HOOK_MOUSEUP:
                    Engine.GenieReleased();
                    CloseReleased();
                    return 0;
                case InputHooks.WM_HOOK_ALTF4:
                    ArmClose(Native.GetForegroundWindow(), null, byUser: false);
                    return 0;
                case WM_CATALOG_LOADED:
                    OnCatalogLoaded();
                    return 0;
                case WM_CHECK_FOCUS:
                    CheckFocus();
                    return 0;
                case Native.WM_HOTKEY:
                    if ((int)wParam == HotkeyScreenshot) TakeScreenshot();
                    else if ((int)wParam == HotkeyUndoClose && !_fullscreen) UndoClose();
                    else OnToolHotkey((int)wParam);
                    return 0;
                case Native.WM_DISPLAYCHANGE:
                case Native.WM_DPICHANGED:
                    // Not in the middle of whatever is going on: docks may go.
                    Post(OnMonitorsChanged);
                    SettleSoon(1500);
                    return 0;
                case 0x0218 /* WM_POWERBROADCAST */ when (int)wParam is 0x07 or 0x12:
                    Log.Write("Awake again");
                    SettleSoon(2500);
                    break;
                case 0x0011 /* WM_QUERYENDSESSION */:
                    EndAllMinis(); // signing out: apps save where their windows are
                    break;
                case Native.WM_SETTINGCHANGE:
                    if ((int)wParam == Native.SPI_SETDESKWALLPAPER) LoadWallpaper();
                    Ui.ResetAccent();
                    MarkAllDirty();
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Main window message 0x{msg:X4} failed: {ex}");
        }
        return Native.DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void OnCatalogLoaded()
    {
        if (!_settings.PinsInitialized)
        {
            _settings.Pinned = _catalog.DefaultPins();
            _settings.PinsInitialized = true;
            SaveSettings();
        }
        _catalog.MarkChanged();
        _windows.Refresh();
        _pinsVersion++;
        MarkAllDirty();
    }

    /// <summary>
    /// The dock follows you between monitors: push the mouse against the bottom edge of
    /// another screen for a moment and it moves there, the way the Mac dock does.
    /// </summary>
    private int _engineFailures;

    /// <summary>
    /// The glass keeps failing on the monitor the dock moved to: rather than stay
    /// invisible there, go back to the main monitor.
    /// </summary>
    private void EngineFailedOnMonitor()
    {
        nint primary = Native.MonitorFromPoint(new Native.POINT(0, 0), Native.MONITOR_DEFAULTTOPRIMARY);
        if (++_engineFailures < 3 || _docks[0].Monitor == primary) return;
        _engineFailures = 0;
        Log.Write("The dock can't draw on this monitor: back to the main one");
        _docks[0].Monitor = primary;
        OnDisplayChanged();
    }

    private void CheckMonitorSwitch(long t)
    {
        if (_settings.DockMonitor != "follow") { _switchAt = 0; return; }
        Native.GetCursorPos(out var pt);
        nint hmon = Native.MonitorFromPoint(pt, Native.MONITOR_DEFAULTTONEAREST);
        if (hmon == 0 || hmon == _at.Monitor || !Native.TryGetMonitorInfo(hmon, out var mi)
            || FromEdge(mi.rcMonitor, pt) >= (int)Math.Ceiling(2 * Scale))
        {
            _switchAt = 0;
            return;
        }
        if (_switchAt == 0) _switchAt = t + 300;
        else if (t >= _switchAt)
        {
            _switchAt = 0;
            if (FullscreenAt(hmon)) return; // a game there keeps its screen
            _at.Monitor = hmon;
            _at.Fullscreen = _at.Maximized = false;
            Log.Write($"Dock moved to the monitor at {mi.rcMonitor.Left},{mi.rcMonitor.Top}");
            OnDisplayChanged();
            CheckFullscreen(now: true);
            _at.Revealed = true; // it arrives showing, even over a maximised window
        }
    }

    // ------------------------------------------------------------------ genie

    private Native.WinEventProc? _winEventProc;
    private nint _winEventHook;
    private nint _genieRestoring;

    private void ApplyGenie()
    {
        bool on = _settings.GenieMinimize;
        Engine.GenieEnabled = on;
        if (on) MinimizeAnimation.Disable();
        else MinimizeAnimation.Restore();
    }

    private void OnWinEvent(nint hook, uint ev, nint hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 || hwnd == 0) return;
        try
        {
            if (ev is 0x000A or 0x000B) OnMoveSize(ev == 0x000A, hwnd);
            else if (ev == Native.EVENT_SYSTEM_MINIMIZESTART) OnMinimizeStart(hwnd, time);
            else if (hwnd != _genieRestoring) Engine.GenieForget(hwnd); // restored some other way
        }
        catch (Exception ex)
        {
            Log.Write($"Minimise event: {ex.Message}");
        }
    }

    /// <summary>A window is minimising: catch its picture and pour it into its dock icon.</summary>
    private void OnMinimizeStart(nint hwnd, uint time)
    {
        if (!_settings.GenieMinimize || _fullscreen || !Engine.Ready) return;
        var w = _windows.Windows.FirstOrDefault(x => x.Handle == hwnd);
        var app = w?.App ?? _catalog.ForWindow(ShellInterop.WindowAppId(hwnd), Native.GetProcessPath(GetPid(hwnd))?.ToLowerInvariant());
        var dock = DockFor(hwnd);
        if (Engine.GenieGo(hwnd)) // it was ready and waiting: just let it fly
        {
            dock.View.GenieOpen(app);
            return;
        }
        if (!WindowRestoreRect(hwnd, out var rect)) return;
        if (!Engine.GenieCapture(hwnd, rect, time)) return;
        var icon = GenieTarget(dock, app);
        if (Engine.GenieStart(hwnd, icon, restore: false, () => dock.View.Receive(app))) dock.View.GenieOpen(app);
    }

    /// <summary>
    /// Windows only reports a minimise once the window is already gone, so starting the
    /// genie then shows the desktop for a frame. Pressing a minimise button gets the
    /// genie ready first: an identical picture of the window goes on top (clicks pass
    /// through it), and when the window drops away underneath the animation starts from it.
    /// </summary>
    private void ArmGenieAt(int x, int y)
    {
        if (!_settings.GenieMinimize || _fullscreen || !Engine.Ready) return;
        var pt = new Native.POINT(x, y);
        nint hwnd = Native.GetAncestor(Native.WindowFromPoint(pt), Native.GA_ROOT);
        if (hwnd == 0 || GetPid(hwnd) == (uint)Environment.ProcessId || Native.IsIconic(hwnd)) return;
        if (Native.SendMessageTimeoutW(hwnd, Native.WM_NCHITTEST, 0, Native.MakeLParam(x, y), Native.SMTO_ABORTIFHUNG, 40, out nint hit) == 0
            || (int)hit != Native.HTMINBUTTON) return;
        ArmGenie(hwnd);
    }

    private bool ArmGenie(nint hwnd)
    {
        if (Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_EXTENDED_FRAME_BOUNDS, out Native.RECT rect, Marshal.SizeOf<Native.RECT>()) != 0) return false;
        if (rect.Right - rect.Left < 40 || rect.Bottom - rect.Top < 40) return false;
        var w = _windows.Windows.FirstOrDefault(x => x.Handle == hwnd);
        var app = w?.App ?? _catalog.ForWindow(ShellInterop.WindowAppId(hwnd), Native.GetProcessPath(GetPid(hwnd))?.ToLowerInvariant());
        var dock = DockFor(hwnd);
        return Engine.GenieArm(hwnd, rect, GenieTarget(dock, app), () => dock.View.Receive(app));
    }

    /// <summary>Minimises a window from the dock, with the genie ready before it disappears.</summary>
    public static void MinimizeWindow(TrackedWindow w)
    {
        var app = Current;
        if (MiniBack(w)) return; // a click on the icon of a mini window wants the window
        if (app._settings.GenieMinimize && !app._fullscreen && app.Engine.Ready && app.ArmGenie(w.Handle))
        {
            Native.DwmFlush(); // the picture is on screen before the window goes
        }
        w.Minimize();
    }

    private static uint GetPid(nint hwnd)
    {
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        return pid;
    }

    /// <summary>The app's icon on the dock, or the middle of the dock if it isn't there.</summary>
    private static Native.RECT GenieTarget(DockSlot dock, AppEntry app)
    {
        if (dock.View.IconScreenRect(app, out var r)) return r;
        int cx = (dock.Rect.Left + dock.Rect.Right) / 2, cy = (dock.Rect.Top + dock.Rect.Bottom) / 2, s = (int)(20 * dock.Scale), m = (int)(32 * dock.Scale);
        (cx, cy) = Edge switch
        {
            Edge.Top => (cx, dock.Rect.Top + m),
            Edge.Left => (dock.Rect.Left + m, cy),
            Edge.Right => (dock.Rect.Right - m, cy),
            _ => (cx, dock.Rect.Bottom - m),
        };
        return new Native.RECT(cx - s, cy - s, cx + s, cy + s);
    }

    /// <summary>Where the window sits when shown (its maximised or normal rectangle), without the invisible resize border.</summary>
    private static bool WindowRestoreRect(nint hwnd, out Native.RECT rect)
    {
        rect = default;
        var wp = new Native.WINDOWPLACEMENT { length = (uint)Marshal.SizeOf<Native.WINDOWPLACEMENT>() };
        if (!Native.GetWindowPlacement(hwnd, ref wp)) return false;
        if ((wp.flags & Native.WPF_RESTORETOMAXIMIZED) != 0)
        {
            var mi = Native.GetMonitorInfo(Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST));
            rect = mi.rcWork;
        }
        else
        {
            var r = wp.rcNormalPosition;
            int b = (int)Math.Round(7 * ScaleOf(MonitorRect(r))); // Windows 10/11's invisible resize border
            rect = new Native.RECT(r.Left + b, r.Top, r.Right - b, r.Bottom - b);
        }
        return rect.Right - rect.Left > 40 && rect.Bottom - rect.Top > 40;
    }

    /// <summary>
    /// Brings a minimised window back out of its icon with the genie (true), or returns
    /// false so the caller restores it the plain way.
    /// </summary>
    public static bool GenieRestore(TrackedWindow w)
    {
        var app = Current;
        if (!app._settings.GenieMinimize || app._fullscreen || !app.Engine.GenieHasSnapshot(w.Handle)) return false;
        app._genieRestoring = w.Handle;
        var dock = app.DockFor(w.Handle);
        bool ok = app.Engine.GenieStart(w.Handle, GenieTarget(dock, w.App), restore: true, () =>
        {
            w.Activate();
            app._genieRestoring = 0;
            dock.View.Receive(w.App);
        });
        if (!ok) app._genieRestoring = 0;
        else
        {
            dock.View.GenieOpen(w.App);
            // Whatever happens to the animation, the window comes back.
            Task.Delay(1500).ContinueWith(_ => Post(() =>
            {
                // Only if this restore is still the one pending: the window may have been minimised again since.
                if (app._genieRestoring != w.Handle || !Native.IsIconic(w.Handle)) return;
                Log.Write($"Genie restore of {w.App.Name} didn't finish: restoring it directly");
                app._genieRestoring = 0;
                w.Activate();
            }));
        }
        return ok;
    }

    private const int HSHELL_GETMINRECT = 5;
    private bool _minRectLogged;

    /// <summary>
    /// Windows asks the shell where a window minimises to (and restores from). Answering
    /// with the app's dock icon makes the system's own animation fly into the dock.
    /// The pointer is probed and written through the process-memory calls, so a bad one
    /// fails safely instead of crashing.
    /// </summary>
    private unsafe nint MinimizeTarget(nint info)
    {
        if (info == 0 || _fullscreen) return 0;
        try
        {
            ShellHookInfo shi;
            nint self = Native.GetCurrentProcess();
            if (!Native.ReadProcessMemory(self, info, &shi, sizeof(ShellHookInfo), out _)) return 0;
            nint target = shi.hwnd;
            var w = _windows.Windows.FirstOrDefault(x => x.Handle == target);
            if (w is null) return 0;
            var dock = DockFor(target);
            if (!dock.View.IconScreenRect(w.App, out var r)) return 0;
            shi.rc = r;
            if (!Native.WriteProcessMemory(self, info, &shi, sizeof(ShellHookInfo), out _)) return 0;
            dock.View.Receive(w.App);
            if (!_minRectLogged)
            {
                _minRectLogged = true;
                Log.Write($"Minimise animation aimed at the dock ({w.App.Name})");
            }
            return 1;
        }
        catch (Exception ex)
        {
            Log.Write($"Minimise target failed: {ex.Message}");
            return 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ShellHookInfo
    {
        public nint hwnd;
        public Native.RECT rc;
    }

    private void OnDisplayChanged()
    {
        Log.Write("Display changed");
        ClosePopups();
        UpdateMonitor();
        SyncDocks();
        Engine.Reset(); // the capture output may have changed
        _nextEngineRetry = Environment.TickCount64 + 300;
        LoadWallpaper();
        LayoutDock();
        if (_settings.ReplaceTaskbar) TaskbarControl.Enforce();
        MarkAllDirty();
    }

    // ------------------------------------------------------------------ popups

    public static bool AnyPopupOpen => Current._stack.Count > 0;

    /// <summary>How tall a panel above the dock can be (DIPs) without covering the dock or leaving the screen.</summary>
    public static float SpaceAboveDock
    {
        get
        {
            var app = Current;
            float s = app.Scale;
            var m = app._monitor;
            return Edge switch
            {
                Edge.Top => (m.Bottom - app.DockFace) / s - 28,
                Edge.Left or Edge.Right => m.Height / s - 32,
                _ => (app.DockFace - m.Top) / s - 28,
            };
        }
    }
    public static bool TooltipVisible => Current._tooltip.Wanted;

    private int DockFace => _dockView.FaceScreen;
    /// <summary>The middle of the dock's screen, along the dock.</summary>
    private int DockMiddle => Edge is Edge.Left or Edge.Right ? (_monitor.Top + _monitor.Bottom) / 2 : (_monitor.Left + _monitor.Right) / 2;
    /// <summary>Where along the dock this panel is: another one that takes its place opens there.</summary>
    public static int AnchorOf(GlassPanel p) => Edge is Edge.Left or Edge.Right ? p.ToScreen(p.Glass.Center).Y : p.ToScreen(p.Glass.Center).X;

    /// <summary>Opens a popup above the dock (closing others), or closes it if it is already open.</summary>
    public static void TogglePopup(GlassPanel panel, int anchorX)
    {
        var app = Current;
        if (app._stack.Contains(panel) && panel.Wanted)
        {
            ClosePopups();
            return;
        }
        // A click on the dock that closed this popup a moment ago (via the mouse hook) shouldn't reopen it.
        if (app._lastClosedPanel == panel && Environment.TickCount64 - app._lastClosedAt < 250) return;
        app.Open(panel, Placement.AboveDock, new Native.POINT(anchorX, 0), child: false);
    }

    private GlassPanel? _lastClosedPanel;
    private long _lastClosedAt;

    private void Open(GlassPanel panel, Placement placement, Native.POINT anchor, bool child)
    {
        HideTooltip();
        if (!child) CloseAllExcept(null);
        else
        {
            // A child replaces any other child (only the bottom popup is kept).
            while (_stack.Count > 1) CloseTop();
            if (_stack.Count == 1 && _stack[0] == panel) CloseTop();
        }
        var view = (PopupView)panel.View;
        view.Placement = placement;
        view.Anchor = anchor;
        Place(panel, view);
        _stack.Add(panel);
        _popupOpenedAt = Environment.TickCount64;
        panel.Dirty = true;
        panel.Show();
    }

    /// <summary>
    /// Lets the glass spring to the view's new size. The window takes the larger of the old
    /// and new size for the whole glide, so only the glass moves, not the window.
    /// </summary>
    private bool GlideSize(GlassPanel panel, PopupView view, float dt)
    {
        var want = view.Measure();
        if (view.PlacedSize == Vector2.Zero)
        {
            Place(panel, view);
            return false;
        }
        if (want != view.WantSize)
        {
            view.WantSize = want;
            view.SizeW.Target = want.X;
            view.SizeH.Target = want.Y;
            var room = Vector2.Max(view.Envelope, view.PlacedSize);
            if (Vector2.Max(room, want) != room) room = Vector2.Max(room, want) + new Vector2(6, 6);
            view.Envelope = room;
            view.Resizing = true;
        }
        if (!view.Resizing) return false;
        bool moving = view.SizeW.Step(dt) | view.SizeH.Step(dt);
        var size = Vector2.Min(new Vector2(view.SizeW, view.SizeH), view.Envelope);
        if (!moving)
        {
            // Keep the window as it is: resizing it again here flashes the old frame for a
            // moment. The extra room is see-through and lets clicks pass, and the window
            // goes back to its snug size the next time the panel opens.
            view.Resizing = false;
            Place(panel, view, want, view.Envelope);
            return false;
        }
        Place(panel, view, size, view.Envelope);
        return true;
    }

    /// <summary>Places a popup at its measured size, with no glide (opening, re-anchoring).</summary>
    private void Place(GlassPanel panel, PopupView view)
    {
        var size = view.Measure();
        view.WantSize = size;
        view.SizeW.Snap(size.X);
        view.SizeH.Snap(size.Y);
        view.Resizing = false;
        view.Envelope = size;
        Place(panel, view, size, size);
    }

    private (float X, float Y, Vector2 Origin) Locate(PopupView view, Vector2 size)
    {
        float s = view.OwnScale ?? Scale;
        var on = view.OwnScreen ?? _monitor;
        float monL = on.Left / s, monT = on.Top / s, monR = on.Right / s, monB = on.Bottom / s;
        float gx, gy;
        Vector2 origin;
        switch (view.Placement)
        {
            case Placement.AtPoint:
            {
                gx = view.Anchor.X / s;
                gy = view.Anchor.Y / s;
                if (gy + size.Y > (Edge == Edge.Bottom && on.Equals(_monitor) ? DockFace / s : monB) - 8) gy -= size.Y; // open upward near the dock
                origin = new Vector2(0, 0);
                break;
            }
            case Placement.TopCenter:
                return ((monL + monR - size.X) / 2, monT + view.AnchorGap, new Vector2(size.X / 2, 0));
            case Placement.Center:
                gx = (monL + monR - size.X) / 2;
                gy = (monT + monB - size.Y) / 2;
                origin = size / 2;
                break;
            default:
            {
                // Anchor.X is a place along the dock, Anchor.Y the side of it that faces the screen.
                float face = view.Anchor.Y != 0 ? view.Anchor.Y / s : DockFace / s, at = view.Anchor.X / s, gap = view.AnchorGap;
                bool tall = Edge is Edge.Left or Edge.Right;
                gx = tall ? Edge == Edge.Left ? face + gap : face - gap - size.X : at - size.X / 2;
                gy = tall ? at - size.Y / 2 : Edge == Edge.Top ? face + gap : face - gap - size.Y;
                origin = Edge switch
                {
                    Edge.Top => new Vector2(0, -gap),
                    Edge.Left => new Vector2(-gap, 0),
                    Edge.Right => new Vector2(size.X + gap, 0),
                    _ => new Vector2(0, size.Y + gap),
                };
                break;
            }
        }
        gx = Math.Clamp(gx, monL + 8, MathF.Max(monL + 8, monR - 8 - size.X));
        gy = Math.Clamp(gy, monT + 8, MathF.Max(monT + 8, monB - 8 - size.Y));
        if (view.Placement == Placement.AboveDock)
        {
            if (Edge is Edge.Left or Edge.Right) origin.Y = view.Anchor.X / s - gy;
            else origin.X = view.Anchor.X / s - gx;
        }
        return (gx, gy, origin);
    }

    private void Place(GlassPanel panel, PopupView view, Vector2 size, Vector2 envelope)
    {
        float s = view.OwnScale ?? Scale, m = PopupView.Margin;
        panel.Scale = s;
        view.PlacedSize = size;
        var (ex, ey, _) = Locate(view, envelope);
        var (gx, gy, origin) = Locate(view, size);
        int left = (int)MathF.Floor((ex - m) * s), top = (int)MathF.Floor((ey - m) * s);
        int w = (int)MathF.Ceiling((envelope.X + 2 * m) * s), h = (int)MathF.Ceiling((envelope.Y + 2 * m) * s);
        panel.SetBounds(new Native.RECT(left, top, left + w, top + h));
        float offX = gx - left / s, offY = gy - top / s;
        panel.SetGlass(new RectF(offX, offY, size.X, size.Y), view.CornerRadius);
        panel.ZoomOrigin = new Vector2(offX + origin.X, offY + origin.Y);
    }

    private void CloseTop()
    {
        var p = _stack[^1];
        _stack.RemoveAt(_stack.Count - 1);
        p.Hide();
        _lastClosedPanel = p;
        _lastClosedAt = Environment.TickCount64;
    }

    private void CloseAllExcept(GlassPanel? keep)
    {
        for (int i = _stack.Count - 1; i >= 0; i--)
        {
            if (_stack[i] == keep) continue;
            var p = _stack[i];
            _stack.RemoveAt(i);
            p.Hide();
            _lastClosedPanel = p;
            _lastClosedAt = Environment.TickCount64;
        }
    }

    public static void ClosePopups()
    {
        Current.CloseAllExcept(null);
        Current.HideTooltipNow();
    }

    /// <summary>Closes context menus but leaves the popup they came from.</summary>
    public static void CloseMenus()
    {
        var app = Current;
        if (app._stack.Count > 0 && app._stack[^1] == app._menu) app.CloseTop();
    }

    public static void ToggleLauncher()
    {
        var app = Current;
        if (app._stack.Contains(app._launcher))
        {
            ClosePopups();
            return;
        }
        ((LauncherView)app._launcher.View).Reset();
        app.Open(app._launcher, Placement.AboveDock, new Native.POINT(app.DockMiddle, 0), child: false);
    }

    public static void OpenSettings()
    {
        var app = Current;
        app.Open(app._settingsPanel, Placement.AboveDock, new Native.POINT(app.DockMiddle, 0), child: false);
    }

    public static void OpenEffects()
    {
        var app = Current;
        app.Open(app._effectsPanel, Placement.AboveDock, new Native.POINT(app.DockMiddle, 0), child: false);
    }

    public static void ShowPreviews(AppEntry entry, int anchorX)
    {
        var app = Current;
        if (BossActive) return;
        if (app._stack.Contains(app._preview))
        {
            // A click on the app whose previews opened on hover keeps them open (no flicker).
            if (app._previewByHover && ((PreviewView)app._preview.View).CurrentApp == entry)
            {
                app._previewByHover = false;
                return;
            }
            ClosePopups();
            return;
        }
        app._previewByHover = false;
        ((PreviewView)app._preview.View).SetApp(entry);
        app.Open(app._preview, Placement.AboveDock, new Native.POINT(anchorX, 0), child: false);
    }

    /// <summary>Opens a pinned folder's stack above the dock, or closes it if it's already open.</summary>
    public static void ShowStack(AppEntry folder, int anchorX)
    {
        var app = Current;
        var view = (StackView)app._folderStack.View;
        if (app._stack.Contains(app._folderStack) && view.Folder == folder)
        {
            ClosePopups();
            return;
        }
        view.SetFolder(folder);
        app.Open(app._folderStack, Placement.AboveDock, new Native.POINT(anchorX, 0), child: false);
    }

    /// <summary>Offers files to a phone on the same network, and shows the code to scan.</summary>
    public static void SendToPhone(IReadOnlyList<string> paths, int anchorX)
    {
        PhoneShare.Start(paths);
        ShowPhone(anchorX);
    }

    /// <summary>Opens the panel of the current phone share above the dock.</summary>
    public static void ShowPhone(int anchorX)
    {
        if (PhoneShare.Current is not { } share) return;
        ((PhoneView)Current._phone.View).Set(share);
        Current.Open(Current._phone, Placement.AboveDock, new Native.POINT(anchorX, 0), child: false);
    }

    /// <summary>
    /// Window previews from resting the mouse on a dock app, like the Windows 11 taskbar.
    /// Moving to another app switches them in place; leaving both the dock app and the
    /// previews closes them after a moment.
    /// </summary>
    public static void HoverPreview(AppEntry entry, int anchorX)
    {
        var app = Current;
        if (BossActive) return;
        var view = (PreviewView)app._preview.View;
        if (app._stack.Contains(app._preview))
        {
            if (!app._previewByHover || view.CurrentApp == entry) return;
            view.SetApp(entry);
            view.Anchor = new Native.POINT(anchorX, 0);
            app.Place(app._preview, view);
            app._preview.Dirty = true;
            app._previewLeaveAt = 0;
            return;
        }
        if (app._stack.Count > 0 || !app._dock.IsShown) return; // another popup is open: leave it
        view.SetApp(entry);
        app.Open(app._preview, Placement.AboveDock, new Native.POINT(anchorX, 0), child: false);
        app._previewByHover = true;
        app._previewLeaveAt = 0;
    }

    public static bool HoverPreviewOpen => Current._previewByHover && Current._stack.Contains(Current._preview);

    private void CheckHoverPreview(long t)
    {
        if (!_previewByHover) return;
        if (!_stack.Contains(_preview)) { _previewByHover = false; return; }
        Native.GetCursorPos(out var pt);
        var b = _preview.Bounds;
        var view = (PreviewView)_preview.View;
        bool inside = (pt.X >= b.Left && pt.X < b.Right && pt.Y >= b.Top && pt.Y < b.Bottom)
                      || (view.CurrentApp is not null && _dockView.HoveredApp == view.CurrentApp);
        if (inside) { _previewLeaveAt = 0; return; }
        if (_previewLeaveAt == 0) { _previewLeaveAt = t + 380; return; }
        if (t >= _previewLeaveAt)
        {
            _previewByHover = false;
            _previewLeaveAt = 0;
            CloseAllExcept(null);
        }
    }

    public static void ShowMenuAboveDock(List<MenuItem> items, int anchorX)
    {
        var app = Current;
        var view = (MenuView)app._menu.View;
        view.SetItems(items);
        (view.OwnScreen, view.OwnScale) = (null, null);
        app.Open(app._menu, Placement.AboveDock, new Native.POINT(anchorX, 0), child: false);
    }

    /// <summary>A menu at a point, on top of the current popup (which stays open).</summary>
    public static void ShowMenuAt(List<MenuItem> items, Native.POINT screen)
    {
        var app = Current;
        var view = (MenuView)app._menu.View;
        view.SetItems(items);
        var at = new Vector2(screen.X, screen.Y);
        (view.OwnScreen, view.OwnScale) = (MonitorAt(at), ScaleAt(at));
        bool child = app._stack.Count > 0 && app._stack[^1] != app._menu || app._stack.Count > 1;
        app.Open(app._menu, Placement.AtPoint, screen, child);
    }

    /// <summary>A click anywhere on screen (from the mouse hook): close popups it landed outside of.</summary>
    private void OnGlobalMouseDown(int x, int y)
    {
        if (_stack.Count == 0) return;
        // Clicks on the dock are handled by the dock itself (it toggles its popups).
        if (_dock.ContainsScreenPoint(x, y)) return;
        for (int i = _stack.Count - 1; i >= 0; i--)
        {
            if (_stack[i].ContainsScreenPoint(x, y))
            {
                // Inside a lower popup: close the ones above it.
                while (_stack.Count - 1 > i) CloseTop();
                return;
            }
        }
        if (_stack[^1] == _phone && ((PhoneView)_phone.View).OnPrompt(x, y)) return;
        ClosePopups();
    }

    /// <summary>An activatable popup lost focus: close everything unless focus moved to another of our panels.</summary>
    public static void PopupDeactivated() => Native.PostMessageW(Current._hwnd, WM_CHECK_FOCUS, 0, 0);

    private void CheckFocus()
    {
        if (_stack.Count == 0) return;
        if (Environment.TickCount64 - _popupOpenedAt < 300) return; // focus settling just after opening
        nint fg = Native.GetForegroundWindow();
        if (_panels.Any(p => p.InputHandle == fg)) return;
        ClosePopups();
    }

    // ------------------------------------------------------------------ tooltip

    public static void ShowTooltip(string text, int anchorX, int topY)
    {
        var app = Current;
        if (app._fullscreen) return;
        var view = (TooltipView)app._tooltip.View;
        view.SetText(text);
        view.Placement = Placement.AboveDock;
        view.Anchor = new Native.POINT(anchorX, topY);
        view.AnchorGap = 10;
        app.Place(app._tooltip, view);
        app._tooltipHideAt = 0;
        if (!app._tooltip.Wanted) app._tooltip.Show();
    }

    public static void HideTooltip()
    {
        var app = Current;
        if (app._tooltip.Wanted && app._tooltipHideAt == 0) app._tooltipHideAt = Environment.TickCount64 + 60;
    }

    private void HideTooltipNow()
    {
        _tooltipHideAt = 0;
        _tooltip.Hide();
    }

    public static void ShowToast(string text) => Current.Toast(text);

    /// <summary>A confirmation card above the middle of the dock, gone after a moment.</summary>
    public static void ShowOsd(string glyph, string title, string sub, bool on)
    {
        var app = Current;
        // With a panel open, the control itself shows the change; a card on top would only cover it.
        if (app._fullscreen || app._stack.Count > 0) return;
        var view = (OsdView)app._osd.View;
        view.Set(glyph, title, sub, on);
        view.Placement = Placement.AboveDock;
        view.Anchor = new Native.POINT(app.DockMiddle, 0);
        view.AnchorGap = 22;
        app.Place(app._osd, view);
        app._osdHideAt = Environment.TickCount64 + 1600;
        if (!app._osd.Wanted) app._osd.Show();
    }

    private void Toast(string text)
    {
        ShowTooltip(text, DockMiddle, DockFace);
        _tooltipHideAt = Environment.TickCount64 + 2500;
    }

    // ------------------------------------------------------------------ pins

    public static bool IsPinned(AppEntry app) => Settings.Pinned.Any(id => id.Equals(app.Id, StringComparison.OrdinalIgnoreCase));

    public static void Pin(AppEntry app)
    {
        if (IsPinned(app)) return;
        Settings.Pinned.Add(app.Id);
        Current._pinsVersion++;
        SaveSettings();
        Current.StampOn(app);
    }

    public static void Unpin(AppEntry app)
    {
        Settings.Pinned.RemoveAll(id => id.Equals(app.Id, StringComparison.OrdinalIgnoreCase));
        Current._pinsVersion++;
        SaveSettings();
    }

    public static void SetPinOrder(List<string> ids)
    {
        // Keep pins that aren't shown (not installed right now) at the end.
        var rest = Settings.Pinned.Where(p => !ids.Contains(p, StringComparer.OrdinalIgnoreCase)).ToList();
        Settings.Pinned = ids.Concat(rest).ToList();
        Current._pinsVersion++;
        SaveSettings();
    }

    public static void BounceApp(AppEntry app)
    {
        foreach (var d in Current._docks) d.Panel.Dirty = true;
    }

    // ------------------------------------------------------------------ settings

    public static void SaveSettings()
    {
        var app = Current;
        app._settings.Save();
        app._settingsStamp = Json.Stamp(AppSettings.FilePath);
    }

    public static void SaveLook()
    {
        var app = Current;
        Json.Save(GlassLook.FilePath, app._look);
        app._lookStamp = Json.Stamp(GlassLook.FilePath);
    }

    /// <summary>Applies changed settings right away.</summary>
    public static void ApplySettings()
    {
        var app = Current;
        var s = app._settings;
        string before = L.Current;
        L.SetLanguage(s.Language);
        SystemStatus.SetStartWithWindows(s.StartWithWindows);
        if (s.ReplaceTaskbar) TaskbarControl.Enforce();
        else TaskbarControl.Restore();
        if (app._hooks is not null) app._hooks.InterceptWinKey = s.WinKeyOpensLauncher && !app._hooksOff;
        if (app._shownAs != (s.GlassShows, s.GlassColor)) app.ApplyCaptureMode();
        app.ApplyGenie();
        app.ApplyExtras();
        app.LayoutDock();
        MarkAllDirty();
        if (before != L.Current) Log.Write($"Language: {L.Current}");
    }

    /// <summary>Resizes the dock after an icon-size change.</summary>
    public static void RelayoutDock()
    {
        Current.LayoutDock();
        MarkAllDirty();
    }

    /// <summary>The setting for where the dock is changed: it moves back to the main monitor, or gets company on the others.</summary>
    public static void DockMonitorChanged()
    {
        var app = Current;
        if (app._settings.DockMonitor != "follow") app._docks[0].Monitor = 0;
        app.OnDisplayChanged();
    }

    public static void MarkAllDirty()
    {
        foreach (var p in Current._panels) p.Dirty = true;
    }

    // ------------------------------------------------------------------ actions

    public static void TakeScreenshot()
    {
        var app = Current;
        app.HideTooltipNow();
        string? path = null;
        try
        {
            path = app.Engine.Screenshot(app._monitor);
        }
        catch (Exception ex)
        {
            Log.Write($"Screenshot failed: {ex}");
        }
        if (path is null) return;
        Log.Write($"Screenshot: {path}");
        app.Toast(L.T("screenshot.saved"));
        try
        {
            Process.Start("explorer.exe", $"/select,\"{path}\"");
        }
        catch (Exception ex)
        {
            Log.Write($"Could not show the screenshot: {ex.Message}");
        }
    }

    private const string TourPage = "https://myklewz.github.io/Glar/", Readme = "https://github.com/Myklewz/Glar#readme";

    /// <summary>Opens the page that shows everything Glar does. After installing, only if the page is really there.</summary>
    public static void OpenTour(bool installed = false)
    {
        Task.Run(async () =>
        {
            bool there = false;
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
                using var ask = new HttpRequestMessage(HttpMethod.Head, TourPage);
                there = (await http.SendAsync(ask)).IsSuccessStatusCode;
            }
            catch (Exception ex) { Log.Write($"The features page: {ex.Message}"); }
            if (installed && !there) return;
            SystemStatus.OpenUri(there ? installed ? TourPage + "?installed" : TourPage : Readme);
        });
    }

    public static void FinishWelcome()
    {
        Settings.WelcomeShown = true;
        SaveSettings();
        ClosePopups();
    }

    /// <summary>Installs for this user, turns on start with Windows, and hands over to the installed copy.</summary>
    public static void InstallAndRestart()
    {
        if (!Installer.Install())
        {
            Current.Toast(L.T("install.failed"));
            return;
        }
        Settings.WelcomeShown = true;
        Settings.TourPending = true;
        Settings.StartWithWindows = true;
        SaveSettings();
        Installer.RelaunchInstalled();
        Quit();
    }

    /// <summary>Is Glar set to run as administrator, and does it really?</summary>
    public static bool RunsAsAdmin => Settings.RunAsAdmin && Elevation.IsSelfElevated;

    /// <summary>
    /// Turns running as administrator on or off. Either way Glar restarts with the rights
    /// asked for: up through one UAC prompt (the elevated copy sets up the sign-in task),
    /// down with the desktop's own rights.
    /// </summary>
    public static void SetRunAsAdmin(bool on)
    {
        Settings.RunAsAdmin = on;
        SaveSettings();
        if (on == Elevation.IsSelfElevated)
        {
            SystemStatus.SetStartWithWindows(Settings.StartWithWindows);
            return;
        }
        if (on)
        {
            if (Elevation.RelaunchElevated()) { Quit(); return; }
            Settings.RunAsAdmin = false;
            SaveSettings();
            Current.Toast(L.T("admin.declined"));
            return;
        }
        Elevation.DeleteTask();
        if (Environment.ProcessPath is not { } exe) return;
        try
        {
            UserLaunch.Program(exe, new[] { "--wait-for", Environment.ProcessId.ToString() }, null);
            Quit();
        }
        catch (Exception ex)
        {
            Log.Write($"Could not restart without administrator rights: {ex.Message}");
        }
    }

    /// <summary>Swaps in the downloaded update and restarts.</summary>
    public static void RestartToUpdate()
    {
        if (Updater.ApplyPending()) Quit();
        else Current.Toast(L.T("update.failed"));
    }

    public static void Quit()
    {
        Current._running = false;
    }

    private void Shutdown()
    {
        Log.Write("Shutting down");
        StopEffects();
        _drops?.Stop();
        if (_moveHook != 0) Native.UnhookWinEvent(_moveHook);
        _recycleWatch?.Dispose();
        PhoneShare.StopCurrent();
        StopTools();
        foreach (var p in _panels) p.Hide(false);
        foreach (var d in _docks) if (d.Drop is not null) DropTarget.Unregister(d.Panel.InputHandle);
        _hooks?.Dispose();
        _tray?.Dispose();
        if (_settings.ReplaceTaskbar) TaskbarControl.Restore();
        if (_winEventHook != 0) Native.UnhookWinEvent(_winEventHook);
        MinimizeAnimation.Restore();
        Native.UnregisterHotKey(_hwnd, HotkeyScreenshot);
        Native.DeregisterShellHookWindow(_hwnd);
    }

    public void Dispose()
    {
        foreach (var p in _panels) p.Dispose();
        Engine.Dispose();
        _icons.Dispose();
        _status.Dispose();
        if (_hwnd != 0) Native.DestroyWindow(_hwnd);
    }
}
