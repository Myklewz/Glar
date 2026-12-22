using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Glar;

/// <summary>An installed app, as listed in Start's "All apps" (desktop and Store apps alike).</summary>
internal sealed class AppEntry
{
    /// <summary>The app's id in shell:AppsFolder (an AppUserModelID or a path-like name), or "exe:" + path.</summary>
    public required string Id { get; init; }
    public required string Name { get; init; }
    /// <summary>For desktop apps, the program the shortcut starts (lower-case); null for Store apps.</summary>
    public string? TargetPath { get; init; }

    public bool IsExe => Id.StartsWith("exe:", StringComparison.Ordinal);
    /// <summary>A pinned folder, shown as a stack.</summary>
    public bool IsFolder => IsExe && Directory.Exists(Id[4..]);
    public string IconSource => IsExe ? Id[4..] : @"shell:AppsFolder\" + Id;

    public void Launch(bool admin = false)
    {
        try
        {
            Native.AllowSetForegroundWindow(-1);
            if (IsExe && admin)
            {
                Process.Start(new ProcessStartInfo(Id[4..]) { UseShellExecute = true, Verb = "runas" });
            }
            else if (IsExe)
            {
                UserLaunch.Open(Id[4..]);
            }
            else if (admin && TargetPath is not null && File.Exists(TargetPath))
            {
                Process.Start(new ProcessStartInfo(TargetPath) { UseShellExecute = true, Verb = "runas" });
            }
            else
            {
                UserLaunch.Open(@"shell:AppsFolder\" + Id);
            }
        }
        catch (Exception ex)
        {
            // The UAC prompt being cancelled also lands here.
            Log.Write($"Could not start {Name}: {ex.Message}");
        }
    }

    public string? FilePath => IsExe ? Id[4..] : TargetPath;

    public void OpenFileLocation()
    {
        var path = FilePath;
        if (path is null || !File.Exists(path)) return;
        Process.Start("explorer.exe", $"/select,\"{path}\"");
    }
}

/// <summary>
/// Lists every installed app the way Start does, by enumerating the shell's
/// AppsFolder. That covers both desktop programs and Store apps, with their
/// real names and icons. The work runs on a background STA thread.
/// </summary>
internal sealed class AppCatalog
{
    private volatile IReadOnlyList<AppEntry> _apps = Array.Empty<AppEntry>();
    private Dictionary<string, AppEntry> _byId = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, AppEntry> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, AppEntry> _adHoc = new(StringComparer.OrdinalIgnoreCase);
    public volatile bool Loaded;
    public int Version { get; private set; }

    public IReadOnlyList<AppEntry> Apps => _apps;

    public void LoadAsync(Action onLoaded)
    {
        var t = new Thread(() =>
        {
            try
            {
                Load();
            }
            catch (Exception ex)
            {
                Log.Write($"App list failed: {ex}");
            }
            Loaded = true;
            onLoaded();
        }) { IsBackground = true, Name = "App catalog" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
    }

    private void Load()
    {
        var sw = Stopwatch.StartNew();
        var list = new List<AppEntry>();
        var folder = ShellInterop.CreateItem("shell:AppsFolder");
        var bhid = ShellInterop.BHID_EnumItems;
        var iid = ShellInterop.IID_IEnumShellItems;
        folder.BindToHandler(0, ref bhid, ref iid, out object enumObj);
        var items = (IEnumShellItems)enumObj;
        while (items.Next(1, out IShellItem item, out uint fetched) == 0 && fetched == 1)
        {
            try
            {
                string? name = ShellInterop.DisplayName(item, ShellInterop.SIGDN_NORMALDISPLAY);
                string? id = ShellInterop.DisplayName(item, ShellInterop.SIGDN_PARENTRELATIVEPARSING);
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(id)) continue;
                string? target = ShellInterop.GetString(item, ShellInterop.PKEY_Link_TargetParsingPath) ?? ResolveKnownFolderPath(id);
                if (target is not null && !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) target = null;
                list.Add(new AppEntry { Id = id, Name = name, TargetPath = target?.ToLowerInvariant() });
            }
            finally
            {
                Marshal.ReleaseComObject(item);
            }
        }
        Marshal.ReleaseComObject(items);
        Marshal.ReleaseComObject(folder);

        var cmp = StringComparer.Create(L.Culture, true);
        list.Sort((a, b) => cmp.Compare(a.Name, b.Name));
        var byId = new Dictionary<string, AppEntry>(StringComparer.OrdinalIgnoreCase);
        var byPath = new Dictionary<string, AppEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in list)
        {
            byId.TryAdd(a.Id, a);
            if (a.TargetPath is not null) byPath.TryAdd(a.TargetPath, a);
        }
        _byId = byId;
        _byPath = byPath;
        _apps = list;
        Log.Write($"Found {list.Count} apps in {sw.ElapsedMilliseconds} ms");
    }

    public void MarkChanged() => Version++;

    /// <summary>Desktop apps without an explicit id look like "{KnownFolderGuid}\sub\app.exe".</summary>
    private static string? ResolveKnownFolderPath(string id)
    {
        if (id.Length < 40 || id[0] != '{') return null;
        int close = id.IndexOf('}');
        if (close < 0 || !Guid.TryParse(id[..(close + 1)], out var guid)) return null;
        if (Native.SHGetKnownFolderPath(ref guid, 0, 0, out nint p) != 0) return null;
        try
        {
            string root = Marshal.PtrToStringUni(p) ?? "";
            return Path.Combine(root, id[(close + 1)..].TrimStart('\\'));
        }
        finally
        {
            Marshal.FreeCoTaskMem(p);
        }
    }

    public AppEntry? FindById(string id)
    {
        if (id.StartsWith("exe:", StringComparison.Ordinal)) return ForExe(id[4..]);
        return _byId.TryGetValue(id, out var a) ? a : null;
    }

    /// <summary>Finds the app a window belongs to, by its AppUserModelID or its program path.</summary>
    public AppEntry ForWindow(string? appId, string? exePath)
    {
        // File Explorer first: Windows lists it under more than one id, and its windows
        // must land on whichever of them is pinned.
        if (exePath is not null && Loaded && IsExplorerExe(exePath) && SystemApp(exePath.ToLowerInvariant()) is { } ex) return ex;
        if (appId is not null && _byId.TryGetValue(appId, out var a)) return a;
        if (exePath is not null && _byPath.TryGetValue(exePath, out a)) return a;
        if (exePath is not null && Loaded)
        {
            var key = exePath.ToLowerInvariant();
            var apps = _apps;
            if (!ReferenceEquals(_matchedFor, apps))
            {
                _matched.Clear();
                _matchedFor = apps;
            }
            if (!_matched.TryGetValue(key, out var found))
            {
                found = SystemApp(key) ?? ByInstallFolder(key, apps);
                _matched[key] = found;
            }
            if (found is not null) return found;
        }
        if (exePath is not null) return ForExe(exePath);
        return _adHoc.GetOrAdd("unknown", _ => new AppEntry { Id = "exe:unknown", Name = "?" });
    }

    private readonly ConcurrentDictionary<string, AppEntry?> _matched = new();
    private object? _matchedFor;

    /// <summary>Windows programs that Start lists under a shell name rather than their path.</summary>
    private AppEntry? SystemApp(string exe)
    {
        if (!IsExplorerExe(exe)) return null;
        // The pinned one, if File Explorer is pinned under any of its ids.
        foreach (var id in App.Settings.Pinned)
        {
            var p = FindById(id);
            if (p is not null && IsExplorer(p)) return p;
        }
        if (_byId.TryGetValue("Microsoft.Windows.Explorer", out var e)) return e;
        return _apps.FirstOrDefault(IsExplorer);
    }

    private static bool IsExplorerExe(string path) =>
        path.Equals(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), StringComparison.OrdinalIgnoreCase);

    private static readonly string[] ExplorerNames = ["File Explorer", "Explorateur de fichiers", "Explorador de archivos", "Explorador de Arquivos", "Datei-Explorer", "Explorer"];

    /// <summary>Any of the entries Windows uses for File Explorer.</summary>
    private static bool IsExplorer(AppEntry a) =>
        a.Id.Equals("Microsoft.Windows.Explorer", StringComparison.OrdinalIgnoreCase)
        || (a.TargetPath is not null && IsExplorerExe(a.TargetPath))
        || (a.IsExe && IsExplorerExe(a.Id[4..]))
        || ExplorerNames.Any(n => a.Name.Equals(n, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A program inside an app's install folder belongs to that app, if the names agree.
    /// Apps that update themselves start through a launcher (Discord's shortcut runs
    /// Discord\Update.exe, the window comes from Discord\app-1.0.x\Discord.exe).
    /// </summary>
    private static AppEntry? ByInstallFolder(string exe, IReadOnlyList<AppEntry> apps)
    {
        string? dir = Path.GetDirectoryName(exe);
        if (dir is null) return null;
        string stem = Path.GetFileNameWithoutExtension(exe);
        string file = Path.GetFileName(exe);
        AppEntry? best = null;
        int bestLen = 0;
        foreach (var a in apps)
        {
            if (a.TargetPath is null) continue;
            string? tdir = Path.GetDirectoryName(a.TargetPath);
            if (tdir is null || tdir.Length <= bestLen || IsSharedFolder(tdir)) continue;
            if (!(dir == tdir || dir.StartsWith(tdir + "\\", StringComparison.Ordinal))) continue;
            bool sameFile = Path.GetFileName(a.TargetPath) == file;
            string name = a.Name.ToLowerInvariant();
            string firstWord = name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? name;
            bool namesAgree = stem.Length >= 3 && (name.Contains(stem) || (firstWord.Length >= 3 && stem.Contains(firstWord)));
            if (!sameFile && !namesAgree) continue;
            best = a;
            bestLen = tdir.Length;
        }
        return best;
    }

    /// <summary>Folders that hold many programs, which say nothing about which app a program is.</summary>
    internal static bool IsSharedFolder(string dir)
    {
        static string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f).ToLowerInvariant().TrimEnd('\\');
        string d = dir.TrimEnd('\\');
        if (d.Length <= 3) return true; // a drive root
        string local = F(Environment.SpecialFolder.LocalApplicationData);
        string[] shared =
        [
            F(Environment.SpecialFolder.Windows), F(Environment.SpecialFolder.System), F(Environment.SpecialFolder.SystemX86),
            F(Environment.SpecialFolder.ProgramFiles), F(Environment.SpecialFolder.ProgramFilesX86),
            F(Environment.SpecialFolder.ApplicationData), local, Path.Combine(local, "programs"),
            Path.Combine(local, "microsoft", "windowsapps"),
        ];
        return shared.Contains(d);
    }

    /// <summary>An app entry for a program that isn't in the Start list.</summary>
    public AppEntry ForExe(string path)
    {
        string key = path.ToLowerInvariant();
        if (_byPath.TryGetValue(key, out var a)) return a;
        return _adHoc.GetOrAdd(key, k =>
        {
            string name = Directory.Exists(path) ? Path.GetFileName(path.TrimEnd('\\', '/')) : Path.GetFileNameWithoutExtension(path);
            if (string.IsNullOrEmpty(name)) name = path;
            if (File.Exists(path) && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) try
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                if (!string.IsNullOrWhiteSpace(info.FileDescription)) name = info.FileDescription!;
                else if (!string.IsNullOrWhiteSpace(info.ProductName)) name = info.ProductName!;
            }
            catch
            {
                // Some processes deny access; keep the file name.
            }
            return new AppEntry { Id = "exe:" + path, Name = name, TargetPath = k };
        });
    }

    /// <summary>Apps to pin on first start: a browser, Discord, Spotify and File Explorer, if installed.</summary>
    public List<string> DefaultPins()
    {
        var pins = new List<string>();
        string[][] wanted =
        [
            ["Brave", "Google Chrome", "Microsoft Edge", "Firefox", "Opera GX Browser", "Opera Browser"],
            ["Discord"],
            ["Spotify"],
            ["File Explorer", "Explorateur de fichiers", "Explorador de archivos", "Explorador de Arquivos", "Explorer", "Datei-Explorer"],
        ];
        foreach (var group in wanted)
        {
            foreach (var name in group)
            {
                var app = _apps.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                          ?? _apps.FirstOrDefault(a => a.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase));
                if (app is not null)
                {
                    pins.Add(app.Id);
                    break;
                }
            }
        }
        var explorer = _byId.TryGetValue("Microsoft.Windows.Explorer", out var e) ? e : null;
        if (explorer is not null && !pins.Contains(explorer.Id)) pins.Add(explorer.Id);
        return pins;
    }
}
