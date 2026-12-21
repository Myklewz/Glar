using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Glar;

/// <summary>
/// Loads app icons on a background STA thread (shell icon extraction can be slow)
/// and caches them. Get() returns null until the icon is ready; Changed is set
/// whenever new icons arrive, so the UI can redraw.
/// </summary>
internal sealed class IconLoader : IDisposable
{
    private readonly ConcurrentDictionary<(string, int), IconImage?> _cache = new();
    private readonly BlockingCollection<(string Source, int Size)> _queue = new();
    private readonly Thread _thread;
    private volatile bool _changed;

    public IconLoader()
    {
        _thread = new Thread(Worker) { IsBackground = true, Name = "Icon loader" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    /// <summary>True once since the last call if new icons have loaded.</summary>
    public bool TakeChanged()
    {
        if (!_changed) return false;
        _changed = false;
        return true;
    }

    /// <summary>Drops the cached pictures of a source, so it is loaded again (an icon that changes).</summary>
    public void Forget(string source)
    {
        foreach (var key in _cache.Keys.Where(k => k.Item1 == source).ToList()) _cache.TryRemove(key, out _);
        _changed = true;
    }

    /// <summary>The icon for a shell parsing name or file path, at a pixel size; null while loading.</summary>
    public IconImage? Get(string source, int sizePx)
    {
        sizePx = Math.Clamp(sizePx, 16, 256);
        var key = (source, sizePx);
        if (_cache.TryGetValue(key, out var icon)) return icon;
        if (_cache.TryAdd(key, null))
        {
            _queue.Add(key);
        }
        return null;
    }

    private void Worker()
    {
        foreach (var (source, size) in _queue.GetConsumingEnumerable())
        {
            try
            {
                _cache[(source, size)] = Load(source, size);
                _changed = true;
            }
            catch (Exception ex)
            {
                Log.Write($"Icon for {source} failed: {ex.Message}");
            }
        }
    }

    private static IconImage? Load(string source, int size)
    {
        // "thumb:" + path asks for the file's thumbnail (a photo's picture), else its icon.
        bool thumb = source.StartsWith("thumb:", StringComparison.Ordinal);
        var item = ShellInterop.CreateItem(thumb ? source[6..] : source);
        try
        {
            if (item is not IShellItemImageFactory factory) return null;
            int flags = thumb ? ShellInterop.SIIGBF_BIGGERSIZEOK : ShellInterop.SIIGBF_ICONONLY | ShellInterop.SIIGBF_BIGGERSIZEOK;
            int hr = factory.GetImage(new Native.SIZE(size, size), flags, out nint hbmp);
            if (hr != 0 || hbmp == 0) return null;
            try
            {
                return FromHBitmap(hbmp);
            }
            finally
            {
                Native.DeleteObject(hbmp);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(item);
        }
    }

    /// <summary>Reads a 32-bit GDI bitmap into premultiplied BGRA, top-down.</summary>
    public static unsafe IconImage? FromHBitmap(nint hbmp)
    {
        if (Native.GetObjectW(hbmp, Marshal.SizeOf<Native.BITMAP>(), out var bm) == 0) return null;
        int w = bm.bmWidth, h = Math.Abs(bm.bmHeight);
        if (w <= 0 || h <= 0) return null;
        var bmi = new Native.BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<Native.BITMAPINFOHEADER>(),
            biWidth = w,
            biHeight = -h,
            biPlanes = 1,
            biBitCount = 32,
        };
        var pixels = new byte[w * h * 4];
        nint hdc = Native.CreateCompatibleDC(0);
        try
        {
            fixed (byte* p = pixels)
            {
                if (Native.GetDIBits(hdc, hbmp, 0, (uint)h, p, ref bmi, 0) == 0) return null;
            }
        }
        finally
        {
            Native.DeleteDC(hdc);
        }
        NormalizeAlpha(pixels);
        return new IconImage(w, h, pixels);
    }

    /// <summary>Shell bitmaps are usually premultiplied already; some are straight alpha or have no alpha at all.</summary>
    public static void NormalizeAlpha(byte[] px)
    {
        bool anyAlpha = false, straight = false;
        for (int i = 0; i < px.Length; i += 4)
        {
            byte a = px[i + 3];
            if (a != 0) anyAlpha = true;
            if (px[i] > a || px[i + 1] > a || px[i + 2] > a) straight = true;
        }
        if (!anyAlpha)
        {
            for (int i = 0; i < px.Length; i += 4) px[i + 3] = 255;
            return;
        }
        if (straight)
        {
            for (int i = 0; i < px.Length; i += 4)
            {
                int a = px[i + 3];
                px[i] = (byte)(px[i] * a / 255);
                px[i + 1] = (byte)(px[i + 1] * a / 255);
                px[i + 2] = (byte)(px[i + 2] * a / 255);
            }
        }
    }

    /// <summary>Renders a window or tray icon (HICON) into premultiplied BGRA.</summary>
    public static unsafe IconImage? FromHIcon(nint hicon, int size)
    {
        if (hicon == 0) return null;
        var bmi = new Native.BITMAPINFOHEADER
        {
            biSize = (uint)Marshal.SizeOf<Native.BITMAPINFOHEADER>(),
            biWidth = size,
            biHeight = -size,
            biPlanes = 1,
            biBitCount = 32,
        };
        nint hdc = Native.CreateCompatibleDC(0);
        nint dib = Native.CreateDIBSection(hdc, ref bmi, 0, out nint bits, 0, 0);
        if (dib == 0) { Native.DeleteDC(hdc); return null; }
        nint old = Native.SelectObject(hdc, dib);
        try
        {
            new Span<byte>((void*)bits, size * size * 4).Clear();
            Native.DrawIconEx(hdc, 0, 0, hicon, size, size, 0, 0, Native.DI_NORMAL);
            var pixels = new Span<byte>((void*)bits, size * size * 4).ToArray();

            bool anyAlpha = false;
            for (int i = 3; i < pixels.Length; i += 4) if (pixels[i] != 0) { anyAlpha = true; break; }
            if (!anyAlpha)
            {
                // An old-style icon without alpha: use its mask for transparency.
                new Span<byte>((void*)bits, size * size * 4).Clear();
                Native.DrawIconEx(hdc, 0, 0, hicon, size, size, 0, 0, Native.DI_MASK);
                var mask = new Span<byte>((void*)bits, size * size * 4);
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    pixels[i + 3] = mask[i] == 0 ? (byte)255 : (byte)0;
                    if (pixels[i + 3] == 0) { pixels[i] = pixels[i + 1] = pixels[i + 2] = 0; }
                }
            }
            NormalizeAlpha(pixels);
            return new IconImage(size, size, pixels);
        }
        finally
        {
            Native.SelectObject(hdc, old);
            Native.DeleteObject(dib);
            Native.DeleteDC(hdc);
        }
    }

    public void Dispose() => _queue.CompleteAdding();
}
