using System.Numerics;

namespace Glar;

/// <summary>The extras: the window switcher, the clipboard, the music player, the notch, modes and own pictures.</summary>
internal sealed partial class App
{
    private GlassPanel _extras = null!, _modes = null!, _clipPanel = null!, _switcher = null!, _notch = null!, _player = null!;

    private void CreateExtras()
    {
        _extras = Add(new ExtrasView(), "Extras", true);
        _modes = Add(new ModesView(), "Modes", true);
        _clipPanel = Add(new ClipboardView(), "Clipboard", true);
        _switcher = Add(new SwitcherView(), "Switcher", false);
        _notch = Add(new NotchView(), "Notch", false);
        _player = Add(new PlayerView(), "Player", false);
    }

    /// <summary>Brings the extras in line with the settings.</summary>
    private void ApplyExtras()
    {
        if (_hooks is not null)
        {
            _hooks.OwnSwitcher = _settings.AltTab;
            _hooks.OwnClipboard = _settings.ClipboardHistory;
        }
        if (_settings.ClipboardHistory) ClipHistory.Start(); else ClipHistory.Stop();
        if (!_settings.NotchToasts) Toasts.Forget();
    }

    private void ExtrasTimer(long t)
    {
        SwitcherTick(t);
        NotchTick(t);
        PlayerTick(t);
    }

    private void OpenAboveDock(GlassPanel panel)
    {
        Open(panel, Placement.AboveDock, new Native.POINT(DockMiddle, 0), child: false);
    }

    public static void OpenExtras() => Current.OpenAboveDock(Current._extras);

    public static void OpenModes()
    {
        ((ModesView)Current._modes.View).Reset();
        Current.OpenAboveDock(Current._modes);
    }

    // ------------------------------------------------------------------ the window switcher

    private bool _switching;
    private long _switchShowAt;

    private void OnSwitchKey(InputHooks.Switch key)
    {
        var view = (SwitcherView)_switcher.View;
        if (!_switching)
        {
            if (key is not (InputHooks.Switch.Next or InputHooks.Switch.Back) || BossActive) return;
            _windows.Refresh();
            // Windows keeps its windows stacked in the order they were used.
            var order = new List<TrackedWindow>();
            Native.EnumWindows((h, _) =>
            {
                if (_windows.Windows.FirstOrDefault(w => w.Handle == h) is { } w) order.Add(w);
                return true;
            }, 0);
            // Minimised ones and mini windows are not where they were left in that order.
            order = order.OrderBy(w => IsMini(w) ? 2 : Native.IsIconic(w.Handle) ? 1 : 0).ToList();
            if (order.Count == 0) return;
            _switching = true;
            view.Open(order, key == InputHooks.Switch.Back);
            // From the desktop, or with everything minimised, the first one is the one to go to.
            nint fg = Native.GetForegroundWindow();
            if (key == InputHooks.Switch.Next && order[0].Handle != fg && order[0].Handle != Native.GetAncestor(fg, 3 /* GA_ROOTOWNER */)) view.Step(-1);
            _switchShowAt = Environment.TickCount64 + 80; // a quick Alt+Tab switches without showing anything
            return;
        }
        switch (key)
        {
            case InputHooks.Switch.Next: view.Step(1); break;
            case InputHooks.Switch.Back: view.Step(-1); break;
            case InputHooks.Switch.Up: view.StepRow(-1); break;
            case InputHooks.Switch.Down: view.StepRow(1); break;
            case InputHooks.Switch.Close: CloseChosen(); break;
            case InputHooks.Switch.Take: EndSwitch(true); break;
            case InputHooks.Switch.Cancel: EndSwitch(false); break;
        }
    }

    private void SwitcherTick(long t)
    {
        if (!_switching) return;
        var view = (SwitcherView)_switcher.View;
        // Alt came up where the hook couldn't see it (a program with administrator rights in front).
        if (Native.GetAsyncKeyState(Native.VK_MENU) >= 0) { EndSwitch(true); return; }
        foreach (nint h in view.Handles.Where(h => !Native.IsWindow(h)).ToList()) view.Drop(h);
        if (view.Count == 0) { EndSwitch(false); return; }
        if (_switcher.Wanted || t < _switchShowAt) return;
        ClosePopups();
        nint fg = Native.GetForegroundWindow();
        nint mon = fg != 0 ? Native.MonitorFromWindow(fg, Native.MONITOR_DEFAULTTONEAREST) : _at.Monitor;
        view.OwnScreen = Native.GetMonitorInfo(mon).rcMonitor;
        view.OwnScale = ScaleOf(mon);
        view.Placement = Placement.Center;
        view.Connect();
        Place(_switcher, view);
        _switcher.Dirty = true;
        _switcher.Show();
    }

    public static void EndSwitch(bool go)
    {
        var app = Current;
        if (!app._switching) return;
        app._switching = false;
        if (app._hooks is not null) app._hooks.Switching = false;
        var w = ((SwitcherView)app._switcher.View).Chosen;
        app._switcher.Hide();
        if (go && w is not null && !(Native.IsIconic(w.Handle) && GenieRestore(w))) w.Activate();
    }

    /// <summary>Closes the window picked in the switcher; it leaves the list once it is gone.</summary>
    public static void CloseChosen()
    {
        if (((SwitcherView)Current._switcher.View).Chosen is { } w) CloseWindow(w);
    }

    // ------------------------------------------------------------------ the clipboard

    private nint _pasteInto;

    /// <summary>Win+V: opens it, or closes it again.</summary>
    public static void OpenClipboard()
    {
        var app = Current;
        if (app._stack.Contains(app._clipPanel)) { ClosePopups(); return; }
        nint fg = Native.GetForegroundWindow();
        if (GetPid(fg) != (uint)Environment.ProcessId) app._pasteInto = fg;
        else app._pasteInto = app._windows.Windows.FirstOrDefault(app._windows.IsActive)?.Handle ?? 0;
        ((ClipboardView)app._clipPanel.View).Reset();
        app.OpenAboveDock(app._clipPanel);
    }

    /// <summary>Puts it on the clipboard and pastes it where the typing went before.</summary>
    public static void PasteClip(Clip c)
    {
        var app = Current;
        nint into = app._pasteInto;
        ClosePopups();
        if (!ClipHistory.Put(c) || into == 0 || !Native.IsWindow(into)) return;
        Native.NudgeInput();
        Native.SetForegroundWindow(into);
        app.WaitFor(() =>
        {
            if (Native.GetForegroundWindow() != into) return false;
            // A key that is still down would turn Ctrl+V into something else.
            if (new[] { Native.VK_SHIFT, Native.VK_MENU, Native.VK_LWIN, Native.VK_RWIN, Native.VK_RETURN }.Any(k => Native.GetAsyncKeyState(k) < 0)) return false;
            Native.SendKeys((Native.VK_CONTROL, false), ((ushort)'V', false), ((ushort)'V', true), (Native.VK_CONTROL, true));
            return true;
        }, 1200);
    }

    // ------------------------------------------------------------------ own pictures

    public static void PickPicture(string key)
    {
        ClosePopups();
        Pictures.Ask(L.T("picture.change"), file => SetPicture(key, file));
    }

    public static void SetPicture(string key, string? file)
    {
        try { Pictures.Set(key, file); }
        catch (Exception ex)
        {
            Log.Write($"Picture: {ex.Message}");
            Current.Toast(L.T("picture.failed"));
            return;
        }
        SaveSettings();
        MarkAllDirty();
    }

    // ------------------------------------------------------------------ the music player

    internal static float ScaleAt(Vector2 p) => ScaleOf(Native.MonitorFromPoint(new Native.POINT((int)p.X, (int)p.Y), Native.MONITOR_DEFAULTTONEAREST));
    internal static Native.RECT MonitorAt(Vector2 p) =>
        Native.GetMonitorInfo(Native.MonitorFromPoint(new Native.POINT((int)p.X, (int)p.Y), Native.MONITOR_DEFAULTTONEAREST)).rcMonitor;

    private bool _playerPlaced;
    private long _musicAt;

    public static void TogglePlayer()
    {
        if (Settings.PlayerOpen) ClosePlayer();
        else OpenPlayer();
    }

    /// <summary>Shows the player where it was last, or at the top right.</summary>
    public static void OpenPlayer(bool grab = false)
    {
        var app = Current;
        ClosePopups();
        var view = (PlayerView)app._player.View;
        Settings.PlayerOpen = true;
        app._musicAt = Environment.TickCount64;
        if (grab && Native.GetCursorPos(out var pt))
        {
            app._playerPlaced = true;
            app._player.Show();
            view.Grab(pt);
        }
        else app.PlayerTick(Environment.TickCount64);
        SavePlayer();
    }

    public static void ClosePlayer()
    {
        Settings.PlayerOpen = false;
        Current._player.Hide();
        SaveSettings();
    }

    public static void SavePlayer()
    {
        var at = ((PlayerView)Current._player.View).Position;
        (Settings.PlayerX, Settings.PlayerY) = ((int)at.X, (int)at.Y);
        SaveSettings();
    }

    private void PlayerTick(long t)
    {
        if (!_settings.PlayerOpen) return;
        var view = (PlayerView)_player.View;
        if (_status.Media is not null) _musicAt = t;
        if (!_playerPlaced)
        {
            _playerPlaced = true;
            var m = _monitor;
            if (_settings.PlayerX == int.MinValue) view.MoveTo(new Vector2(m.Right - 380 * Scale * (float)_settings.PlayerZoom, m.Top + 60 * Scale));
            else view.MoveTo(new Vector2(_settings.PlayerX, _settings.PlayerY));
            view.KeepInside();
        }
        // It steps aside for games and films, and when there has been no music for a while.
        bool show = t - _musicAt < 60_000 && !BossActive && !CoveredAt(view.Position);
        if (show && !_player.Wanted) _player.Show();
        else if (!show && _player.Wanted && !view.Dragging) _player.Hide();
    }

    /// <summary>Is something fullscreen on the monitor this point is on?</summary>
    private bool CoveredAt(Vector2 p) => _fullscreen || _docks.Any(d => d.Fullscreen && d.Rect.Equals(MonitorAt(p)));

    public static void ShowPlayerMenu(Native.POINT at) => ShowMenuAt(
    [
        new(L.T("lyrics"), Settings.Lyrics ? "\uE73E" : Glyphs.Lyrics, () => { Settings.Lyrics = !Settings.Lyrics; SaveSettings(); }),
        new(L.T("player.size"), "\uE740", () =>
        {
            Settings.PlayerZoom = 1;
            var v = (PlayerView)Current._player.View;
            v.MoveTo(v.Position);
            v.KeepInside();
            SavePlayer();
        }),
        MenuItem.Sep,
        new(L.T("player.close"), Glyphs.Close, ClosePlayer),
    ], at);

    // ------------------------------------------------------------------ the notch

    private long _pausedAt;

    private void NotchTick(long t)
    {
        var view = (NotchView)_notch.View;
        if (Countdowns.Tick())
        {
            Log.Write("Timer done");
            _notch.Dirty = true;
        }
        if (_settings.Notch && _settings.NotchToasts && !_fullscreen && !BossActive)
        {
            Toasts.Watch(t);
            if (view.Note is null && !_status.DoNotDisturb && Toasts.New.TryDequeue(out var note)) view.Show(note);
        }
        var media = NotchView.Media;
        if (media is null || media.Playing) _pausedAt = 0;
        else if (_pausedAt == 0) _pausedAt = t;
        // Paused music stays for a moment, to be started again.
        bool music = media is not null && (_pausedAt == 0 || t - _pausedAt < 30_000);
        bool want = (music || Countdowns.All.Count > 0 || view.Note is not null || _notch.Wanted && view.Busy) && !BossActive;
        if (want || _notch.Wanted)
        {
            nint mon = Native.MonitorFromPoint(new Native.POINT(0, 0), Native.MONITOR_DEFAULTTOPRIMARY);
            var m = Native.GetMonitorInfo(mon).rcMonitor;
            if (_fullscreen || _docks.Any(d => d.Fullscreen && d.Rect.Equals(m))) want = false;
            if (want && (!m.Equals(view.OwnScreen) || view.OwnScale != ScaleOf(mon) || view.PlacedSize == Vector2.Zero || !_notch.Wanted))
            {
                view.OwnScreen = m;
                view.OwnScale = ScaleOf(mon);
                view.Placement = Placement.TopCenter;
                // It hangs from the edge of the screen, unless the dock or another monitor is there.
                bool dock = Edge == Edge.Top && _docks.Any(d => d.Rect.Equals(m));
                bool above = Monitors().Any(o => Native.GetMonitorInfo(o).rcMonitor is var r && r.Bottom <= m.Top + 1 && r.Left < m.Right && r.Right > m.Left && r.Bottom >= m.Top - 40);
                view.Tucked = !dock && !above;
                view.AnchorGap = view.Tucked ? -NotchView.Tuck : dock ? DockView.WindowDepth - DockView.TopRoom + 6 : 6;
                Place(_notch, view);
            }
        }
        if (want && !_notch.Wanted) _notch.Show();
        else if (!want && _notch.Wanted) _notch.Hide();
    }

    public static void ShowNotchMenu(Native.POINT at) => ShowMenuAt(
    [
        new(L.T("music.player"), Glyphs.Music, () => OpenPlayer(), Enabled: Status.Media is not null),
        new(L.T("extras"), Glyphs.Extras, OpenExtras),
        MenuItem.Sep,
        new(L.T("notch.hide"), Glyphs.Close, () => { Settings.Notch = Settings.NotchToasts = false; ApplySettings(); SaveSettings(); }, Enabled: Settings.Notch),
    ], at);

    /// <summary>A notification was clicked: to the app it is from.</summary>
    public static void OpenNote(Toasts.Note n)
    {
        Toasts.Dismiss(n);
        if (Catalog.FindById(n.AppId) is not { } app) return;
        if (Windows.WindowsOf(app).LastOrDefault() is { } w) w.Activate();
        else app.Launch();
    }

    public static void ShowTimerMenu()
    {
        var items = new List<MenuItem> { new(L.T("timer"), Header: true) };
        items.AddRange(Countdowns.Usual.Select(m => new MenuItem(L.T("timer.min", m), Glyphs.Timer, () => Countdowns.Start(m * 60))));
        items.Add(MenuItem.Sep);
        items.Add(new(L.T("timer.tip"), Enabled: false));
        ShowMenuAboveDock(items, Current.DockMiddle);
    }
}
