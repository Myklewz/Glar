using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Glar;

/// <summary>File helpers built on the shell: dragging files out, copying or moving them in, opening them.</summary>
internal static class ShellFiles
{
    private static readonly Guid BHID_DataObject = new("B8C0BD9F-ED24-455C-83E6-D5390C4FE8C4");
    private static readonly Guid IID_IDataObject = new("0000010e-0000-0000-C000-000000000046");

    /// <summary>
    /// Starts a real shell drag of a file (with its thumbnail), so it can be dropped
    /// into any app, on the desktop or into a folder. Blocks until the drop.
    /// </summary>
    public static uint DragOut(nint hwnd, string path)
    {
        object? data = null;
        var item = ShellInterop.CreateItem(path);
        try
        {
            var bhid = BHID_DataObject;
            var iid = IID_IDataObject;
            item.BindToHandler(0, ref bhid, ref iid, out data);
            var dragged = data;
            return App.WhileDragging(() =>
            {
                SHDoDragDrop(hwnd, dragged, 0, DropTarget.DROPEFFECT_COPY | DropTarget.DROPEFFECT_MOVE | DropTarget.DROPEFFECT_LINK, out uint effect);
                return effect;
            });
        }
        catch (Exception ex)
        {
            Log.Write($"Drag of {path} failed: {ex.Message}");
            return DropTarget.DROPEFFECT_NONE;
        }
        finally
        {
            if (data is not null) Marshal.ReleaseComObject(data);
            Marshal.ReleaseComObject(item);
        }
    }

    /// <summary>Opens a file or folder the way double-clicking it in Explorer would.</summary>
    public static void Open(string path)
    {
        try
        {
            Native.AllowSetForegroundWindow(-1);
            UserLaunch.Open(path);
        }
        catch (Exception ex)
        {
            Log.Write($"Could not open {path}: {ex.Message}");
        }
    }

    public static void ShowInFolder(string path)
    {
        try
        {
            Process.Start("explorer.exe", $"/select,\"{path}\"");
        }
        catch (Exception ex)
        {
            Log.Write($"Could not show {path}: {ex.Message}");
        }
    }

    /// <summary>
    /// Like Explorer: dropping onto a folder on the same drive moves, onto another drive
    /// copies; Ctrl forces a copy and Shift a move.
    /// </summary>
    public static bool ShouldMove(IReadOnlyList<string> paths, string folder, uint keys)
    {
        const uint MK_SHIFT = 4, MK_CONTROL = 8;
        if ((keys & MK_CONTROL) != 0) return false;
        if ((keys & MK_SHIFT) != 0) return true;
        string root = Path.GetPathRoot(folder) ?? "";
        return paths.All(p => string.Equals(Path.GetPathRoot(p), root, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Copies or moves files into a folder with Windows' own progress, conflict prompts and undo.</summary>
    public static void CopyOrMove(IReadOnlyList<string> paths, string folder, bool move)
    {
        var list = paths.Where(p => !string.Equals(Path.GetDirectoryName(p)?.TrimEnd('\\'), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) || !move).ToList();
        if (list.Count == 0 || AsUser(move ? "move" : "copy", folder, list)) return;
        var t = new Thread(() => CopyOrMoveNow(list, folder, move)) { IsBackground = true, Name = "File operation" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    /// <summary>
    /// An elevated Glar leaves work on files to a copy of itself with the user's ordinary rights:
    /// what is dropped on the dock gets no more power over the disk than it would in Explorer.
    /// False when that isn't needed.
    /// </summary>
    public static bool AsUser(string what, string folder, IReadOnlyList<string> paths)
    {
        if (!Elevation.IsSelfElevated || Environment.ProcessPath is not { } exe) return false;
        string list = Path.Combine(Path.GetTempPath(), $"glar-files-{Guid.NewGuid():N}.txt");
        try
        {
            File.WriteAllLines(list, paths.Prepend(folder)); // too long for a command line, maybe
            if (UserLaunch.Ordinary(exe, ["--files", what, list])) return true;
        }
        catch (Exception ex)
        {
            Log.Write($"File operation: {ex.Message}");
        }
        try { File.Delete(list); } catch { }
        return false;
    }

    /// <summary>Glar.exe --files: the other side of <see cref="AsUser"/>.</summary>
    public static int RunAsUser(string what, string list)
    {
        var lines = File.ReadAllLines(list);
        File.Delete(list);
        if (what == "recycle") SystemStatus.RecycleNow(lines[1..]);
        else CopyOrMoveNow(lines[1..], lines[0], what == "move");
        return 0;
    }

    private static void CopyOrMoveNow(IReadOnlyList<string> list, string folder, bool move)
    {
        try
        {
            var op = new SHFILEOPSTRUCT
            {
                wFunc = move ? FO_MOVE : FO_COPY,
                pFrom = string.Join("\0", list) + "\0",
                pTo = folder + "\0",
                fFlags = FOF_ALLOWUNDO,
            };
            int hr = SHFileOperationW(ref op);
            if (hr != 0 && op.fAnyOperationsAborted == 0) Log.Write($"File {(move ? "move" : "copy")} failed (0x{hr:X})");
        }
        catch (Exception ex)
        {
            Log.Write($"File operation failed: {ex.Message}");
        }
    }

    private const uint FO_MOVE = 1, FO_COPY = 2;
    private const ushort FOF_ALLOWUNDO = 0x40;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public nint hwnd;
        public uint wFunc;
        public string pFrom;
        public string pTo;
        public ushort fFlags;
        public int fAnyOperationsAborted;
        public nint hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHFileOperationW(ref SHFILEOPSTRUCT op);
    [DllImport("shell32.dll")] private static extern int SHDoDragDrop(nint hwnd, [MarshalAs(UnmanagedType.Interface)] object dataObject, nint dropSource, uint okEffects, out uint effect);
}

internal static class KnownFolders
{
    private static readonly Guid FOLDERID_Downloads = new("374DE290-123F-4565-9164-39C4925E467B");

    public static string? Downloads
    {
        get
        {
            try
            {
                var id = FOLDERID_Downloads;
                if (SHGetKnownFolderPath(ref id, 0, 0, out nint p) != 0) return null;
                try { return Marshal.PtrToStringUni(p); }
                finally { Marshal.FreeCoTaskMem(p); }
            }
            catch
            {
                return null;
            }
        }
    }

    [DllImport("shell32.dll")] private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, nint token, out nint path);
}
