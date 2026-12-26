using System.Runtime.InteropServices;

namespace Glar;

/// <summary>
/// Low-level keyboard and mouse hooks, on their own thread so the system's input
/// never waits for our rendering.
///
/// Windows key: when it is pressed and released on its own, the release is
/// swallowed and replayed after a harmless "mask" key (0xE8), so Windows sees a
/// key combination and doesn't open Start. The launcher opens instead. Win+E,
/// Win+D and the other shortcuts keep working, because the press itself always
/// passes through.
///
/// Win+1…9 and Win+0 open or switch to the apps on the dock, in order.
///
/// Mouse: every button press is reported to the UI thread so open popups can
/// close when you click elsewhere.
/// </summary>
internal sealed class InputHooks : IDisposable
{
    public const uint WM_HOOK_WINKEY = Native.WM_APP + 20;
    public const uint WM_HOOK_MOUSEDOWN = Native.WM_APP + 21;
    public const uint WM_HOOK_MOUSEUP = Native.WM_APP + 27;
    /// <summary>Win+1…9, 0: wParam is the slot (0-based).</summary>
    public const uint WM_HOOK_WINNUM = Native.WM_APP + 22;
    public const uint WM_HOOK_ALTF4 = Native.WM_APP + 28;
    /// <summary>Alt+Tab is ours: wParam says what was pressed (see <see cref="Switch"/>).</summary>
    public const uint WM_HOOK_SWITCH = Native.WM_APP + 29;
    public const uint WM_HOOK_WINV = Native.WM_APP + 30;
    public enum Switch { Next, Back, Up, Down, Take, Cancel, Close }
    private const ushort MaskKey = 0xE8;

    /// <summary>Alt+Tab opens Glar's switcher.</summary>
    public volatile bool OwnSwitcher;
    /// <summary>The switcher is up: arrows, Enter and Escape are for it too, until Alt is let go.</summary>
    public volatile bool Switching;
    /// <summary>Win+V opens Glar's clipboard history.</summary>
    public volatile bool OwnClipboard;

    /// <summary>Returns true when the key was for the switcher.</summary>
    private bool SwitcherKey(uint vk, bool down)
    {
        bool shift = Native.GetAsyncKeyState(Native.VK_SHIFT) < 0;
        void Say(Switch what) => Native.PostMessageW(_target, WM_HOOK_SWITCH, (nint)(int)what, 0);
        if (!Switching)
        {
            if (!down || vk != Native.VK_TAB || !OwnSwitcher || HoldSwitcher || _winDown
                || Native.GetAsyncKeyState(Native.VK_MENU) >= 0 || Native.GetAsyncKeyState(Native.VK_CONTROL) < 0) return false;
            Switching = true;
            Native.SendKeys((MaskKey, false), (MaskKey, true)); // or the app in front takes the lone Alt for its menu
            Say(shift ? Switch.Back : Switch.Next);
            return true;
        }
        if (!down)
        {
            if (vk is Native.VK_MENU or 0xA4 or 0xA5)
            {
                Switching = false;
                Say(Switch.Take);
            }
            return false; // the others may come up for whoever saw them go down
        }
        Switch? what = vk switch
        {
            Native.VK_TAB => shift ? Switch.Back : Switch.Next,
            Native.VK_RIGHT => Switch.Next,
            Native.VK_LEFT => Switch.Back,
            Native.VK_UP => Switch.Up,
            Native.VK_DOWN => Switch.Down,
            Native.VK_DELETE => Switch.Close,
            Native.VK_RETURN => Switch.Take,
            Native.VK_ESCAPE => Switch.Cancel,
            _ => null,
        };
        if (what is null) return false;
        if (what is Switch.Take or Switch.Cancel) Switching = false;
        Say(what.Value);
        return true;
    }

    /// <summary>tools/try.ps1 clicks with made-up input.</summary>
    private static readonly bool TakeInjected = Environment.GetEnvironmentVariable("GLAR_TRACE") == "1";

    private readonly nint _target;
    private Thread? _thread;
    private uint _threadId;
    private Native.HookProc? _kbProc, _mouseProc;
    private nint _kbHook, _mouseHook;
    private bool _winDown, _otherKey;
    private uint _slotKey; // the digit being held, so auto-repeat doesn't fire again

    /// <summary>Set by the UI: intercept the Windows key (off while a fullscreen game runs, or in settings).</summary>
    public volatile bool InterceptWinKey;

    /// <summary>Called on the hook's thread when a screenshot key goes down (Print Screen, Win+Shift+S), before the key is passed on.</summary>
    public Action? Screenshot;

    /// <summary>Holds back Alt+Tab, Win+Tab and Alt+Esc: the boss key is on, and their previews would show everything.</summary>
    public static volatile bool HoldSwitcher;

    public InputHooks(nint targetWindow) => _target = targetWindow;

    public void Start()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "Input hooks", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    private void Run()
    {
        _threadId = Native.GetCurrentThreadId();
        _kbProc = KeyboardProc;
        _mouseProc = MouseProc;
        if (!_suspended) Install();
        while (Native.GetMessageW(out var msg, 0, 0, 0) > 0)
        {
            if (msg.hwnd == 0 && msg.message == WM_SUSPEND) { Uninstall(); continue; }
            if (msg.hwnd == 0 && msg.message == WM_RESUME) { Install(); continue; }
            Native.TranslateMessage(ref msg);
            Native.DispatchMessageW(ref msg);
        }
        Uninstall();
    }

    private void Install()
    {
        if (_kbHook != 0 || _mouseHook != 0) return;
        _winDown = _otherKey = Switching = false;
        nint module = Native.GetModuleHandleW(null);
        _kbHook = Native.SetWindowsHookExW(Native.WH_KEYBOARD_LL, _kbProc!, module, 0);
        _mouseHook = Native.SetWindowsHookExW(Native.WH_MOUSE_LL, _mouseProc!, module, 0);
        if (_kbHook == 0 || _mouseHook == 0) Log.Write($"Input hooks failed ({Marshal.GetLastWin32Error()})");
        else Log.Write("Input hooks on");
    }

    private void Uninstall()
    {
        if (_kbHook == 0 && _mouseHook == 0) return;
        if (_kbHook != 0) Native.UnhookWindowsHookEx(_kbHook);
        if (_mouseHook != 0) Native.UnhookWindowsHookEx(_mouseHook);
        _kbHook = _mouseHook = 0;
        _winDown = false;
        Log.Write("Input hooks off");
    }

    private const uint WM_SUSPEND = Native.WM_APP + 1, WM_RESUME = Native.WM_APP + 2;
    private volatile bool _suspended;

    /// <summary>
    /// Removes both hooks completely (during fullscreen games) or puts them back.
    /// While suspended Glar sees no keyboard or mouse input at all, and
    /// Native.InputSuspended stops it from sending any.
    /// </summary>
    public void SetSuspended(bool suspended)
    {
        _suspended = suspended;
        Native.InputSuspended = suspended;
        if (_threadId != 0) Native.PostThreadMessageW(_threadId, suspended ? WM_SUSPEND : WM_RESUME, 0, 0);
    }

    private nint KeyboardProc(int code, nint wParam, nint lParam)
    {
        if (code >= 0)
        {
            var k = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
            bool injected = (k.flags & Native.LLKHF_INJECTED) != 0;
            bool down = wParam == Native.WM_KEYDOWN || wParam == Native.WM_SYSKEYDOWN;
            bool up = wParam == Native.WM_KEYUP || wParam == Native.WM_SYSKEYUP;
            bool isWin = k.vkCode is Native.VK_LWIN or Native.VK_RWIN;
            if (up && k.vkCode == _slotKey)
            {
                _slotKey = 0;
                return 1; // its press was ours too
            }
            if ((!injected || TakeInjected) && k.vkCode != MaskKey && SwitcherKey(k.vkCode, down)) return 1;
            if (HoldSwitcher && down)
            {
                bool alt = Native.GetAsyncKeyState(Native.VK_MENU) < 0;
                if (k.vkCode == Native.VK_TAB && (alt || _winDown) || k.vkCode == Native.VK_ESCAPE && alt)
                {
                    _otherKey = true; // so letting go of the Windows key doesn't open the launcher
                    return 1;
                }
            }

            if (down && (k.vkCode == 0x2C /* Print Screen */
                || k.vkCode == 'S' && Native.GetAsyncKeyState(Native.VK_SHIFT) < 0 && (Native.GetAsyncKeyState(Native.VK_LWIN) < 0 || Native.GetAsyncKeyState(Native.VK_RWIN) < 0)))
            {
                try { Screenshot?.Invoke(); } catch (Exception ex) { Log.Write($"Screenshot key: {ex.Message}"); }
            }

            if (!injected || TakeInjected && k.vkCode != MaskKey)
            {
                if (down && k.vkCode == 0x73 /* F4 */ && Native.GetAsyncKeyState(Native.VK_MENU) < 0) Native.PostMessageW(_target, WM_HOOK_ALTF4, 0, 0);
                if (isWin && down)
                {
                    if (!_winDown) { _winDown = true; _otherKey = false; }
                }
                else if (down && _winDown)
                {
                    _otherKey = true;
                    bool alone = Native.GetAsyncKeyState(Native.VK_SHIFT) >= 0 && Native.GetAsyncKeyState(Native.VK_CONTROL) >= 0
                                 && Native.GetAsyncKeyState(Native.VK_MENU) >= 0;
                    if (OwnClipboard && alone && k.vkCode == 'V')
                    {
                        if (_slotKey != k.vkCode)
                        {
                            _slotKey = k.vkCode;
                            Native.SendKeys((MaskKey, false), (MaskKey, true));
                            Native.PostMessageW(_target, WM_HOOK_WINV, 0, 0);
                        }
                        return 1;
                    }
                    if (InterceptWinKey && alone && k.vkCode is >= 0x30 and <= 0x39)
                    {
                        // Win+1…9, 0: our apps, in dock order. The key is swallowed (the hidden
                        // taskbar would act on it too) and a mask key keeps Start from opening.
                        if (_slotKey != k.vkCode)
                        {
                            _slotKey = k.vkCode;
                            int slot = k.vkCode == 0x30 ? 9 : (int)k.vkCode - 0x31;
                            Native.SendKeys((MaskKey, false), (MaskKey, true));
                            Native.PostMessageW(_target, WM_HOOK_WINNUM, slot, 0);
                        }
                        return 1;
                    }
                }
                else if (isWin && up && _winDown)
                {
                    _winDown = false;
                    if (!_otherKey && InterceptWinKey)
                    {
                        // Replay the release after a mask key, so Start doesn't open.
                        Native.SendKeys((MaskKey, false), (MaskKey, true), ((ushort)k.vkCode, true));
                        Native.PostMessageW(_target, WM_HOOK_WINKEY, 0, 0);
                        return 1;
                    }
                }
            }
        }
        return Native.CallNextHookEx(_kbHook, code, wParam, lParam);
    }

    private nint MouseProc(int code, nint wParam, nint lParam)
    {
        if (code >= 0)
        {
            uint msg = (uint)wParam;
            if (msg is Native.WM_LBUTTONDOWN or Native.WM_RBUTTONDOWN or Native.WM_MBUTTONDOWN)
            {
                var m = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
                if (((m.flags & Native.LLMHF_INJECTED) == 0 || TakeInjected))
                {
                    if (_winDown) _otherKey = true; // Win + click is a combination too
                    Native.PostMessageW(_target, WM_HOOK_MOUSEDOWN, (nint)msg, Native.MakeLParam(m.pt.X, m.pt.Y));
                }
            }
            else if (msg == Native.WM_LBUTTONUP)
            {
                var m = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
                if (((m.flags & Native.LLMHF_INJECTED) == 0 || TakeInjected))
                    Native.PostMessageW(_target, WM_HOOK_MOUSEUP, (nint)msg, Native.MakeLParam(m.pt.X, m.pt.Y));
            }
        }
        return Native.CallNextHookEx(_mouseHook, code, wParam, lParam);
    }

    public void Dispose()
    {
        if (_threadId != 0) Native.PostThreadMessageW(_threadId, Native.WM_QUIT, 0, 0);
    }
}
