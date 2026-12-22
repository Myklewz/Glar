using System.Globalization;
using System.Runtime.InteropServices;

namespace Glar;

/// <summary>
/// The spreadsheet behind the boss key: a plain, opaque window over a whole monitor, painted
/// with GDI. It deliberately has nothing to do with the glass or the graphics card, so it is
/// there at once, even over a game. Cells can be selected, scrolled and typed into, and the
/// totals add up.
/// </summary>
internal sealed unsafe class SpreadsheetWindow : IDisposable
{
    private const string ClassName = "Glar.Sheet";
    private static readonly Dictionary<nint, SpreadsheetWindow> ByHandle = new();
    private static Native.WndProc? _proc;

    public nint Handle { get; }
    public Native.RECT Bounds { get; }

    private readonly nint _below;
    private readonly float _scale = 1;
    private readonly string _file = L.T("boss.file");
    private readonly string[] _tabs = L.T("boss.tabs").Split('|'), _menus = L.T("boss.menus").Split('|');
    private readonly Sheet?[] _sheets;
    private readonly Dictionary<(float, int, bool), nint> _fonts = new();
    private int _tab, _row = 6, _col = 2, _top, _left;
    private string? _edit; // what is being typed into the selected cell
    private float _wheel;

    private Sheet Page => _sheets[_tab] ??= new Sheet(_tab);

    /// <summary>Covers a monitor. The sheet always stays right below the given window (the dock's).</summary>
    public SpreadsheetWindow(Native.RECT monitor, int index, nint below)
    {
        Bounds = monitor;
        _below = below;
        _sheets = new Sheet?[_tabs.Length];
        _tab = index % _tabs.Length; // a different page on each monitor
        _row += index * 5 % 15;
        nint hmon = Native.MonitorFromPoint(new Native.POINT(monitor.Left + monitor.Width / 2, monitor.Top + monitor.Height / 2), Native.MONITOR_DEFAULTTONEAREST);
        if (GetDpiForMonitor(hmon, 0, out uint dpi, out _) == 0 && dpi > 0) _scale = dpi / 96f;

        nint instance = Native.GetModuleHandleW(null);
        if (_proc is null)
        {
            _proc = Proc;
            var wc = new Native.WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf<Native.WNDCLASSEX>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
                hInstance = instance,
                hCursor = Native.LoadCursorW(0, Native.IDC_ARROW),
                lpszClassName = ClassName,
            };
            Native.RegisterClassExW(ref wc);
        }
        Handle = Native.CreateWindowExW(Native.WS_EX_TOPMOST | Native.WS_EX_APPWINDOW, ClassName, _file, Native.WS_POPUP,
            monitor.Left, monitor.Top, monitor.Width, monitor.Height, 0, 0, instance, 0);
        if (Handle == 0) throw new InvalidOperationException($"CreateWindowEx failed ({Marshal.GetLastWin32Error()}).");
        ByHandle[Handle] = this;
        int off = 1;
        DwmSetWindowAttribute(Handle, DWMWA_TRANSITIONS_FORCEDISABLED, ref off, sizeof(int)); // there at once, not faded in
        Native.SetWindowPos(Handle, below, monitor.Left, monitor.Top, monitor.Width, monitor.Height, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        UpdateWindow(Handle);
    }

    public void Activate()
    {
        Native.NudgeInput();
        Native.SetForegroundWindow(Handle);
        Native.SetFocus(Handle);
    }

    public void Dispose()
    {
        ByHandle.Remove(Handle);
        Native.DestroyWindow(Handle);
        foreach (var f in _fonts.Values) Native.DeleteObject(f);
        _fonts.Clear();
    }

    // ------------------------------------------------------------------ messages

    private static nint Proc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        if (ByHandle.TryGetValue(hwnd, out var sheet))
        {
            try
            {
                if (sheet.OnMessage(msg, wParam, lParam)) return msg == Native.WM_ERASEBKGND ? 1 : 0;
            }
            catch (Exception ex)
            {
                Log.Write($"Spreadsheet, message 0x{msg:X4}: {ex.Message}");
            }
        }
        return Native.DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    /// <summary>True when the message is dealt with.</summary>
    private bool OnMessage(uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case WM_WINDOWPOSCHANGING:
            {
                // Clicking or activating the sheet would lift it above the dock: it stays below.
                var pos = (WINDOWPOS*)lParam;
                if ((pos->flags & Native.SWP_NOZORDER) == 0) pos->hwndInsertAfter = _below;
                return false;
            }
            case WM_PAINT:
                Paint();
                return true;
            case Native.WM_ERASEBKGND:
                return true;
            case Native.WM_DPICHANGED:
                return true; // it keeps covering exactly its monitor
            case Native.WM_CLOSE:
                App.Post(App.ToggleBoss); // the way out for whoever forgot the shortcut
                return true;
            case Native.WM_LBUTTONDOWN:
                Click(Native.LoWordSigned(lParam), Native.HiWordSigned(lParam));
                return true;
            case Native.WM_MOUSEWHEEL:
            {
                _wheel -= Native.HiWordSigned(wParam) / 120f * 3;
                int rows = (int)_wheel;
                _wheel -= rows;
                _top = Math.Clamp(_top + rows, 0, Sheet.Rows - 10);
                Redraw();
                return true;
            }
            case Native.WM_KEYDOWN:
                return Key((int)wParam);
            case Native.WM_CHAR:
                if (wParam < 32 || wParam == 127) return true;
                _edit += (char)wParam;
                Redraw();
                return true;
        }
        return false;
    }

    private void Redraw() => InvalidateRect(Handle, 0, false);

    private bool Key(int vk)
    {
        bool ctrl = Native.GetKeyState(Native.VK_CONTROL) < 0, shift = Native.GetKeyState(Native.VK_SHIFT) < 0;
        switch (vk)
        {
            case Native.VK_LEFT: Commit(); Select(_row, _col - 1); break;
            case Native.VK_RIGHT: Commit(); Select(_row, _col + 1); break;
            case Native.VK_UP: Commit(); Select(_row - 1, _col); break;
            case Native.VK_DOWN: Commit(); Select(_row + 1, _col); break;
            case Native.VK_RETURN: Commit(); Select(_row + (shift ? -1 : 1), _col); break;
            case Native.VK_TAB: Commit(); Select(_row, _col + (shift ? -1 : 1)); break;
            case Native.VK_PRIOR: Commit(); Select(_row - 20, _col); break;
            case Native.VK_NEXT: Commit(); Select(_row + 20, _col); break;
            case Native.VK_HOME: Commit(); Select(ctrl ? 0 : _row, 0); break;
            case Native.VK_ESCAPE: _edit = null; break;
            case Native.VK_DELETE:
                _edit = null;
                Page.Set(_row, _col, "");
                break;
            case Native.VK_BACK:
                _edit = string.IsNullOrEmpty(_edit) ? "" : _edit[..^1];
                break;
            case 0x71 /* F2 */:
                _edit ??= Page.Content(_row, _col);
                break;
            default:
                return false;
        }
        Redraw();
        return true;
    }

    private void Commit()
    {
        if (_edit is null) return;
        Page.Set(_row, _col, _edit);
        _edit = null;
    }

    private void Select(int row, int col)
    {
        _row = Math.Clamp(row, 0, Sheet.Rows - 1);
        _col = Math.Clamp(col, 0, Sheet.Columns - 1);
        int shown = Math.Max(1, (GridBottom - GridTop) / RowH - 1);
        if (_row < _top) _top = _row;
        else if (_row >= _top + shown) _top = _row - shown + 1;
        if (_col < _left) _left = _col;
        while (_left < _col && ColX(_col) + ColW(_col) > Bounds.Width) _left++;
    }

    private void Click(int x, int y)
    {
        Native.SetFocus(Handle);
        if (y < U(TitleH))
        {
            if (x >= Bounds.Width - U(46)) App.Post(App.ToggleBoss);
            return;
        }
        if (y >= GridBottom && y < GridBottom + U(TabsH))
        {
            for (int i = 0; i < _tabs.Length; i++)
            {
                if (!TabRect(i).Contains(x, y)) continue;
                Commit();
                _tab = i;
                _top = _left = 0;
                Redraw();
            }
            return;
        }
        if (y < GridTop || y >= GridBottom) return;
        int row = _top + (y - GridTop) / RowH, col = _left;
        if (x >= U(RowHeadW))
            while (col < Sheet.Columns - 1 && ColX(col) + ColW(col) <= x) col++;
        Commit();
        Select(row, col);
        Redraw();
    }

    // ------------------------------------------------------------------ layout (DIPs; U turns them into pixels)

    private const float TitleH = 34, MenuH = 28, ToolbarH = 42, FormulaH = 28, HeadH = 22, TabsH = 30, StatusH = 24, RowHeadW = 44;

    private int U(float dip) => (int)MathF.Round(dip * _scale);
    private int RowH => U(22);
    private int GridTop => U(TitleH + MenuH + ToolbarH + FormulaH + HeadH);
    private int GridBottom => Bounds.Height - U(TabsH + StatusH);
    private int ColW(int c) => U(c == 0 ? 210 : 96);

    private int ColX(int c)
    {
        int x = U(RowHeadW);
        for (int i = _left; i < c; i++) x += ColW(i);
        return x;
    }

    private Native.RECT TabRect(int i) => new(U(64 + i * 128), GridBottom, U(64 + (i + 1) * 128), GridBottom + U(TabsH - 4));

    // ------------------------------------------------------------------ painting

    private const uint Paper = 0xFFFFFF, Chrome = 0xF3F2F1, Line = 0xE1E1E1, Edge = 0xC8C6C4, Ink = 0x262626, Soft = 0x605E5C,
        Accent = 0x3F5F86, AccentSoft = 0xDCE4EE, Band = 0xEEF1F5;

    private static uint Bgr(uint rgb) => (rgb & 0xFF) << 16 | rgb & 0xFF00 | rgb >> 16 & 0xFF;

    private nint _dc;

    private void Paint()
    {
        nint hdc = BeginPaint(Handle, out var ps);
        if (hdc == 0) return;
        int w = Bounds.Width, h = Bounds.Height;
        _dc = Native.CreateCompatibleDC(hdc);
        nint bmp = CreateCompatibleBitmap(hdc, w, h);
        nint old = Native.SelectObject(_dc, bmp);
        nint oldFont = GetCurrentObject(_dc, 6 /* OBJ_FONT */);
        try
        {
            SetBkMode(_dc, 1 /* TRANSPARENT */);
            DrawAll(w, h);
            BitBlt(hdc, 0, 0, w, h, _dc, 0, 0, 0x00CC0020 /* SRCCOPY */);
        }
        finally
        {
            Native.SelectObject(_dc, oldFont); // a font can't be deleted while it is in use
            Native.SelectObject(_dc, old);
            Native.DeleteObject(bmp);
            Native.DeleteDC(_dc);
            _dc = 0;
            EndPaint(Handle, ref ps);
        }
    }

    private void Fill(int l, int t, int r, int b, uint rgb)
    {
        if (r <= l || b <= t) return;
        var rc = new Native.RECT(l, t, r, b);
        nint brush = CreateSolidBrush(Bgr(rgb));
        FillRect(_dc, ref rc, brush);
        Native.DeleteObject(brush);
    }

    private void Frame(int l, int t, int r, int b, int d, uint rgb)
    {
        Fill(l, t, r, t + d, rgb);
        Fill(l, b - d, r, b, rgb);
        Fill(l, t, l + d, b, rgb);
        Fill(r - d, t, r, b, rgb);
    }

    private const uint Left = 0, Center = 1, Right = 2;

    private void Text(string text, int l, int t, int r, int b, uint rgb, uint align = Left, float size = 12, int weight = 400, bool symbol = false)
    {
        if (text.Length == 0 || r <= l) return;
        if (!_fonts.TryGetValue((size, weight, symbol), out nint font))
        {
            font = CreateFontW(-U(size), 0, 0, 0, weight, 0, 0, 0, 1 /* DEFAULT_CHARSET */, 0, 0, 5 /* CLEARTYPE_QUALITY */, 0,
                symbol ? "Segoe MDL2 Assets" : "Segoe UI");
            _fonts[(size, weight, symbol)] = font;
        }
        Native.SelectObject(_dc, font);
        SetTextColor(_dc, Bgr(rgb));
        var rc = new Native.RECT(l, t, r, b);
        DrawTextW(_dc, text, text.Length, ref rc, align | 0x4 /* VCENTER */ | 0x20 /* SINGLELINE */ | 0x800 /* NOPREFIX */);
    }

    private void DrawAll(int w, int h)
    {
        var page = Page;
        Fill(0, 0, w, h, Paper);

        // Title bar
        int y = U(TitleH);
        Fill(0, 0, w, y, Accent);
        Text("\uE74E", U(14), 0, U(34), y, Paper, Center, 13, symbol: true);
        Text("\uE7A7", U(42), 0, U(62), y, Paper, Center, 13, symbol: true);
        Text("\uE7A6", U(70), 0, U(90), y, Paper, Center, 13, symbol: true);
        Text(_file, 0, 0, w, y, Paper, Center, 12.5f);
        Text("\uE921", w - U(138), 0, w - U(92), y, Paper, Center, 10, symbol: true);
        Text("\uE923", w - U(92), 0, w - U(46), y, Paper, Center, 10, symbol: true);
        Text("\uE8BB", w - U(46), 0, w, y, Paper, Center, 10, symbol: true);

        // Menus
        int y2 = y + U(MenuH);
        Fill(0, y, w, U(TitleH + MenuH + ToolbarH), Chrome);
        int x = U(10);
        foreach (var m in _menus)
        {
            int mw = U(m.Length * 6.6f + 24);
            Text(m, x, y, x + mw, y2, Ink, Center, 12.5f);
            x += mw;
        }

        // Toolbar
        int y3 = y2 + U(ToolbarH), ty = y2 + U(7), by = y3 - U(8);
        x = U(14);
        Box(ref x, 128, "Segoe UI", ty, by);
        Box(ref x, 48, "11", ty, by);
        foreach (var group in new[] { "\uE8DD\uE8DB\uE8DC", "\uE8D3\uE771", "\uE8E4\uE8E3\uE8E2", "\uE8CB\uE71C", "\uE749\uE721" })
        {
            Fill(x + U(3), ty + U(2), x + U(4), by - U(2), Edge);
            x += U(9);
            foreach (char g in group)
            {
                Text(g.ToString(), x, ty, x + U(30), by, Soft, Center, 14, symbol: true);
                x += U(32);
            }
        }
        Fill(0, y3 - 1, w, y3, Edge);

        // Formula bar
        int y4 = y3 + U(FormulaH);
        Text(Sheet.Letters(_col) + (_row + 1), U(12), y3, U(90), y4, Ink, Left, 12.5f);
        Fill(U(96), y3 + U(5), U(97), y4 - U(5), Edge);
        Text("fx", U(106), y3, U(128), y4, Soft, Center, 12.5f, 600);
        Text(_edit ?? page.Content(_row, _col), U(138), y3, w - U(12), y4, Ink, Left, 12.5f);
        Fill(0, y4 - 1, w, y4, Edge);

        // Column heads
        int gt = GridTop, gb = GridBottom, rh = U(RowHeadW);
        Fill(0, y4, w, gt, Chrome);
        for (int c = _left; c < Sheet.Columns; c++)
        {
            int cx = ColX(c), cr = cx + ColW(c);
            if (cx >= w) break;
            if (c == _col) Fill(cx, y4, cr, gt, AccentSoft);
            Text(Sheet.Letters(c), cx, y4, cr, gt, c == _col ? Accent : Soft, Center, 12, c == _col ? 600 : 400);
            Fill(cr - 1, y4, cr, gt, Edge);
        }

        // Rows
        for (int r = _top; r < Sheet.Rows; r++)
        {
            int ry = gt + (r - _top) * RowH, rb = ry + RowH;
            if (ry >= gb) break;
            for (int c = _left; c < Sheet.Columns; c++)
            {
                int cx = ColX(c), cr = cx + ColW(c);
                if (cx >= w) break;
                if (page.Shaded(r, c)) Fill(cx, ry, cr, rb, Band);
                Fill(cr - 1, ry, cr, rb, Line);
            }
            Fill(rh, rb - 1, w, rb, Line);
        }
        for (int r = _top; r < Sheet.Rows; r++)
        {
            int ry = gt + (r - _top) * RowH, rb = ry + RowH;
            if (ry >= gb) break;
            for (int c = _left; c < Sheet.Columns; c++)
            {
                int cx = ColX(c), cr = cx + ColW(c);
                if (cx >= w) break;
                string text = page.Display(r, c, out bool number, out bool bold);
                if (text.Length == 0) continue;
                // A long text runs on over the empty cells beside it.
                if (!number)
                    for (int n = c + 1; n < Sheet.Columns && cr < w && page.IsEmpty(r, n); n++) cr += ColW(n);
                Text(text, cx + U(5), ry, cr - U(6), rb, Ink, number ? Right : Left, 12.5f, bold ? 600 : 400);
            }
        }
        Fill(0, gt, rh, gb, Chrome);
        for (int r = _top; r < Sheet.Rows; r++)
        {
            int ry = gt + (r - _top) * RowH, rb = ry + RowH;
            if (ry >= gb) break;
            if (r == _row) Fill(0, ry, rh, rb, AccentSoft);
            Text((r + 1).ToString(), 0, ry, rh - U(8), rb, r == _row ? Accent : Soft, Right, 12, r == _row ? 600 : 400);
            Fill(0, rb - 1, rh, rb, Edge);
        }
        Fill(rh - 1, y4, rh, gb, Edge);
        Fill(0, gt - 1, w, gt, Edge);

        // The selected cell
        if (_row >= _top && _col >= _left)
        {
            int sx = ColX(_col), sy = gt + (_row - _top) * RowH, sr = sx + ColW(_col), sb = sy + RowH;
            if (sx < w && sy < gb)
            {
                if (_edit is not null)
                {
                    Fill(sx, sy, sr, sb, Paper);
                    Text(_edit + "|", sx + U(5), sy, sr - U(4), sb, Ink, Left, 12.5f);
                }
                int d = Math.Max(2, U(2));
                Frame(sx - 1, sy - 1, sr + 1, sb + 1, d, Accent);
                if (_edit is null)
                {
                    Fill(sr - U(4), sb - U(4), sr + U(3), sb + U(3), Paper);
                    Fill(sr - U(3), sb - U(3), sr + U(2), sb + U(2), Accent);
                }
            }
        }

        // Sheet tabs
        int st = h - U(StatusH);
        Fill(0, gb, w, st, Chrome);
        Fill(0, gb, w, gb + 1, Edge);
        Text("\uE76B", U(12), gb, U(32), st, Soft, Center, 10, symbol: true);
        Text("\uE76C", U(34), gb, U(54), st, Soft, Center, 10, symbol: true);
        for (int i = 0; i < _tabs.Length; i++)
        {
            var r = TabRect(i);
            bool on = i == _tab;
            if (on)
            {
                Fill(r.Left, r.Top, r.Right, r.Bottom, Paper);
                Fill(r.Left + U(8), r.Bottom - U(3), r.Right - U(8), r.Bottom - U(1), Accent);
            }
            Text(_tabs[i], r.Left, r.Top, r.Right, r.Bottom, on ? Accent : Soft, Center, 12.5f, on ? 600 : 400);
            Fill(r.Right - 1, r.Top + U(6), r.Right, r.Bottom - U(6), Edge);
        }
        Text("+", TabRect(_tabs.Length).Left, gb, TabRect(_tabs.Length).Left + U(30), gb + U(TabsH - 4), Soft, Center, 15);

        // Status bar
        Fill(0, st, w, h, Chrome);
        Fill(0, st, w, st + 1, Line);
        Text(L.T("boss.ready"), U(12), st, U(300), h, Soft, Left, 11.5f);
        Text("100 %", w - U(80), st, w - U(14), h, Soft, Right, 11.5f);
    }

    private void Box(ref int x, float width, string text, int top, int bottom)
    {
        int r = x + U(width);
        Fill(x, top, r, bottom, Paper);
        Frame(x, top, r, bottom, 1, Edge);
        Text(text, x + U(8), top, r - U(18), bottom, Ink, Left, 12.5f);
        Text("\uE70D", r - U(20), top, r - U(4), bottom, Soft, Center, 8, symbol: true);
        x = r + U(6);
    }

    // ------------------------------------------------------------------ Win32

    private const uint WM_PAINT = 0x000F, WM_WINDOWPOSCHANGING = 0x0046;
    private const int DWMWA_TRANSITIONS_FORCEDISABLED = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPOS
    {
        public nint hwnd, hwndInsertAfter;
        public int x, y, cx, cy;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PAINTSTRUCT
    {
        public nint hdc;
        public int fErase;
        public Native.RECT rcPaint;
        public int fRestore, fIncUpdate;
        public fixed byte rgbReserved[32];
    }

    [DllImport("user32.dll")] private static extern nint BeginPaint(nint hwnd, out PAINTSTRUCT ps);
    [DllImport("user32.dll")] private static extern bool EndPaint(nint hwnd, ref PAINTSTRUCT ps);
    [DllImport("user32.dll")] private static extern bool UpdateWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool InvalidateRect(nint hwnd, nint rect, bool erase);
    [DllImport("user32.dll")] private static extern int FillRect(nint hdc, ref Native.RECT rect, nint brush);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int DrawTextW(nint hdc, string text, int length, ref Native.RECT rect, uint format);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleBitmap(nint hdc, int width, int height);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(nint hdc, int x, int y, int cx, int cy, nint src, int sx, int sy, uint rop);
    [DllImport("gdi32.dll")] private static extern nint CreateSolidBrush(uint color);
    [DllImport("gdi32.dll")] private static extern nint GetCurrentObject(nint hdc, uint type);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(nint hdc, int mode);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(nint hdc, uint color);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateFontW(int height, int width, int escapement, int orientation, int weight, uint italic, uint underline,
        uint strikeOut, uint charSet, uint outPrecision, uint clipPrecision, uint quality, uint pitchAndFamily, string face);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int value, int size);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(nint monitor, int type, out uint dpiX, out uint dpiY);

    // ------------------------------------------------------------------ what's in the cells

    /// <summary>A quarterly budget: costs per item, with groups, totals and last year to compare with.</summary>
    private sealed class Sheet
    {
        public const int Rows = 200, Columns = 40;

        private sealed class Cell
        {
            public string Text = "";
            public double? Number;
            public Func<double>? Calc;
            public string Formula = "";
            public bool Percent, Bold;
        }

        private readonly Dictionary<(int Row, int Col), Cell> _cells = new();
        private readonly HashSet<int> _bands = new();

        private static readonly int[] Groups = { 4, 5, 4, 3, 3 };
        private static readonly double[] Amounts =
            { 412350, 86240, 9800, 14200, 48600, 11350, 7920, 3480, 6150, 22700, 18400, 9650, 12300, 31500, 17800, 5400, 8900, 6700, 2150 };

        public Sheet(int page)
        {
            var rows = L.T("boss.rows").Split('|');
            var columns = L.T("boss.columns").Split('|');
            var random = new Random(4711 + page * 31); // the same believable numbers every time
            double size = page switch { 0 => 1, 1 => 0.62, 2 => 0.35, _ => 0.94 };

            Put(0, 0, L.T("boss.title"), true);
            Put(1, 0, L.T("boss.note"), false);
            for (int c = 0; c < columns.Length; c++) Put(3, c, columns[c], true);
            _bands.Add(3);

            var heads = new List<int>();
            int row = 4, name = 0, amount = 0;
            foreach (int count in Groups)
            {
                int head = row++, first = row;
                heads.Add(head);
                _bands.Add(head);
                Put(head, 0, rows.ElementAtOrDefault(name++) ?? "", true);
                for (int i = 0; i < count; i++, row++)
                {
                    Put(row, 0, "   " + (rows.ElementAtOrDefault(name++) ?? ""), false);
                    double basis = Amounts[amount++] * size, year = 0;
                    for (int c = 1; c <= 4; c++)
                    {
                        double v = Math.Round(basis * (0.93 + random.NextDouble() * 0.14) / 10) * 10;
                        year += v;
                        _cells[(row, c)] = new Cell { Number = v };
                    }
                    _cells[(row, 6)] = new Cell { Number = Math.Round(year * (0.91 + random.NextDouble() * 0.13) / 10) * 10 };
                    Derived(row, false);
                }
                int last = row - 1;
                foreach (int c in new[] { 1, 2, 3, 4, 6 })
                {
                    int col = c;
                    _cells[(head, c)] = new Cell
                    {
                        Bold = true,
                        Formula = $"=SUM({Letters(c)}{first + 1}:{Letters(c)}{last + 1})",
                        Calc = () => Enumerable.Range(first, last - first + 1).Sum(r => Value(r, col)),
                    };
                }
                Derived(head, true);
            }
            row++;
            _bands.Add(row);
            Put(row, 0, L.T("boss.total"), true);
            foreach (int c in new[] { 1, 2, 3, 4, 6 })
            {
                int col = c;
                _cells[(row, c)] = new Cell
                {
                    Bold = true,
                    Formula = "=" + string.Join("+", heads.Select(r => $"{Letters(col)}{r + 1}")),
                    Calc = () => heads.Sum(r => Value(r, col)),
                };
            }
            Derived(row, true);
        }

        /// <summary>The columns worked out from the others: year total, change, change in percent.</summary>
        private void Derived(int r, bool bold)
        {
            int n = r + 1;
            _cells[(r, 5)] = new Cell { Bold = bold, Formula = $"=SUM(B{n}:E{n})", Calc = () => Value(r, 1) + Value(r, 2) + Value(r, 3) + Value(r, 4) };
            _cells[(r, 7)] = new Cell { Bold = bold, Formula = $"=F{n}-G{n}", Calc = () => Value(r, 5) - Value(r, 6) };
            _cells[(r, 8)] = new Cell { Bold = bold, Percent = true, Formula = $"=H{n}/G{n}", Calc = () => Value(r, 6) == 0 ? 0 : Value(r, 7) / Value(r, 6) };
        }

        private void Put(int r, int c, string text, bool bold) => _cells[(r, c)] = new Cell { Text = text, Bold = bold };

        private double Value(int r, int c) => _cells.TryGetValue((r, c), out var cell) ? cell.Calc?.Invoke() ?? cell.Number ?? 0 : 0;

        public bool IsEmpty(int r, int c) => !_cells.ContainsKey((r, c));

        public bool Shaded(int r, int c) => c <= 8 && _bands.Contains(r);

        public string Display(int r, int c, out bool number, out bool bold)
        {
            number = bold = false;
            if (!_cells.TryGetValue((r, c), out var cell)) return "";
            bold = cell.Bold;
            number = cell.Calc is not null || cell.Number is not null;
            if (!number)
            {
                number = r == 3 && c > 0; // the headings stand over their numbers
                return cell.Text;
            }
            double v = Value(r, c);
            return cell.Percent ? (v * 100).ToString("0.0", L.Culture) + " %" : v.ToString("#,##0.##", L.Culture);
        }

        /// <summary>What the formula bar shows: the formula, the plain number or the text.</summary>
        public string Content(int r, int c) =>
            !_cells.TryGetValue((r, c), out var cell) ? ""
            : cell.Formula.Length > 0 ? cell.Formula
            : cell.Number is { } v ? v.ToString("0.##", L.Culture)
            : cell.Text;

        /// <summary>Takes what was typed: a number if it reads as one, otherwise text.</summary>
        public void Set(int r, int c, string typed)
        {
            string t = typed.Trim();
            bool bold = _cells.TryGetValue((r, c), out var old) && old.Bold;
            if (old is not null && old.Formula.Length > 0 && t == old.Formula) return; // looked at, not changed
            if (t.Length == 0) _cells.Remove((r, c));
            else if (double.TryParse(t, NumberStyles.Number, L.Culture, out double v)) _cells[(r, c)] = new Cell { Number = v, Bold = bold };
            else _cells[(r, c)] = new Cell { Text = typed, Bold = bold };
        }

        public static string Letters(int c) => c < 26 ? ((char)('A' + c)).ToString() : $"{(char)('A' + c / 26 - 1)}{(char)('A' + c % 26)}";
    }
}
