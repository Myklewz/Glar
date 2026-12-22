using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Glar;

/// <summary>
/// Windows 11 remembers every program that has ever put an icon in the tray. Together with
/// what is running now, that tells which apps should have an icon but haven't sent us one.
/// (Windows 10 has no such list: then this simply finds nothing.)
/// </summary>
internal static class TrayRegistry
{
    private const string Key = @"Control Panel\NotifyIconSettings";

    public sealed record RunningApp(string Exe, List<uint> Pids);

    /// <summary>The running programs that are known to use the tray. Windows' own are left out.</summary>
    public static List<RunningApp> Running()
    {
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var root = Registry.CurrentUser.OpenSubKey(Key))
        {
            if (root is null) return new();
            foreach (var name in root.GetSubKeyNames())
            {
                using var k = root.OpenSubKey(name);
                if (k?.GetValue("ExecutablePath") is string path && Resolve(path) is { } exe) known.Add(exe);
            }
        }
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";
        known.RemoveWhere(e => e.StartsWith(windows, StringComparison.OrdinalIgnoreCase));
        var names = known.Select(Path.GetFileNameWithoutExtension).ToHashSet(StringComparer.OrdinalIgnoreCase);

        using var self = Process.GetCurrentProcess();
        int session = self.SessionId;
        var found = new Dictionary<string, List<uint>>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.Id == Environment.ProcessId || !names.Contains(p.ProcessName) || p.SessionId != session) continue;
                    if (Native.GetProcessPath((uint)p.Id) is not { } exe || !known.Contains(exe)) continue;
                    if (!found.TryGetValue(exe, out var pids)) found[exe] = pids = new();
                    pids.Add((uint)p.Id);
                }
                catch
                {
                    // it ended while we looked
                }
            }
        }
        return found.Select(f => new RunningApp(f.Key, f.Value)).ToList();
    }

    /// <summary>Paths are kept as "{known folder}\App\App.exe": turns that into a real one.</summary>
    private static string? Resolve(string path)
    {
        if (!path.StartsWith('{')) return path;
        int end = path.IndexOf('}');
        if (end < 0 || !Guid.TryParse(path[..(end + 1)], out var id)) return null;
        nint p = 0;
        try
        {
            return Native.SHGetKnownFolderPath(ref id, 0, 0, out p) == 0 ? Marshal.PtrToStringUni(p) + path[(end + 1)..] : null;
        }
        finally
        {
            if (p != 0) Marshal.FreeCoTaskMem(p);
        }
    }
}
