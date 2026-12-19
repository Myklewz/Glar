using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GlassDock;

/// <summary>What is being dragged over the dock: files and folders, or web links.</summary>
internal sealed record DropPayload(IReadOnlyList<string> Paths, IReadOnlyList<string> Urls)
{
    public bool IsEmpty => Paths.Count == 0 && Urls.Count == 0;

    /// <summary>Everything, paths first, as you'd pass it on a command line.</summary>
    public IEnumerable<string> All => Paths.Concat(Urls);
}

/// <summary>Receives drag-and-drop events for a window, in its own DIP coordinates.</summary>
internal interface IDropHandler
{
    /// <summary>Returns the DROPEFFECT to show.</summary>
    uint DragEnter(DropPayload payload, Native.POINT screen, uint keys);
    uint DragOver(Native.POINT screen, uint keys);
    void DragLeave();
    uint Drop(DropPayload payload, Native.POINT screen, uint keys);
}


// The data object is taken as a raw pointer and read through its vtable. Letting .NET
// wrap it (and the STGMEDIUM it returns) double-releases objects that belong to the
// drag source, which corrupts memory and crashes the process a moment later.
[ComImport, Guid("00000122-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IOleDropTarget
{
    // The point (a POINTL passed by value) is taken as one 64-bit number.
    [PreserveSig] int DragEnter(nint data, uint keys, long pt, ref uint effect);
    [PreserveSig] int DragOver(uint keys, long pt, ref uint effect);
    [PreserveSig] int DragLeave();
    [PreserveSig] int Drop(nint data, uint keys, long pt, ref uint effect);
}

[ComImport, Guid("4657278B-411B-11D2-839A-00C04FD918D0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDropTargetHelper
{
    [PreserveSig] int DragEnter(nint hwndTarget, nint data, ref Native.POINT pt, uint effect);
    [PreserveSig] int DragLeave();
    [PreserveSig] int DragOver(ref Native.POINT pt, uint effect);
    [PreserveSig] int Drop(nint data, ref Native.POINT pt, uint effect);
    [PreserveSig] int Show([MarshalAs(UnmanagedType.Bool)] bool show);
}

[ComImport, Guid("4657278A-411B-11D2-839A-00C04FD918D0")]
internal class DragDropHelperCom { }

/// <summary>
/// Makes a window a drop target. The shell's drag image (the thumbnail that follows
/// the mouse) keeps showing over it, and the handler sees plain paths and links.
/// </summary>
[ComVisible(true)]
internal sealed unsafe class DropTarget : IOleDropTarget
{
    public const uint DROPEFFECT_NONE = 0, DROPEFFECT_COPY = 1, DROPEFFECT_MOVE = 2, DROPEFFECT_LINK = 4;
    private const ushort CF_UNICODETEXT = 13, CF_HDROP = 15;
    private const uint TYMED_HGLOBAL = 1, DVASPECT_CONTENT = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct FORMATETC
    {
        public ushort cfFormat;
        public nint ptd;
        public uint dwAspect;
        public int lindex;
        public uint tymed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STGMEDIUM
    {
        public uint tymed;
        public nint handle;
        public nint pUnkForRelease;
    }

    private readonly nint _hwnd;
    private readonly IDropHandler _handler;
    private readonly IDropTargetHelper? _helper;
    private DropPayload? _payload;

    private DropTarget(nint hwnd, IDropHandler handler)
    {
        _hwnd = hwnd;
        _handler = handler;
        try
        {
            _helper = (IDropTargetHelper)new DragDropHelperCom();
        }
        catch (Exception ex)
        {
            Log.Write($"Drag image helper unavailable: {ex.Message}");
        }
    }

    public static DropTarget? Register(nint hwnd, IDropHandler handler)
    {
        try
        {
            OleInitialize(0); // S_FALSE when the thread already has it
            var target = new DropTarget(hwnd, handler);
            int hr = RegisterDragDrop(hwnd, target);
            if (hr != 0)
            {
                Log.Write($"Drag and drop unavailable (0x{hr:X8})");
                return null;
            }
            Log.Write("Drag and drop on");
            return target;
        }
        catch (Exception ex)
        {
            Log.Write($"Drag and drop unavailable: {ex.Message}");
            return null;
        }
    }

    public static void Unregister(nint hwnd)
    {
        try { RevokeDragDrop(hwnd); } catch { }
    }

    int IOleDropTarget.DragEnter(nint data, uint keys, long pt, ref uint effect)
    {
        var p = ToPoint(pt);
        uint allowed = effect;
        Log.Write("Drag entering the dock");
        try
        {
            _payload = Read(data);
            Log.Write($"Drag over the dock: {_payload.Paths.Count} file(s), {_payload.Urls.Count} link(s)");
            effect = _payload.IsEmpty ? DROPEFFECT_NONE : Pick(_handler.DragEnter(_payload, p, keys), allowed);
        }
        catch (Exception ex)
        {
            Log.Write($"Drag enter failed: {ex.Message}");
            effect = DROPEFFECT_NONE;
        }
        try { _helper?.DragEnter(_hwnd, data, ref p, effect); } catch { }
        return 0;
    }

    int IOleDropTarget.DragOver(uint keys, long pt, ref uint effect)
    {
        var p = ToPoint(pt);
        uint allowed = effect;
        try
        {
            effect = _payload is null || _payload.IsEmpty ? DROPEFFECT_NONE : Pick(_handler.DragOver(p, keys), allowed);
        }
        catch (Exception ex)
        {
            Log.Write($"Drag over failed: {ex.Message}");
            effect = DROPEFFECT_NONE;
        }
        try { _helper?.DragOver(ref p, effect); } catch { }
        return 0;
    }

    int IOleDropTarget.DragLeave()
    {
        try { _helper?.DragLeave(); } catch { }
        _payload = null;
        try { _handler.DragLeave(); } catch (Exception ex) { Log.Write($"Drag leave failed: {ex.Message}"); }
        return 0;
    }

    int IOleDropTarget.Drop(nint data, uint keys, long pt, ref uint effect)
    {
        var p = ToPoint(pt);
        uint allowed = effect;
        try
        {
            var payload = _payload ?? Read(data);
            effect = payload.IsEmpty ? DROPEFFECT_NONE : Pick(_handler.Drop(payload, p, keys), allowed);
            Log.Write($"Dropped on the dock (effect {effect})");
        }
        catch (Exception ex)
        {
            Log.Write($"Drop failed: {ex}");
            effect = DROPEFFECT_NONE;
        }
        try { _helper?.Drop(data, ref p, effect); } catch { }
        _payload = null;
        return 0;
    }

    private static Native.POINT ToPoint(long pt) => new((int)(pt & 0xFFFFFFFF), (int)(pt >> 32));

    /// <summary>Uses the wanted effect if the source allows it, else whatever it does allow.</summary>
    private static uint Pick(uint wanted, uint allowed)
    {
        if (wanted == DROPEFFECT_NONE) return DROPEFFECT_NONE;
        if ((wanted & allowed) != 0) return wanted & allowed;
        foreach (var e in new[] { DROPEFFECT_COPY, DROPEFFECT_LINK, DROPEFFECT_MOVE })
            if ((allowed & e) != 0) return e;
        return DROPEFFECT_NONE;
    }

    // ------------------------------------------------------------------ reading the data

    private static readonly ushort CF_URL = (ushort)RegisterClipboardFormatW("UniformResourceLocatorW");

    private static DropPayload Read(nint data)
    {
        var paths = new List<string>();
        var urls = new List<string>();
        if (data == 0) return new DropPayload(paths, urls);

        if (TryGet(data, CF_HDROP, out var medium))
        {
            try
            {
                uint n = DragQueryFileW(medium.handle, 0xFFFFFFFF, null, 0);
                for (uint i = 0; i < n && i < 500; i++)
                {
                    uint len = DragQueryFileW(medium.handle, i, null, 0);
                    if (len == 0) continue;
                    var buf = new char[len + 1];
                    fixed (char* b = buf)
                    {
                        uint got = DragQueryFileW(medium.handle, i, b, len + 1);
                        paths.Add(new string(b, 0, (int)Math.Min(got, len)));
                    }
                }
            }
            finally
            {
                ReleaseStgMedium(&medium);
            }
        }
        if (paths.Count == 0)
        {
            string? text = null;
            if (CF_URL != 0 && TryGet(data, CF_URL, out medium)) text = ReadText(&medium);
            if (text is null && TryGet(data, CF_UNICODETEXT, out medium)) text = ReadText(&medium);
            if (text is not null)
            {
                foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (Uri.TryCreate(line, UriKind.Absolute, out var uri) && (uri.Scheme == "http" || uri.Scheme == "https"))
                        urls.Add(uri.AbsoluteUri);
                }
            }
        }
        return new DropPayload(paths, urls);
    }

    /// <summary>IDataObject::QueryGetData then GetData, through the object's vtable.</summary>
    private static bool TryGet(nint data, ushort format, out STGMEDIUM medium)
    {
        medium = default;
        var fmt = new FORMATETC { cfFormat = format, dwAspect = DVASPECT_CONTENT, lindex = -1, tymed = TYMED_HGLOBAL };
        var vtbl = *(nint**)data;
        var queryGetData = (delegate* unmanaged[Stdcall]<nint, FORMATETC*, int>)vtbl[5];
        var getData = (delegate* unmanaged[Stdcall]<nint, FORMATETC*, STGMEDIUM*, int>)vtbl[3];
        if (queryGetData(data, &fmt) != 0) return false;
        STGMEDIUM m;
        if (getData(data, &fmt, &m) != 0) return false;
        if (m.tymed != TYMED_HGLOBAL || m.handle == 0)
        {
            ReleaseStgMedium(&m);
            return false;
        }
        medium = m;
        return true;
    }

    private static string? ReadText(STGMEDIUM* medium)
    {
        try
        {
            nint p = GlobalLock(medium->handle);
            if (p == 0) return null;
            try
            {
                int max = (int)Math.Min((long)GlobalSize(medium->handle) / 2, 64 * 1024);
                return new string((char*)p, 0, max).Split('\0')[0];
            }
            finally
            {
                GlobalUnlock(medium->handle);
            }
        }
        finally
        {
            ReleaseStgMedium(medium);
        }
    }

    [DllImport("ole32.dll")] private static extern int OleInitialize(nint reserved);
    [DllImport("ole32.dll")] private static extern int RegisterDragDrop(nint hwnd, IOleDropTarget target);
    [DllImport("ole32.dll")] private static extern int RevokeDragDrop(nint hwnd);
    [DllImport("ole32.dll")] private static extern void ReleaseStgMedium(STGMEDIUM* medium);
    [DllImport("shell32.dll")] private static extern uint DragQueryFileW(nint hDrop, uint index, char* file, uint size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormatW(string name);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint h);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint h);
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(nint h);
}

/// <summary>Opens dropped files and links in a particular app.</summary>
internal static class OpenWith
{
    /// <summary>Opens the items in the app. Returns false if the app can't take them.</summary>
    public static bool Open(AppEntry app, DropPayload payload)
    {
        // The program of a running window is the real one (a shortcut may point at a launcher stub).
        string? exe = App.Windows.WindowsOf(app).Select(w => w.ExePath).FirstOrDefault(p => p is not null && File.Exists(p))
                      ?? (app.FilePath is { } f && File.Exists(f) ? f : null);
        try
        {
            Native.AllowSetForegroundWindow(-1);
            if (exe is not null && exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                // ArgumentList quotes each item properly (paths with spaces, URLs with &).
                var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
                foreach (var item in payload.All) psi.ArgumentList.Add(item);
                var dir = payload.Paths.Select(Path.GetDirectoryName).FirstOrDefault(d => !string.IsNullOrEmpty(d) && Directory.Exists(d));
                if (dir is not null) psi.WorkingDirectory = dir;
                Process.Start(psi);
                return true;
            }
            if (!app.IsExe && payload.Paths.Count > 0)
            {
                return ActivateForFiles(app.Id, payload.Paths);
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Could not open {payload.All.Count()} item(s) with {app.Name}: {ex.Message}");
        }
        return false;
    }

    /// <summary>Store apps: hand the files to the app through Windows' activation manager.</summary>
    private static bool ActivateForFiles(string aumid, IReadOnlyList<string> paths)
    {
        var pidls = new List<nint>();
        try
        {
            foreach (var p in paths)
            {
                if (SHParseDisplayName(p, 0, out nint pidl, 0, out _) == 0 && pidl != 0) pidls.Add(pidl);
            }
            if (pidls.Count == 0) return false;
            if (SHCreateShellItemArrayFromIDLists((uint)pidls.Count, pidls.ToArray(), out var array) != 0) return false;
            var mgr = (IApplicationActivationManager)new ApplicationActivationManagerCom();
            try
            {
                int hr = mgr.ActivateForFile(aumid, array, "open", out _);
                if (hr != 0) Log.Write($"Activation for files failed (0x{hr:X8})");
                return hr == 0;
            }
            finally
            {
                Marshal.ReleaseComObject(mgr);
                Marshal.ReleaseComObject(array);
            }
        }
        finally
        {
            foreach (var p in pidls) Marshal.FreeCoTaskMem(p);
        }
    }

    /// <summary>Whether the app could open these items at all (for the drag feedback).</summary>
    public static bool CanOpen(AppEntry app, DropPayload payload)
    {
        if (app.Id == "exe:unknown") return false;
        if (!app.IsExe && app.FilePath is null) return payload.Paths.Count > 0; // Store app: files only
        var path = app.FilePath ?? App.Windows.WindowsOf(app).Select(w => w.ExePath).FirstOrDefault(p => p is not null);
        if (path is null) return false;
        return path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, nint bindCtx, out nint pidl, uint sfgaoIn, out uint sfgaoOut);

    [DllImport("shell32.dll")]
    private static extern int SHCreateShellItemArrayFromIDLists(uint count, nint[] pidls, [MarshalAs(UnmanagedType.Interface)] out object array);
}

[ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
internal class ApplicationActivationManagerCom { }

[ComImport, Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IApplicationActivationManager
{
    [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, [MarshalAs(UnmanagedType.LPWStr)] string? arguments, int options, out uint processId);
    [PreserveSig] int ActivateForFile([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, [MarshalAs(UnmanagedType.Interface)] object itemArray, [MarshalAs(UnmanagedType.LPWStr)] string verb, out uint processId);
    [PreserveSig] int ActivateForProtocol([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, [MarshalAs(UnmanagedType.Interface)] object itemArray, out uint processId);
}
