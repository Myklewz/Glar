using System.Runtime.InteropServices;
using System.Text;

namespace Glar;

/// <summary>
/// Dragging onto the dock while Glar runs as administrator. Windows keeps ordinary programs
/// (Explorer, a browser) from dropping anything on an elevated one: the dock would not even
/// notice. So a second, small Glar runs with the user's ordinary rights. During a drag it lays
/// an invisible window over the dock, takes the drag there, and passes it on.
/// </summary>
internal sealed class DropBridge
{
    private const nint Magic = 0x474C4452;
    private const string Title = "Glar Drops ";
    private enum Op : byte { Enter, Over, Leave, Drop }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] private static extern bool GetMessageW(out Native.MSG msg, nint hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern nint SetTimer(nint hwnd, nint id, uint ms, nint proc);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")]
    private static extern nint SendMessageTimeoutW(nint hwnd, uint msg, nint wParam, ref Native.COPYDATASTRUCT data, uint flags, uint ms, out nint result);

    // ------------------------------------------------------------------ in the elevated Glar

    private readonly nint _main;
    private nint _helper;
    private bool _down, _ordinary, _shown;
    /// <summary>The helper lies over the dock, which must not climb above it then.</summary>
    public bool Shown => _shown;
    private long _hideAt, _nextStart, _nextPlace;

    public DropBridge(nint main)
    {
        _main = main;
        Elevation.Accept(main, Native.WM_COPYDATA);
        Find();
    }

    private bool Find()
    {
        if (_helper != 0 && Native.IsWindow(_helper)) return true;
        _helper = Native.FindWindowW("Static", Title + _main);
        if (_helper != 0) return true;
        long t = Environment.TickCount64;
        if (t < _nextStart || Environment.ProcessPath is not { } exe) return false;
        _nextStart = t + 10_000;
        try { UserLaunch.Ordinary(exe, ["--drops", _main.ToString()]); }
        catch (Exception ex) { Log.Write($"Drop helper: {ex.Message}"); }
        return false;
    }

    /// <summary>Called on every pass of the loop, with where the dock's glass is (screen px; empty when hidden).</summary>
    public void Tick(long t, RectF dock)
    {
        bool down = GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0;
        Native.GetCursorPos(out var pt);
        if (down && !_down)
        {
            // From one of our own or another elevated program the dock hears about it directly.
            nint from = Native.GetAncestor(Native.WindowFromPoint(pt), Native.GA_ROOT);
            Native.GetWindowThreadProcessId(from, out uint pid);
            _ordinary = from != 0 && from != _helper && pid != (uint)Environment.ProcessId && !Native.IsHighIntegrity(pid);
        }
        _down = down;
        if (down && _ordinary && dock.W > 0 && dock.Inflate(90, 90).Contains(new System.Numerics.Vector2(pt.X, pt.Y)))
        {
            _hideAt = 0;
            if (t < _nextPlace || !Find()) return;
            _nextPlace = t + 40; // the dock puts itself on top now and then, and changes its width
            _shown = true;
            Native.SetWindowPos(_helper, Native.HWND_TOPMOST, (int)dock.X, (int)dock.Y, (int)dock.W, (int)dock.H,
                Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW | 0x4000 /* ASYNCWINDOWPOS */);
        }
        else if (_shown)
        {
            // The drop itself arrives just after the button comes up.
            if (_hideAt == 0) _hideAt = t + 300;
            else if (t >= _hideAt) Hide();
        }
        else if (!down) Find(); // keeps one running
    }

    private void Hide()
    {
        _shown = false;
        _hideAt = 0;
        _nextPlace = 0;
        Native.SetWindowPos(_helper, 0, 0, 0, 0, 0, Native.SWP_NOACTIVATE | Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_HIDEWINDOW | 0x4000);
    }

    public void Stop() => Native.PostMessageW(_helper, Native.WM_CLOSE, 0, 0);

    /// <summary>A message from the helper. Only listened to while its window is out, during a drag.</summary>
    public nint Receive(nint lParam, IDropHandler dock)
    {
        var cds = Marshal.PtrToStructure<Native.COPYDATASTRUCT>(lParam);
        if (cds.dwData != Magic || !_shown || cds.cbData is < 13 or > 4_000_000) return 0;
        var bytes = new byte[cds.cbData];
        Marshal.Copy(cds.lpData, bytes, 0, bytes.Length);
        using var r = new BinaryReader(new MemoryStream(bytes), Encoding.Unicode);
        var op = (Op)r.ReadByte();
        var at = new Native.POINT(r.ReadInt32(), r.ReadInt32());
        uint keys = r.ReadUInt32();
        DropPayload Items()
        {
            string[] List() { var a = new string[Math.Min(r.ReadInt32(), 500)]; for (int i = 0; i < a.Length; i++) a[i] = r.ReadString(); return a; }
            var paths = List();
            return new DropPayload(paths, List());
        }
        switch (op)
        {
            case Op.Enter: return (nint)dock.DragEnter(Items(), at, keys);
            case Op.Over: return (nint)dock.DragOver(at, keys);
            case Op.Leave: dock.DragLeave(); return 0;
            case Op.Drop:
                uint effect = dock.Drop(Items(), at, keys);
                Hide();
                return (nint)effect;
            default: return 0;
        }
    }

    // ------------------------------------------------------------------ in the helper

    private sealed class Sender(nint main) : IDropHandler
    {
        public uint DragEnter(DropPayload payload, Native.POINT screen, uint keys) => Send(Op.Enter, screen, keys, payload);
        public uint DragOver(Native.POINT screen, uint keys) => Send(Op.Over, screen, keys, null);
        public void DragLeave() => Send(Op.Leave, default, 0, null);
        public uint Drop(DropPayload payload, Native.POINT screen, uint keys) => Send(Op.Drop, screen, keys, payload);

        private unsafe uint Send(Op op, Native.POINT at, uint keys, DropPayload? items)
        {
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms, Encoding.Unicode);
            w.Write((byte)op);
            w.Write(at.X);
            w.Write(at.Y);
            w.Write(keys);
            if (items is not null)
                foreach (var list in new[] { items.Paths, items.Urls })
                {
                    w.Write(list.Count);
                    foreach (var s in list) w.Write(s);
                }
            w.Flush();
            var bytes = ms.ToArray();
            fixed (byte* p = bytes)
            {
                var cds = new Native.COPYDATASTRUCT { dwData = Magic, cbData = (uint)bytes.Length, lpData = (nint)p };
                return SendMessageTimeoutW(main, Native.WM_COPYDATA, 0, ref cds, Native.SMTO_ABORTIFHUNG, op == Op.Drop ? 5000u : 1000u, out nint effect) == 0 ? 0 : (uint)effect;
            }
        }
    }

    /// <summary>Glar.exe --drops: runs for as long as the Glar that started it.</summary>
    public static int Run(nint main)
    {
        if (!Native.IsWindow(main) || Native.FindWindowW("Static", Title + main) != 0) return 0;
        nint hwnd = Native.CreateWindowExW(Native.WS_EX_TOPMOST | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_LAYERED,
            "Static", Title + main, Native.WS_POPUP | 0x100 /* SS_NOTIFY: otherwise the mouse goes through it */, 0, 0, 1, 1, 0, 0, Native.GetModuleHandleW(null), 0);
        if (hwnd == 0) return 1;
        Native.SetLayeredWindowAttributes(hwnd, 0, 1, Native.LWA_ALPHA); // there, but not to be seen
        var target = DropTarget.Register(hwnd, new Sender(main));
        if (target is null) return 1;
        SetTimer(hwnd, 1, 2000, 0);
        while (Native.IsWindow(hwnd) && GetMessageW(out var msg, 0, 0, 0))
        {
            if (msg.message == 0x0113 /* WM_TIMER */ && !Native.IsWindow(main)) break;
            Native.TranslateMessage(ref msg);
            Native.DispatchMessageW(ref msg);
        }
        DropTarget.Unregister(hwnd);
        DestroyWindow(hwnd);
        GC.KeepAlive(target);
        return 0;
    }
}
