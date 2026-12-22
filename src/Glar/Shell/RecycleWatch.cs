using System.Security.Principal;

namespace Glar;

/// <summary>Notices files arriving in the Recycle Bin, whoever put them there.</summary>
internal sealed class RecycleWatch : IDisposable
{
    private readonly List<FileSystemWatcher> _watchers = new();

    /// <param name="arrived">Called on a pool thread with the path inside the bin.</param>
    public RecycleWatch(Action<string> arrived)
    {
        using var me = WindowsIdentity.GetCurrent();
        string? sid = me.User?.Value;
        if (sid is null) return;
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                string bin = Path.Combine(d.Name, "$Recycle.Bin", sid);
                if (!Directory.Exists(bin)) continue;
                // Windows names what it moves there $R…, and notes where it came from in $I….
                var w = new FileSystemWatcher(bin, "$R*") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName };
                w.Created += (_, e) => arrived(e.FullPath);
                w.EnableRaisingEvents = true;
                _watchers.Add(w);
            }
            catch (Exception ex)
            {
                Log.Write($"Recycle Bin on {d.Name}: {ex.Message}");
            }
        }
    }

    public void Dispose() { foreach (var w in _watchers) w.Dispose(); }
}
