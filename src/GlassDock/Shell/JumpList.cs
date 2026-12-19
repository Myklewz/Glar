using System.Runtime.InteropServices;

namespace GlassDock;

/// <summary>
/// An app's recent files, read from Windows' own jump-list data through the
/// official IApplicationDocumentLists API (the list the taskbar shows when you
/// right-click Word, VS Code, Photoshop, Notepad and so on).
/// </summary>
internal static class JumpList
{
    private static readonly Dictionary<string, (long At, List<string> Files)> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Up to <paramref name="max"/> recent files of the app that still exist, newest first.</summary>
    public static List<string> Recent(AppEntry app, int max = 6)
    {
        if (app.Id == "exe:unknown" || app.IsFolder) return new List<string>();
        if (Cache.TryGetValue(app.Id, out var hit) && Environment.TickCount64 - hit.At < 8000) return hit.Files;

        var files = new List<string>();
        foreach (var id in CandidateIds(app))
        {
            files = Read(id, max);
            if (files.Count > 0) break;
        }
        Cache[app.Id] = (Environment.TickCount64, files);
        return files;
    }

    /// <summary>The ids the app's jump list may be filed under: a window's explicit id, the Start id, or the one Windows derives from the program path.</summary>
    private static IEnumerable<string> CandidateIds(AppEntry app)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var w in App.Windows.WindowsOf(app))
        {
            var id = ShellInterop.WindowAppId(w.Handle);
            if (id is not null && seen.Add(id)) yield return id;
        }
        if (!app.IsExe && seen.Add(app.Id)) yield return app.Id;
        var path = app.FilePath;
        if (path is not null)
        {
            var derived = DerivedId(path);
            if (derived is not null && seen.Add(derived)) yield return derived;
            if (seen.Add(path)) yield return path;
        }
    }

    /// <summary>Windows files a program without its own id under its path with the known folder replaced by its GUID.</summary>
    private static string? DerivedId(string exe)
    {
        (Environment.SpecialFolder Folder, string Guid)[] known =
        [
            (Environment.SpecialFolder.ProgramFilesX86, "{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}"),
            (Environment.SpecialFolder.ProgramFiles, "{6D809377-6AF0-444B-8957-A3773F02200E}"),
            (Environment.SpecialFolder.System, "{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}"),
            (Environment.SpecialFolder.Windows, "{F38BF404-1D43-42F2-9305-67DE0B28FC23}"),
            (Environment.SpecialFolder.LocalApplicationData, "{F1B32785-6FBA-4FCF-9D55-7B8E7F157091}"),
            (Environment.SpecialFolder.ApplicationData, "{3EB685DB-65F9-4CF6-A03A-E3EF65729F3D}"),
        ];
        foreach (var (folder, guid) in known)
        {
            string root = Environment.GetFolderPath(folder).TrimEnd('\\') + "\\";
            if (root.Length > 1 && exe.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return guid + "\\" + exe[root.Length..];
        }
        return null;
    }

    private static List<string> Read(string appId, int max)
    {
        var result = new List<string>();
        object? listObj = null;
        IApplicationDocumentLists? lists = null;
        try
        {
            lists = (IApplicationDocumentLists)new ApplicationDocumentListsCom();
            if (lists.SetAppID(appId) != 0) return result;
            var iid = typeof(IObjectArray).GUID;
            if (lists.GetList(0 /* ADLT_RECENT */, (uint)(max * 3), ref iid, out listObj) != 0 || listObj is null) return result;
            var array = (IObjectArray)listObj;
            array.GetCount(out uint n);
            var itemIid = ShellInterop.IID_IShellItem;
            for (uint i = 0; i < n && result.Count < max; i++)
            {
                if (array.GetAt(i, ref itemIid, out object? o) != 0 || o is null) continue; // tasks (links) aren't files
                try
                {
                    var path = ShellInterop.DisplayName((IShellItem)o, 0x80058000 /* SIGDN_FILESYSPATH */);
                    if (path is not null && (File.Exists(path) || Directory.Exists(path))) result.Add(path);
                }
                finally
                {
                    Marshal.ReleaseComObject(o);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Recent files for {appId}: {ex.Message}");
        }
        finally
        {
            if (listObj is not null) Marshal.ReleaseComObject(listObj);
            if (lists is not null) Marshal.ReleaseComObject(lists);
        }
        return result;
    }
}

[ComImport, Guid("86bec222-30f2-47e0-9f25-60d11cd75c28")]
internal class ApplicationDocumentListsCom { }

[ComImport, Guid("3c594f9f-9f30-47a1-979a-c9e83d3d0a06"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IApplicationDocumentLists
{
    [PreserveSig] int SetAppID([MarshalAs(UnmanagedType.LPWStr)] string appId);
    [PreserveSig] int GetList(int listType, uint itemsDesired, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object? list);
}

[ComImport, Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IObjectArray
{
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int GetAt(uint index, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object? item);
}
