using System.Runtime.InteropServices;
using Vortice.WIC;

namespace Glar;

/// <summary>
/// Your wallpaper as an image the size of the main monitor, laid out the way
/// Windows shows it (fill, fit, stretch, centre, tile). The desktop glass draws
/// it under your icons, and streaming mode bends it instead of the live screen.
/// </summary>
internal sealed record WallpaperImage(byte[] Bgra, int Width, int Height, string Source);

internal static class WallpaperSource
{
    private const int DWPOS_CENTER = 0, DWPOS_TILE = 1, DWPOS_STRETCH = 2, DWPOS_FIT = 3, DWPOS_FILL = 4, DWPOS_SPAN = 5;

    /// <summary>Loads the wallpaper on a background thread and calls back with it (or null).</summary>
    public static void LoadAsync(Native.RECT monitor, Action<WallpaperImage?> done)
    {
        var t = new Thread(() =>
        {
            WallpaperImage? img = null;
            try
            {
                try { img = Load(monitor); }
                catch (Exception)
                {
                    Thread.Sleep(1500); // Windows may be writing it just now
                    img = Load(monitor);
                }
            }
            catch (Exception ex)
            {
                // Without any picture the glass has nothing to show, and the dock would be invisible.
                Log.Write($"Wallpaper could not be loaded: {ex.Message.Trim()}");
                try { img = Load(monitor, picture: false); } catch (Exception) { }
            }
            done(img);
        })
        { IsBackground = true, Name = "Wallpaper" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    private static WallpaperImage Load(Native.RECT monitor, bool picture = true)
    {
        int mw = Math.Max(1, monitor.Width), mh = Math.Max(1, monitor.Height);
        string? path = null;
        int position = DWPOS_FILL;
        uint background = 0;
        try
        {
            var dw = (IDesktopWallpaper)new DesktopWallpaperCom();
            try
            {
                background = dw.GetBackgroundColor();
                position = dw.GetPosition();
                uint n = dw.GetMonitorDevicePathCount();
                for (uint i = 0; i < n; i++)
                {
                    string id = dw.GetMonitorDevicePathAt(i);
                    var r = dw.GetMonitorRECT(id);
                    if (r.Left == monitor.Left && r.Top == monitor.Top)
                    {
                        path = dw.GetWallpaper(id);
                        break;
                    }
                }
                path ??= dw.GetWallpaper(null);
            }
            finally
            {
                Marshal.ReleaseComObject(dw);
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Wallpaper settings unavailable: {ex.Message}");
        }

        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            // Slideshows and Spotlight keep the current picture here.
            string transcoded = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Windows\Themes\TranscodedWallpaper");
            path = File.Exists(transcoded) ? transcoded : null;
        }

        var buffer = new byte[mw * mh * 4];
        byte br = (byte)(background & 0xFF), bg = (byte)((background >> 8) & 0xFF), bb = (byte)((background >> 16) & 0xFF);
        for (int i = 0; i < buffer.Length; i += 4)
        {
            buffer[i] = bb; buffer[i + 1] = bg; buffer[i + 2] = br; buffer[i + 3] = 255;
        }
        if (path is null || !picture)
        {
            return new WallpaperImage(buffer, mw, mh, "solid colour");
        }

        using var wic = new IWICImagingFactory();
        var file = File.ReadAllBytes(path);
        using var pin = file.AsMemory().Pin(); // it is read from here until the end
        using var stream = wic.CreateStream(file);
        using var decoder = wic.CreateDecoderFromStream(stream, DecodeOptions.CacheOnLoad);
        using var frame = decoder.GetFrame(0);
        var size = frame.Size;
        int iw = Math.Max(1, (int)size.Width), ih = Math.Max(1, (int)size.Height);

        // Size of the picture on screen.
        int sw, sh;
        switch (position)
        {
            case DWPOS_STRETCH:
                sw = mw; sh = mh;
                break;
            case DWPOS_FIT:
            {
                double k = Math.Min((double)mw / iw, (double)mh / ih);
                sw = (int)Math.Round(iw * k); sh = (int)Math.Round(ih * k);
                break;
            }
            case DWPOS_CENTER:
            case DWPOS_TILE:
                sw = iw; sh = ih;
                break;
            default: // fill, span
            {
                double k = Math.Max((double)mw / iw, (double)mh / ih);
                sw = (int)Math.Ceiling(iw * k); sh = (int)Math.Ceiling(ih * k);
                break;
            }
        }
        sw = Math.Max(1, sw); sh = Math.Max(1, sh);

        using var scaler = wic.CreateBitmapScaler();
        scaler.Initialize(frame, (uint)sw, (uint)sh, BitmapInterpolationMode.Fant);
        using var converter = wic.CreateFormatConverter();
        converter.Initialize(scaler, PixelFormat.Format32bppPBGRA, BitmapDitherType.None, null, 0, BitmapPaletteType.Custom);
        var pic = new byte[sw * sh * 4];
        converter.CopyPixels((uint)(sw * 4), pic);

        if (position == DWPOS_TILE)
        {
            for (int y = 0; y < mh; y++)
            for (int x = 0; x < mw; x += sw)
            {
                int n = Math.Min(sw, mw - x);
                Buffer.BlockCopy(pic, (y % sh) * sw * 4, buffer, (y * mw + x) * 4, n * 4);
            }
        }
        else
        {
            // Centre the picture: crops when it is bigger (fill), letterboxes when smaller (fit, centre).
            int ox = (mw - sw) / 2, oy = (mh - sh) / 2;
            for (int y = 0; y < mh; y++)
            {
                int py = y - oy;
                if (py < 0 || py >= sh) continue;
                int x0 = Math.Max(0, ox), x1 = Math.Min(mw, ox + sw);
                if (x1 <= x0) continue;
                Buffer.BlockCopy(pic, (py * sw + (x0 - ox)) * 4, buffer, (y * mw + x0) * 4, (x1 - x0) * 4);
            }
        }
        // Wallpapers are opaque; make sure of it.
        for (int i = 3; i < buffer.Length; i += 4) buffer[i] = 255;
        return new WallpaperImage(buffer, mw, mh, path);
    }
}

[ComImport, Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD")]
internal class DesktopWallpaperCom { }

[ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDesktopWallpaper
{
    void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorId, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
    [return: MarshalAs(UnmanagedType.LPWStr)] string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId);
    [return: MarshalAs(UnmanagedType.LPWStr)] string GetMonitorDevicePathAt(uint index);
    uint GetMonitorDevicePathCount();
    Native.RECT GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorId);
    void SetBackgroundColor(uint color);
    uint GetBackgroundColor();
    void SetPosition(int position);
    int GetPosition();
}
