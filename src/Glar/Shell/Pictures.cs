using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Vortice.WIC;

namespace Glar;

/// <summary>
/// Own pictures for the launcher button and for apps, still or moving (GIF). The file is copied
/// into Glar's folder, so it stays when the original goes.
/// </summary>
internal static class Pictures
{
    public const string Launcher = "launcher", Glyph = "\uEB9F";
    private static string Folder => Path.Combine(AppPaths.Folder, "pictures");

    private sealed class Moving
    {
        public required IconImage[] Frames;
        public required int[] Until; // ms from the start, for each frame
        public IconImage Now => Frames.Length == 1 ? Frames[0] : Frames[Index((int)(Environment.TickCount64 % Until[^1]))];
        private int Index(int ms)
        {
            int i = Array.BinarySearch(Until, ms + 1);
            return Math.Min(i < 0 ? ~i : i, Frames.Length - 1);
        }
        public int Step => Frames.Length == 1 ? 0 : Index((int)(Environment.TickCount64 % Until[^1]));
    }

    private static readonly ConcurrentDictionary<(string File, int Size), Moving?> _loaded = new();

    public static bool Has(string key) => App.Settings.Pictures.ContainsKey(key);

    /// <summary>The picture chosen for this app (or the launcher) as it looks at this moment; null if there is none, or it is still loading.</summary>
    public static IconImage? Get(string key, int size)
    {
        if (App.Settings.Pictures.Count == 0 || !App.Settings.Pictures.TryGetValue(key, out var file)) return null;
        size = Math.Clamp(size, 16, 256);
        var id = (file, size);
        if (_loaded.TryGetValue(id, out var m)) return m?.Now;
        _loaded[id] = null;
        Task.Run(() =>
        {
            try
            {
                _loaded[id] = Read(Path.Combine(Folder, Path.GetFileName(file)), size);
                App.Post(App.MarkAllDirty);
            }
            catch (Exception ex) { Log.Write($"Picture {file}: {ex.Message}"); }
        });
        return null;
    }

    /// <summary>True when a moving picture has gone on to its next frame since the last call.</summary>
    public static bool Turned(ref int seen)
    {
        if (App.Settings.Pictures.Count == 0) return false;
        int now = 17;
        foreach (var m in _loaded.Values) if (m is { Frames.Length: > 1 }) now = now * 31 + m.Step;
        if (now == seen) return false;
        seen = now;
        return true;
    }

    /// <summary>Copies the file in and uses it; null goes back to the original icon.</summary>
    public static void Set(string key, string? file)
    {
        var all = App.Settings.Pictures;
        if (all.Remove(key, out var old) && !all.ContainsValue(old))
        {
            foreach (var id in _loaded.Keys.Where(k => k.File == old).ToList()) _loaded.TryRemove(id, out _);
            try { File.Delete(Path.Combine(Folder, Path.GetFileName(old))); } catch { /* still being read: it stays */ }
        }
        if (file is null) return;
        Directory.CreateDirectory(Folder);
        string name = Guid.NewGuid().ToString("N")[..12] + Path.GetExtension(file).ToLowerInvariant();
        File.Copy(file, Path.Combine(Folder, name), true);
        all[key] = name;
    }

    private static Moving Read(string path, int size)
    {
        var data = File.ReadAllBytes(path);
        using var pin = data.AsMemory().Pin(); // it is read from here until the end
        using var wic = new IWICImagingFactory();
        using var stream = wic.CreateStream(data);
        using var decoder = wic.CreateDecoderFromStream(stream, DecodeOptions.CacheOnLoad);
        int count = (int)Math.Min(decoder.FrameCount, 240);
        if (count <= 1)
        {
            using var only = decoder.GetFrame(0);
            int w = (int)only.Size.Width, h = (int)only.Size.Height;
            return new Moving { Frames = [Fit(wic, Pixels(wic, only, w, h), w, h, size)], Until = [1] };
        }
        // Each frame of a GIF is a patch on the one before.
        int cw = 0, ch = 0;
        using (var meta = decoder.MetadataQueryReader)
        {
            cw = Number(meta, "/logscrdesc/Width");
            ch = Number(meta, "/logscrdesc/Height");
        }
        using (var first = decoder.GetFrame(0)) { if (cw < 1) cw = (int)first.Size.Width; if (ch < 1) ch = (int)first.Size.Height; }
        var canvas = new byte[cw * ch * 4];
        var frames = new List<IconImage>();
        var until = new List<int>();
        int time = 0;
        for (int i = 0; i < count; i++)
        {
            using var f = decoder.GetFrame((uint)i);
            using var meta = f.MetadataQueryReader;
            int fw = (int)f.Size.Width, fh = (int)f.Size.Height;
            int left = Number(meta, "/imgdesc/Left"), top = Number(meta, "/imgdesc/Top"), delay = Number(meta, "/grctlext/Delay") * 10, disposal = Number(meta, "/grctlext/Disposal");
            var px = Pixels(wic, f, fw, fh);
            byte[]? before = disposal == 3 ? (byte[])canvas.Clone() : null;
            for (int y = 0; y < fh; y++)
            {
                if (top + y >= ch) break;
                for (int x = 0; x < fw && left + x < cw; x++)
                {
                    int s = (y * fw + x) * 4, d = ((top + y) * cw + left + x) * 4;
                    if (px[s + 3] < 128) continue;
                    canvas[d] = px[s]; canvas[d + 1] = px[s + 1]; canvas[d + 2] = px[s + 2]; canvas[d + 3] = 255;
                }
            }
            frames.Add(Fit(wic, canvas, cw, ch, size));
            until.Add(time += delay < 20 ? 100 : delay); // what browsers do with "as fast as possible"
            if (before is not null) canvas = before;
            else if (disposal == 2)
                for (int y = top; y < Math.Min(top + fh, ch); y++) Array.Clear(canvas, (y * cw + left) * 4, Math.Min(fw, cw - left) * 4);
        }
        return new Moving { Frames = frames.ToArray(), Until = until.ToArray() };
    }

    private static int Number(IWICMetadataQueryReader? r, string name)
    {
        try { return r is null ? 0 : Convert.ToInt32(r.GetMetadataByName(name)); }
        catch { return 0; } // it doesn't say
    }

    private static byte[] Pixels(IWICImagingFactory wic, IWICBitmapSource source, int w, int h)
    {
        using var conv = wic.CreateFormatConverter();
        conv.Initialize(source, PixelFormat.Format32bppPBGRA, BitmapDitherType.None, null, 0, BitmapPaletteType.Custom);
        var px = new byte[w * h * 4];
        conv.CopyPixels((uint)(w * 4), px);
        return px;
    }

    /// <summary>
    /// A cut-out picture (see-through corners) is shown whole; anything else fills a rounded
    /// tile, like the app icons around it.
    /// </summary>
    private static IconImage Fit(IWICImagingFactory wic, byte[] px, int w, int h, int size)
    {
        bool cutOut = px[3] < 128 || px[(w - 1) * 4 + 3] < 128 || px[(h - 1) * w * 4 + 3] < 128 || px[(w * h - 1) * 4 + 3] < 128;
        double k = cutOut ? Math.Min(size / (double)w, size / (double)h) : Math.Max(size / (double)w, size / (double)h);
        int sw = Math.Max(1, (int)Math.Round(w * k)), sh = Math.Max(1, (int)Math.Round(h * k));
        using var pin = px.AsMemory().Pin();
        byte[] scaled;
        unsafe
        {
            using var bmp = wic.CreateBitmapFromMemory((uint)w, (uint)h, PixelFormat.Format32bppPBGRA, new ReadOnlySpan<byte>(pin.Pointer, px.Length), (uint)(w * 4));
            using var scaler = wic.CreateBitmapScaler();
            scaler.Initialize(bmp, (uint)sw, (uint)sh, BitmapInterpolationMode.Fant);
            scaled = Pixels(wic, scaler, sw, sh);
        }
        var o = new byte[size * size * 4];
        int ox = (size - sw) / 2, oy = (size - sh) / 2;
        for (int y = 0; y < size; y++)
        {
            int sy = y - oy;
            if (sy < 0 || sy >= sh) continue;
            for (int x = 0; x < size; x++)
            {
                int sx = x - ox;
                if (sx < 0 || sx >= sw) continue;
                float a = cutOut ? 1 : Tile(x + 0.5f, y + 0.5f, size);
                if (a <= 0) continue;
                int s = (sy * sw + sx) * 4, d = (y * size + x) * 4;
                for (int c = 0; c < 4; c++) o[d + c] = (byte)(scaled[s + c] * a);
            }
        }
        return new IconImage(size, size, o);
    }

    /// <summary>How much of this pixel is inside the tile, with a soft edge.</summary>
    private static float Tile(float x, float y, int size)
    {
        float m = size * 0.05f, half = size / 2f - m, r = size * 0.22f;
        float qx = MathF.Abs(x - size / 2f) - half + r, qy = MathF.Abs(y - size / 2f) - half + r;
        float d = MathF.Sqrt(MathF.Pow(MathF.Max(qx, 0), 2) + MathF.Pow(MathF.Max(qy, 0), 2)) + MathF.Min(MathF.Max(qx, qy), 0) - r;
        return Math.Clamp(0.5f - d, 0, 1);
    }

    // ------------------------------------------------------------------ choosing one

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OPENFILENAME
    {
        public int lStructSize;
        public nint hwndOwner, hInstance;
        public string lpstrFilter;
        public nint lpstrCustomFilter;
        public int nMaxCustFilter, nFilterIndex;
        public nint lpstrFile;
        public int nMaxFile;
        public nint lpstrFileTitle;
        public int nMaxFileTitle;
        public string? lpstrInitialDir, lpstrTitle;
        public int Flags;
        public short nFileOffset, nFileExtension;
        public string? lpstrDefExt;
        public nint lCustData, lpfnHook, lpTemplateName, pvReserved;
        public int dwReserved, FlagsEx;
    }

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode)] private static extern bool GetOpenFileNameW(ref OPENFILENAME ofn);
    private static int _asking;

    /// <summary>Windows' own file dialog, on a thread of its own so the dock goes on meanwhile.</summary>
    public static void Ask(string title, Action<string> done)
    {
        if (Interlocked.Exchange(ref _asking, 1) == 1) return;
        var t = new Thread(() =>
        {
            string? picked = null;
            nint buffer = Marshal.AllocHGlobal(4096);
            try
            {
                Marshal.WriteInt16(buffer, 0);
                var ofn = new OPENFILENAME
                {
                    lStructSize = Marshal.SizeOf<OPENFILENAME>(),
                    lpstrFilter = "GIF, PNG, JPG, WebP\0*.gif;*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.ico\0\0",
                    lpstrFile = buffer, nMaxFile = 2048, lpstrTitle = title,
                    lpstrInitialDir = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                    Flags = 0x1000 | 0x800 | 0x4 | 0x8 | 0x80000, // the file must exist; no read-only box; leave the current folder; the modern dialog
                };
                if (GetOpenFileNameW(ref ofn)) picked = Marshal.PtrToStringUni(buffer);
            }
            catch (Exception ex) { Log.Write($"File dialog: {ex.Message}"); }
            finally
            {
                Marshal.FreeHGlobal(buffer);
                _asking = 0;
            }
            if (picked is not null) App.Post(() => done(picked));
        })
        { IsBackground = true, Name = "Picture" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }
}
