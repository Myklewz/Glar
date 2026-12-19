namespace GlassDock;

/// <summary>
/// Files the launcher can find without waiting: your recent files (what Windows
/// lists under Recent), plus what's directly in Desktop, Documents, Downloads,
/// Pictures, Music and Videos. Built on a background thread and refreshed when
/// the launcher opens, at most once every 30 seconds.
/// </summary>
internal static class FileIndex
{
    internal sealed record Entry(string Name, string Folded, string Path, bool Recent);

    private static volatile List<Entry> _items = new();
    private static long _builtAt;
    private static int _building;

    public static IReadOnlyList<Entry> Items => _items;

    /// <summary>True once when a rebuild finished, so the launcher can refresh its results.</summary>
    public static volatile bool Changed;

    public static void Refresh()
    {
        if (Environment.TickCount64 - _builtAt < 30000 && _builtAt != 0) return;
        if (Interlocked.Exchange(ref _building, 1) == 1) return;
        _builtAt = Environment.TickCount64;
        var t = new Thread(Build) { IsBackground = true, Name = "File index", Priority = ThreadPriority.BelowNormal };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    private static void Build()
    {
        try
        {
            var list = new List<Entry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Recent files, newest first, resolved from their shortcuts.
            string recent = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
            if (Directory.Exists(recent))
            {
                foreach (var lnk in new DirectoryInfo(recent).EnumerateFiles("*.lnk").OrderByDescending(f => f.LastWriteTimeUtc).Take(150))
                {
                    try
                    {
                        var item = ShellInterop.CreateItem(lnk.FullName);
                        string? target;
                        try { target = ShellInterop.GetString(item, ShellInterop.PKEY_Link_TargetParsingPath); }
                        finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(item); }
                        if (target is null || !(File.Exists(target) || Directory.Exists(target)) || !seen.Add(target)) continue;
                        Add(list, target, true);
                    }
                    catch
                    {
                        // A broken shortcut: skip it.
                    }
                }
            }

            string[] folders =
            [
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                KnownFolders.Downloads ?? "",
                Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
                Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            ];
            foreach (var folder in folders.Where(f => f.Length > 0 && Directory.Exists(f)))
            {
                try
                {
                    foreach (var f in new DirectoryInfo(folder).EnumerateFileSystemInfos().Take(800))
                    {
                        if ((f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                        if (f.Extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase) || f.Extension.Equals(".ini", StringComparison.OrdinalIgnoreCase)) continue;
                        if (!seen.Add(f.FullName)) continue;
                        Add(list, f.FullName, false);
                    }
                }
                catch (Exception ex)
                {
                    Log.Write($"File index: {folder}: {ex.Message}");
                }
            }
            _items = list;
            Changed = true;
        }
        catch (Exception ex)
        {
            Log.Write($"File index failed: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _building, 0);
        }
    }

    private static void Add(List<Entry> list, string path, bool recent)
    {
        string name = Path.GetFileName(path.TrimEnd('\\'));
        if (name.Length == 0) return;
        list.Add(new Entry(name, Ui.Fold(name), path, recent));
    }
}
