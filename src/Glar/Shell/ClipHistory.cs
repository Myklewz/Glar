using System.Runtime.InteropServices;

namespace Glar;

/// <summary>Something that was copied.</summary>
internal sealed class Clip
{
    public string? Text;
    public string[]? Files;
    /// <summary>A copied picture as Windows had it, and a small version to show.</summary>
    public byte[]? Dib;
    public IconImage? Picture;
    public int Width, Height;
    public bool Pinned;
    /// <summary>The program it was copied from.</summary>
    public string? From;

    public bool Same(Clip o) => Text is not null ? Text == o.Text
        : Files is not null ? o.Files is not null && Files.SequenceEqual(o.Files)
        : Dib is not null && o.Dib is not null && Dib.AsSpan().SequenceEqual(o.Dib);

    public string Folded => _folded ??= Ui.Fold(Text is null ? Files is null ? "" : string.Join(' ', Files.Select(Path.GetFileName)) : Text.Length > 4000 ? Text[..4000] : Text);
    private string? _folded;
}

/// <summary>
/// Remembers what was copied while Glar runs. It stays in memory; only what is pinned is written
/// to disk. What password managers mark as private is left out, as Windows' own history does.
/// </summary>
internal static class ClipHistory
{
    private const int Most = 40, MostPicture = 48 * 1024 * 1024, MostText = 400_000;
    private static string PinsFile => Path.Combine(AppPaths.Folder, "clipboard.json");
    private static readonly object Gate = new();
    private static List<Clip> _clips = new();
    public static volatile int Version;
    private static Thread? _thread;
    private static uint _threadId;
    private static Native.WndProc? _proc;
    private static uint _ours; // the clipboard's number after we put something there ourselves

    public static List<Clip> Clips { get { lock (Gate) return _clips.ToList(); } }

    public static void Start()
    {
        if (_thread is not null) return;
        try
        {
            if (File.Exists(PinsFile))
                lock (Gate)
                    if (_clips.Count == 0)
                        _clips = (System.Text.Json.JsonSerializer.Deserialize<string[]>(File.ReadAllText(PinsFile)) ?? []).Select(t => new Clip { Text = t, Pinned = true }).ToList();
        }
        catch (Exception ex) { Log.Write($"Pinned clips: {ex.Message}"); }
        _thread = new Thread(Listen) { IsBackground = true, Name = "Clipboard" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    /// <summary>Stops listening and forgets everything that isn't pinned.</summary>
    public static void Stop()
    {
        if (_thread is null) return;
        if (_threadId != 0) Native.PostThreadMessageW(_threadId, Native.WM_QUIT, 0, 0);
        _thread = null;
        Clear();
    }

    private static void Listen()
    {
        _threadId = Native.GetCurrentThreadId();
        _proc = (h, m, w, l) =>
        {
            if (m == 0x031D /* WM_CLIPBOARDUPDATE */)
            {
                // Not at once: the program that copies often isn't done, and others look first too.
                SetTimer(h, 1, 160, 0);
                return 0;
            }
            if (m == 0x0113 /* WM_TIMER */)
            {
                KillTimer(h, 1);
                try { Take(h); } catch (Exception ex) { Log.Write($"Clipboard: {ex.Message}"); }
                return 0;
            }
            return Native.DefWindowProcW(h, m, w, l);
        };
        var wc = new Native.WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<Native.WNDCLASSEX>(), lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
            hInstance = Native.GetModuleHandleW(null), lpszClassName = "Glar.Clipboard",
        };
        Native.RegisterClassExW(ref wc);
        nint hwnd = Native.CreateWindowExW(0, "Glar.Clipboard", "", 0, 0, 0, 0, 0, -3 /* HWND_MESSAGE */, 0, wc.hInstance, 0);
        if (hwnd == 0 || !AddClipboardFormatListener(hwnd)) { Log.Write("Clipboard history: Windows doesn't tell us about copies"); return; }
        while (Native.GetMessageW(out var msg, 0, 0, 0) > 0)
        {
            Native.TranslateMessage(ref msg);
            Native.DispatchMessageW(ref msg);
        }
        RemoveClipboardFormatListener(hwnd);
        Native.DestroyWindow(hwnd);
        Native.UnregisterClassW("Glar.Clipboard", wc.hInstance);
        _threadId = 0;
    }

    private static readonly uint Excluded = RegisterClipboardFormatW("ExcludeClipboardContentFromMonitorProcessing"),
        Ignored = RegisterClipboardFormatW("Clipboard Viewer Ignore"), Allowed = RegisterClipboardFormatW("CanIncludeInClipboardHistory");

    private static void Take(nint hwnd)
    {
        if (GetClipboardSequenceNumber() == Volatile.Read(ref _ours)) return;
        if (IsClipboardFormatAvailable(Excluded) || IsClipboardFormatAvailable(Ignored)) return;
        Native.GetWindowThreadProcessId(GetClipboardOwner() is not 0 and var owner ? owner : Native.GetForegroundWindow(), out uint pid);
        if (!Open(hwnd)) return;
        Clip? clip = null;
        try
        {
            if (IsClipboardFormatAvailable(Allowed) && Bytes(Allowed, 4) is { Length: >= 4 } a && BitConverter.ToInt32(a) == 0) return;
            if (IsClipboardFormatAvailable(15 /* CF_HDROP */))
            {
                nint h = GetClipboardData(15);
                uint n = h == 0 ? 0 : DragQueryFileW(h, uint.MaxValue, null, 0);
                var files = new List<string>();
                for (uint i = 0; i < Math.Min(n, 500); i++)
                {
                    var sb = new char[1024];
                    uint len = DragQueryFileW(h, i, sb, 1024);
                    if (len > 0) files.Add(new string(sb, 0, (int)len));
                }
                if (files.Count > 0) clip = new Clip { Files = files.ToArray() };
            }
            else if (IsClipboardFormatAvailable(13 /* CF_UNICODETEXT */))
            {
                nint h = GetClipboardData(13);
                nint p = h == 0 ? 0 : GlobalLock(h);
                if (p != 0)
                {
                    int max = (int)Math.Min((ulong)GlobalSize(h) / 2, int.MaxValue);
                    string t = max < MostText ? Marshal.PtrToStringUni(p) ?? "" : "";
                    GlobalUnlock(h);
                    if (!string.IsNullOrWhiteSpace(t)) clip = new Clip { Text = t };
                }
            }
            else if (IsClipboardFormatAvailable(8 /* CF_DIB */) && Bytes(8, MostPicture) is { } dib && Small(dib, 420, out int w, out int hgt) is { } small)
            {
                clip = new Clip { Dib = dib, Picture = small, Width = w, Height = hgt };
            }
        }
        finally { CloseClipboard(); }
        if (clip is null) return;
        clip.From = pid == 0 || pid == Environment.ProcessId ? null : Native.GetProcessPath(pid);
        Add(clip);
    }

    private static void Add(Clip clip)
    {
        lock (Gate)
        {
            if (_clips.Find(c => c.Same(clip)) is { } old)
            {
                _clips.Remove(old);
                old.From = clip.From ?? old.From;
                clip = old;
            }
            _clips.Insert(0, clip);
            // The oldest go first; pinned ones stay. Pictures are large, so fewer of them.
            int n = 0, pictures = 0;
            _clips.RemoveAll(c => !c.Pinned && (++n > Most || c.Dib is not null && ++pictures > 12));
        }
        Version++;
    }

    public static void Remove(Clip c)
    {
        lock (Gate) _clips.Remove(c);
        if (c.Pinned) SavePins();
        Version++;
    }

    public static void TogglePin(Clip c)
    {
        c.Pinned = !c.Pinned;
        SavePins();
        Version++;
    }

    /// <summary>Forgets everything but the pinned ones.</summary>
    public static void Clear()
    {
        lock (Gate) _clips.RemoveAll(c => !c.Pinned);
        Version++;
    }

    private static void SavePins() => Json.Save(PinsFile, Clips.Where(c => c is { Pinned: true, Text: not null }).Select(c => c.Text).ToArray());

    // ------------------------------------------------------------------ putting one back

    /// <summary>Makes this the clipboard's content, as if it had just been copied.</summary>
    public static unsafe bool Put(Clip c)
    {
        if (!Open(0)) return false;
        try
        {
            EmptyClipboard();
            bool ok;
            if (c.Text is { } t) ok = Give(13, MemoryMarshal.AsBytes((t + "\0").AsSpan()));
            else if (c.Dib is { } d) ok = Give(8, d);
            else if (c.Files is { } f)
            {
                // DROPFILES: where the list starts, a point, two flags (the last: Unicode), then the names.
                var names = MemoryMarshal.AsBytes((string.Join('\0', f) + "\0\0").AsSpan());
                var all = new byte[20 + names.Length];
                all[0] = 20;
                all[16] = 1;
                names.CopyTo(all.AsSpan(20));
                ok = Give(15, all);
            }
            else ok = false;
            return ok;
        }
        finally
        {
            CloseClipboard();
            Volatile.Write(ref _ours, GetClipboardSequenceNumber());
            Add(c);
        }
    }

    private static unsafe bool Give(uint format, ReadOnlySpan<byte> data)
    {
        nint h = GlobalAlloc(2 /* moveable */, (nuint)data.Length);
        if (h == 0) return false;
        nint p = GlobalLock(h);
        data.CopyTo(new Span<byte>((void*)p, data.Length));
        GlobalUnlock(h);
        if (SetClipboardData(format, h) != 0) return true;
        GlobalFree(h);
        return false;
    }

    private static bool Open(nint hwnd)
    {
        for (int i = 0; i < 8; i++) // whoever just copied may still have it open
        {
            if (OpenClipboard(hwnd)) return true;
            Thread.Sleep(12);
        }
        return false;
    }

    private static byte[]? Bytes(uint format, int most)
    {
        nint h = GetClipboardData(format);
        if (h == 0) return null;
        ulong size = GlobalSize(h);
        nint p = size == 0 || size > (ulong)most ? 0 : GlobalLock(h);
        if (p == 0) return null;
        var data = new byte[size];
        Marshal.Copy(p, data, 0, data.Length);
        GlobalUnlock(h);
        return data;
    }

    /// <summary>A bitmap from the clipboard (24 or 32 bits a pixel), made small enough to show in the list.</summary>
    internal static IconImage? Small(byte[] dib, int most, out int width, out int height)
    {
        width = height = 0;
        if (dib.Length < 40) return null;
        int header = BitConverter.ToInt32(dib, 0), w = BitConverter.ToInt32(dib, 4), h = BitConverter.ToInt32(dib, 8), bits = BitConverter.ToInt16(dib, 14), kind = BitConverter.ToInt32(dib, 16);
        bool down = h < 0;
        h = Math.Abs(h);
        if (header < 40 || w < 1 || h < 1 || bits is not (24 or 32) || kind is not (0 or 3)) return null;
        long stride = ((long)w * bits + 31) / 32 * 4, start = header + (kind == 3 && header == 40 ? 12 : 0);
        if (start + stride * h > dib.Length) return null;
        (width, height) = (w, h);
        int bytes = bits / 8;
        double k = Math.Min(1, most / (double)Math.Max(w, h));
        int sw = Math.Max(1, (int)(w * k)), sh = Math.Max(1, (int)(h * k));
        var px = new byte[sw * sh * 4];
        for (int y = 0; y < sh; y++)
        {
            int y0 = (int)((long)y * h / sh), y1 = Math.Max(y0 + 1, (int)((long)(y + 1) * h / sh));
            for (int x = 0; x < sw; x++)
            {
                int x0 = (int)((long)x * w / sw), x1 = Math.Max(x0 + 1, (int)((long)(x + 1) * w / sw));
                long b = 0, g = 0, r = 0;
                int n = 0;
                // A handful of samples across the area is plenty for a preview.
                for (int yy = y0; yy < y1; yy += Math.Max(1, (y1 - y0) / 4))
                    for (int xx = x0; xx < x1; xx += Math.Max(1, (x1 - x0) / 4))
                    {
                        long o = start + stride * (down ? yy : h - 1 - yy) + (long)xx * bytes;
                        b += dib[o]; g += dib[o + 1]; r += dib[o + 2];
                        n++;
                    }
                int d = (y * sw + x) * 4;
                px[d] = (byte)(b / n); px[d + 1] = (byte)(g / n); px[d + 2] = (byte)(r / n); px[d + 3] = 255;
            }
        }
        return new IconImage(sw, sh, px);
    }

    [DllImport("user32.dll")] private static extern nint SetTimer(nint hwnd, nint id, uint ms, nint proc);
    [DllImport("user32.dll")] private static extern bool KillTimer(nint hwnd, nint id);
    [DllImport("user32.dll")] private static extern bool AddClipboardFormatListener(nint hwnd);
    [DllImport("user32.dll")] private static extern bool RemoveClipboardFormatListener(nint hwnd);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern nint GetClipboardOwner();
    [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormatW(string name);
    [DllImport("user32.dll")] private static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern nint GetClipboardData(uint format);
    [DllImport("user32.dll")] private static extern nint SetClipboardData(uint format, nint data);
    [DllImport("kernel32.dll")] private static extern nint GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint h);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint h);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint h);
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(nint h);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint DragQueryFileW(nint drop, uint index, [Out] char[]? name, uint size);
}
