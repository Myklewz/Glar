using System.Runtime.InteropServices;

namespace Glar;

/// <summary>The icon that follows the mouse while an app is dragged out of the launcher.</summary>
internal sealed class DragGhost : IDisposable
{
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BLENDFUNCTION { public byte Op, Flags, Alpha, Format; }

    [DllImport("user32.dll")]
    private static extern bool UpdateLayeredWindow(nint hwnd, nint screen, ref Native.POINT at, ref Native.POINT size, nint source, ref Native.POINT from, uint key, ref BLENDFUNCTION blend, uint flags);
    [DllImport("user32.dll")] private static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);

    private readonly nint _hwnd;
    private readonly int _size;

    public DragGhost(IconImage? icon, int size, bool inCapture)
    {
        _size = size;
        _hwnd = Native.CreateWindowExW(Native.WS_EX_TOPMOST | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT,
            "Static", "", Native.WS_POPUP, 0, 0, size, size, 0, 0, Native.GetModuleHandleW(null), 0);
        if (_hwnd == 0 || icon is null) return;
        // Like the dock: out of recordings unless the user wants it in them.
        if (!inCapture) Native.SetWindowDisplayAffinity(_hwnd, Native.WDA_EXCLUDEFROMCAPTURE);
        nint screen = GetDC(0), dc = CreateCompatibleDC(screen);
        var bmi = new Native.BITMAPINFOHEADER { biSize = (uint)Marshal.SizeOf<Native.BITMAPINFOHEADER>(), biWidth = size, biHeight = -size, biPlanes = 1, biBitCount = 32 };
        nint dib = Native.CreateDIBSection(dc, ref bmi, 0, out nint bits, 0, 0);
        if (dib != 0)
        {
            Marshal.Copy(Scaled(icon, size), 0, bits, size * size * 4);
            nint old = SelectObject(dc, dib);
            Native.POINT at = new(-32000, -32000), dims = new(size, size), from = new(0, 0);
            var blend = new BLENDFUNCTION { Alpha = 235, Format = 1 /* per-pixel alpha */ };
            UpdateLayeredWindow(_hwnd, screen, ref at, ref dims, dc, ref from, 0, ref blend, 2 /* alpha */);
            SelectObject(dc, old);
            DeleteObject(dib);
        }
        DeleteDC(dc);
        ReleaseDC(0, screen);
    }

    /// <summary>Smoothly scaled, premultiplied pixels.</summary>
    private static byte[] Scaled(IconImage icon, int size)
    {
        var to = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float sx = Math.Clamp((x + 0.5f) * icon.Width / size - 0.5f, 0, icon.Width - 1), sy = Math.Clamp((y + 0.5f) * icon.Height / size - 0.5f, 0, icon.Height - 1);
                int x0 = (int)sx, y0 = (int)sy, x1 = Math.Min(x0 + 1, icon.Width - 1), y1 = Math.Min(y0 + 1, icon.Height - 1);
                float fx = sx - x0, fy = sy - y0;
                for (int c = 0; c < 4; c++)
                {
                    float P(int px, int py) => icon.Pixels[(py * icon.Width + px) * 4 + c];
                    float v = (P(x0, y0) * (1 - fx) + P(x1, y0) * fx) * (1 - fy) + (P(x0, y1) * (1 - fx) + P(x1, y1) * fx) * fy;
                    to[(y * size + x) * 4 + c] = (byte)(v + 0.5f);
                }
            }
        return to;
    }

    public void MoveTo(Native.POINT p)
    {
        if (_hwnd != 0) Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, p.X - _size / 2, p.Y - _size / 2, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
    }

    public void Dispose()
    {
        if (_hwnd != 0) Native.DestroyWindow(_hwnd);
    }
}
