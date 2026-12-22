using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Glar;

/// <summary>
/// Ends an app for good. The window often belongs to a helper that the app's main program
/// starts again at once (Steam's window comes from steamwebhelper.exe, kept alive by
/// steam.exe), so the main program goes first, then its helpers. Other apps it started, such
/// as a game, are left alone.
/// </summary>
internal static class AppProcesses
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32
    {
        public int dwSize;
        public uint cntUsage, th32ProcessID;
        public nint th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [DllImport("kernel32.dll")] private static extern nint CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(nint snapshot, ref PROCESSENTRY32 e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(nint snapshot, ref PROCESSENTRY32 e);

    /// <summary>Every running process and its parent.</summary>
    private static Dictionary<uint, uint> Parents()
    {
        var all = new Dictionary<uint, uint>();
        nint s = CreateToolhelp32Snapshot(2 /* processes */, 0);
        if (s == -1) return all;
        try
        {
            var e = new PROCESSENTRY32 { dwSize = Marshal.SizeOf<PROCESSENTRY32>() };
            for (bool more = Process32FirstW(s, ref e); more; more = Process32NextW(s, ref e)) all[e.th32ProcessID] = e.th32ParentProcessID;
        }
        finally { Native.CloseHandle(s); }
        return all;
    }

    private static DateTime Started(uint pid)
    {
        try { using var p = Process.GetProcessById((int)pid); return p.StartTime; }
        catch { return DateTime.MaxValue; }
    }

    /// <summary>
    /// Ends the app whose windows (or tray icon) belong to these processes. Runs in the
    /// background; <paramref name="denied"/> is called if Windows doesn't allow it.
    /// </summary>
    public static void End(AppEntry app, IEnumerable<uint> pids, Action? denied = null)
    {
        var own = pids.Where(p => p > 4 && p != (uint)Environment.ProcessId).ToHashSet();
        var others = App.Windows.Windows.Where(w => !Same(w.App, app)).Select(w => w.ProcessId).ToHashSet();
        others.ExceptWith(own);
        Task.Run(async () =>
        {
            try
            {
                var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var since = DateTime.Now;
                foreach (uint pid in Family(app, own, others))
                {
                    if (Native.GetProcessPath(pid) is { } path && !Shared(path)) paths.Add(path);
                    if (!Kill(pid)) denied?.Invoke();
                }
                // Something else may have started it again: end that as well.
                for (int round = 0; round < 3 && paths.Count > 0; round++)
                {
                    await Task.Delay(500);
                    foreach (uint pid in Parents().Keys)
                        if (Native.GetProcessPath(pid) is { } path && paths.Contains(path) && !others.Contains(pid) && Started(pid) is var t && t > since && t != DateTime.MaxValue)
                            Kill(pid);
                }
            }
            catch (Exception ex) { Log.Write($"Force quit: {ex.Message}"); }
        });
    }

    private static bool Kill(uint pid)
    {
        try
        {
            using var p = Process.GetProcessById((int)pid);
            string name = p.ProcessName;
            p.Kill();
            Log.Write($"Ended {name}");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 5)
        {
            // Also what Windows says about a process that is already on its way out.
            using var p = Try(pid);
            if (p is null || p.WaitForExit(300)) return true;
            Log.Write($"Force quit: {ex.Message}");
            return false;
        }
        catch (ArgumentException) { } // gone already, with its parent
        catch (Exception ex) { Log.Write($"Force quit: {ex.Message}"); }
        return true;
    }

    private static Process? Try(uint pid)
    {
        try { return Process.GetProcessById((int)pid); } catch { return null; }
    }

    /// <summary>The app's processes, main program first.</summary>
    private static List<uint> Family(AppEntry app, HashSet<uint> own, HashSet<uint> others)
    {
        var parents = Parents();
        var top = new List<uint>();
        foreach (uint pid in own)
        {
            uint child = pid;
            for (int depth = 0; depth < 8 && parents.TryGetValue(child, out uint parent); depth++)
            {
                if (parent <= 4 || own.Contains(parent) || others.Contains(parent) || parent == (uint)Environment.ProcessId) break;
                if (Native.GetProcessPath(parent) is not { } path || Native.GetProcessPath(child) is not { } childPath) break;
                if (!Belongs(app, path, childPath) || Started(parent) > Started(child)) break; // a later start: the number was reused
                top.Insert(0, parent);
                child = parent;
            }
        }
        // A helper whose main program isn't its parent any more.
        if (app.TargetPath is { } main && !Shared(main) && own.All(p => !main.Equals(Native.GetProcessPath(p), StringComparison.OrdinalIgnoreCase)))
            top.AddRange(parents.Keys.Where(p => !others.Contains(p) && main.Equals(Native.GetProcessPath(p), StringComparison.OrdinalIgnoreCase)));

        var all = top.Concat(own).Distinct().ToList();
        var seen = all.ToHashSet();
        for (int i = 0; i < all.Count; i++)
        {
            if (Native.GetProcessPath(all[i]) is not { } path) continue;
            foreach (var (child, parent) in parents)
            {
                if (parent != all[i] || others.Contains(child) || child == (uint)Environment.ProcessId || seen.Contains(child)) continue;
                if (Native.GetProcessPath(child) is not { } childPath || Started(child) < Started(parent)) continue;
                if ((childPath.Equals(path, StringComparison.OrdinalIgnoreCase) && !Shared(path)) || Belongs(app, childPath, null) || Helper(childPath, path))
                {
                    seen.Add(child);
                    all.Add(child);
                }
            }
        }
        return all;
    }

    private static bool Same(AppEntry a, AppEntry b) => a.Id.Equals(b.Id, StringComparison.OrdinalIgnoreCase);

    private static bool Shared(string path) => Path.GetDirectoryName(path) is not { } dir || AppCatalog.IsSharedFolder(dir.ToLowerInvariant());

    /// <summary>Is this program part of the app? Windows' own programs never count.</summary>
    private static bool Belongs(AppEntry app, string path, string? child) =>
        !Shared(path) && (Same(App.Catalog.ForWindow(null, path.ToLowerInvariant()), app) || (child is not null && Helper(child, path)));

    /// <summary>steam\bin\steamwebhelper.exe is a helper of steam\steam.exe: same folder, same first name.</summary>
    private static bool Helper(string helper, string main)
    {
        if (Shared(main) || Path.GetDirectoryName(main) is not { } dir) return false;
        string stem = Path.GetFileNameWithoutExtension(main);
        return stem.Length >= 3 && helper.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase)
            && Path.GetFileName(helper).StartsWith(stem, StringComparison.OrdinalIgnoreCase);
    }
}
