using System.Runtime.InteropServices;

namespace Glar;

/// <summary>Plain pictures of the screen and of single windows, as opaque BGRA.</summary>
internal static class ScreenGrab
{
    [DllImport("user32.dll")] private static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint hwnd, nint dc, uint flags);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(nint dc, int x, int y, int w, int h, nint from, int sx, int sy, uint op);

    /// <summary>What is on the screen in this rectangle right now.</summary>
    public static byte[]? Screen(Native.RECT r) => Draw(r.Width, r.Height, dc =>
    {
        nint screen = GetDC(0);
        try { return BitBlt(dc, 0, 0, r.Width, r.Height, screen, r.Left, r.Top, 0x00CC0020 | 0x40000000 /* SRCCOPY | CAPTUREBLT */); }
        finally { ReleaseDC(0, screen); }
    });

    /// <summary>A window's own picture, even where others cover it. <paramref name="frame"/> is its visible frame.</summary>
    public static byte[]? Window(nint hwnd, Native.RECT frame)
    {
        if (!Native.GetWindowRect(hwnd, out var whole) || whole.Width <= 0 || whole.Height <= 0) return null;
        var all = Draw(whole.Width, whole.Height, dc => PrintWindow(hwnd, dc, 2 /* PW_RENDERFULLCONTENT */));
        if (all is null) return null;
        // The window rectangle includes an invisible resize border: cut it off.
        int w = frame.Width, h = frame.Height, ox = frame.Left - whole.Left, oy = frame.Top - whole.Top;
        if (ox < 0 || oy < 0 || ox + w > whole.Width || oy + h > whole.Height) return null;
        var px = new byte[w * h * 4];
        for (int y = 0; y < h; y++) Buffer.BlockCopy(all, ((y + oy) * whole.Width + ox) * 4, px, y * w * 4, w * 4);
        return px;
    }

    private static unsafe byte[]? Draw(int w, int h, Func<nint, bool> draw)
    {
        if (w <= 0 || h <= 0 || (long)w * h > 40_000_000) return null;
        var bmi = new Native.BITMAPINFOHEADER { biSize = (uint)Marshal.SizeOf<Native.BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        nint dc = Native.CreateCompatibleDC(0);
        nint dib = Native.CreateDIBSection(dc, ref bmi, 0, out nint bits, 0, 0);
        if (dib == 0) { Native.DeleteDC(dc); return null; }
        nint old = Native.SelectObject(dc, dib);
        try
        {
            if (!draw(dc)) return null;
            var px = new Span<byte>((void*)bits, w * h * 4).ToArray();
            for (int i = 3; i < px.Length; i += 4) px[i] = 255;
            return px;
        }
        finally
        {
            Native.SelectObject(dc, old);
            Native.DeleteObject(dib);
            Native.DeleteDC(dc);
        }
    }
}
