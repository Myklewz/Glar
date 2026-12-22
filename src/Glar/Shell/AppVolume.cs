using System.Runtime.InteropServices;

namespace Glar;

/// <summary>
/// The volume of one app, the way Windows' own volume mixer sees it: every program that
/// plays sound has an audio session on the output device.
///
/// The process that plays is often not the one with the window (browsers play from a helper
/// process, launchers start others), so an app's sessions are found through its program file,
/// its folder, its Store package and its child processes. Called on the UI thread.
/// </summary>
internal static class AppVolume
{
    /// <summary>Raises or lowers everything this app plays. Returns the new level (0..1), or null if it plays nothing.</summary>
    public static float? Change(AppEntry app, IReadOnlyList<TrackedWindow> windows, float delta)
    {
        var found = new List<ISimpleAudioVolume>();
        try
        {
            FindSessions(FamilyOf(app, windows), found);
            if (found.Count == 0) return null;
            float level = 0;
            foreach (var v in found)
                if (v.GetMasterVolume(out float l) >= 0) level = MathF.Max(level, l);
            level = Math.Clamp(level + delta, 0, 1);
            var ctx = Guid.Empty;
            foreach (var v in found)
            {
                v.SetMasterVolume(level, ref ctx);
                if (delta > 0 && v.GetMute(out bool muted) >= 0 && muted) v.SetMute(false, ref ctx);
            }
            return level;
        }
        catch (Exception ex)
        {
            Log.Write($"Volume of {app.Name}: {ex.Message}");
            return null;
        }
        finally
        {
            foreach (var v in found) Marshal.ReleaseComObject(v);
        }
    }

    private static void FindSessions(Family family, List<ISimpleAudioVolume> found)
    {
        var devices = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        IMMDevice? device = null;
        IAudioSessionManager2? manager = null;
        IAudioSessionEnumerator? sessions = null;
        try
        {
            if (devices.GetDefaultAudioEndpoint(0 /* render */, 1 /* multimedia */, out device) < 0 || device is null) return;
            var iid = typeof(IAudioSessionManager2).GUID;
            device.Activate(ref iid, 23 /* CLSCTX_ALL */, 0, out object o);
            manager = (IAudioSessionManager2)o;
            if (manager.GetSessionEnumerator(out sessions) < 0 || sessions is null) return;
            if (sessions.GetCount(out int n) < 0) return;
            for (int i = 0; i < n; i++)
            {
                if (sessions.GetSession(i, out object session) < 0 || session is null) continue;
                bool keep = false;
                try
                {
                    // Process 0 is Windows' own system sounds.
                    if (session is IAudioSessionControl2 control && control.GetState(out int state) >= 0 && state != 2 /* expired */
                        && control.GetProcessId(out uint pid) >= 0 && pid != 0 && family.Owns(pid)
                        && session is ISimpleAudioVolume volume)
                    {
                        found.Add(volume);
                        keep = true;
                    }
                }
                finally
                {
                    if (!keep) Marshal.ReleaseComObject(session);
                }
            }
        }
        finally
        {
            if (sessions is not null) Marshal.ReleaseComObject(sessions);
            if (manager is not null) Marshal.ReleaseComObject(manager);
            if (device is not null) Marshal.ReleaseComObject(device);
            Marshal.ReleaseComObject(devices);
        }
    }

    // ------------------------------------------------------------------ which processes are the app

    private static Family? _family;

    /// <summary>The app's processes, remembered for a moment so a turn of the wheel looks them up once.</summary>
    private static Family FamilyOf(AppEntry app, IReadOnlyList<TrackedWindow> windows)
    {
        if (_family is { } f && f.AppId == app.Id && Environment.TickCount64 < f.Until) return f;
        return _family = new Family(app, windows);
    }

    private sealed class Family
    {
        public string AppId { get; }
        public long Until { get; } = Environment.TickCount64 + 2000;

        private readonly HashSet<uint> _own = new(), _parents = new(), _others = new();
        private readonly HashSet<string> _exes = new(StringComparer.OrdinalIgnoreCase), _folders = new(StringComparer.OrdinalIgnoreCase);
        private readonly string? _package;
        private readonly Dictionary<uint, bool> _known = new();
        private Dictionary<uint, uint>? _parentOf;

        private static readonly string WindowsFolder = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";

        public Family(AppEntry app, IReadOnlyList<TrackedWindow> windows)
        {
            AppId = app.Id;
            // Store apps: "Package.Name_publisher!App".
            int bang = app.Id.IndexOf('!');
            if (!app.IsExe && bang > 0) _package = app.Id[..bang];

            if (app.FilePath is { } file && file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) AddExe(file);
            foreach (var w in windows)
            {
                if (Native.GetClassName(w.Handle) == "ApplicationFrameWindow")
                {
                    // Windows draws the frame of Store apps from one shared process; the app itself is inside.
                    nint core = Native.FindWindowExW(w.Handle, 0, "Windows.UI.Core.CoreWindow", null);
                    if (core == 0) continue;
                    Native.GetWindowThreadProcessId(core, out uint inner);
                    _own.Add(inner);
                    _parents.Add(inner);
                    continue;
                }
                _own.Add(w.ProcessId);
                if (w.ExePath is null) continue;
                AddExe(w.ExePath);
                // Explorer started nearly everything on the desktop, which doesn't make it Explorer's.
                if (!InWindows(w.ExePath)) _parents.Add(w.ProcessId);
            }
            foreach (var w in App.Windows.Windows)
                if (!_own.Contains(w.ProcessId)) _others.Add(w.ProcessId);
        }

        private void AddExe(string exe)
        {
            _exes.Add(exe);
            if (!InWindows(exe) && Path.GetDirectoryName(exe) is { Length: > 3 } dir) _folders.Add(dir);
        }

        private static bool InWindows(string path) => path.StartsWith(WindowsFolder, StringComparison.OrdinalIgnoreCase);

        public bool Owns(uint pid)
        {
            if (!_known.TryGetValue(pid, out bool owns)) _known[pid] = owns = Check(pid);
            return owns;
        }

        private bool Check(uint pid)
        {
            if (_own.Contains(pid)) return true;
            string? exe = Native.GetProcessPath(pid);
            if (exe is not null && _exes.Contains(exe)) return true;
            // A game started from a launcher has a window, and a place on the dock, of its own.
            if (_others.Contains(pid)) return false;
            if (exe is not null)
            {
                if (_package is not null && InPackage(exe, _package)) return true;
                if (Path.GetDirectoryName(exe) is { } dir && _folders.Contains(dir)) return true;
            }
            _parentOf ??= Parents();
            uint p = pid;
            for (int i = 0; i < 16 && _parentOf.TryGetValue(p, out uint parent) && parent != 0 && parent != p; i++)
            {
                if (_parents.Contains(parent)) return true;
                if (_others.Contains(parent)) return false;
                p = parent;
            }
            return false;
        }

        /// <summary>Is the program inside this package's folder ("Name_1.2.3.0_x64__publisher")?</summary>
        private static bool InPackage(string exe, string package)
        {
            int cut = package.LastIndexOf('_');
            if (cut <= 0) return false;
            string name = package[..(cut + 1)], publisher = "__" + package[(cut + 1)..];
            foreach (var part in exe.Split('\\'))
                if (part.StartsWith(name, StringComparison.OrdinalIgnoreCase) && part.EndsWith(publisher, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }

    // ------------------------------------------------------------------ process tree

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct PROCESSENTRY32W
    {
        public uint dwSize, cntUsage, th32ProcessID;
        public nuint th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        public fixed ushort szExeFile[260]; // UTF-16, not read here
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", ExactSpelling = true)] private static extern bool Process32FirstW(nint snapshot, ref PROCESSENTRY32W entry);
    [DllImport("kernel32.dll", ExactSpelling = true)] private static extern bool Process32NextW(nint snapshot, ref PROCESSENTRY32W entry);
    private const uint TH32CS_SNAPPROCESS = 0x2;

    /// <summary>Every process and the one that started it.</summary>
    private static unsafe Dictionary<uint, uint> Parents()
    {
        var map = new Dictionary<uint, uint>();
        nint snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snapshot is 0 or -1) return map;
        try
        {
            var e = new PROCESSENTRY32W { dwSize = (uint)sizeof(PROCESSENTRY32W) };
            for (bool ok = Process32FirstW(snapshot, ref e); ok; ok = Process32NextW(snapshot, ref e))
                map[e.th32ProcessID] = e.th32ParentProcessID;
        }
        finally
        {
            Native.CloseHandle(snapshot);
        }
        return map;
    }
}

// ---------------------------------------------------------------- audio sessions (Core Audio COM)

[ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionManager2
{
    // IAudioSessionManager
    [PreserveSig] int GetAudioSessionControl(nint sessionId, uint streamFlags, out nint control);
    [PreserveSig] int GetSimpleAudioVolume(nint sessionId, uint streamFlags, out nint volume);
    // IAudioSessionManager2 (the notification methods after this one aren't used)
    [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
}

[ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionEnumerator
{
    [PreserveSig] int GetCount(out int count);
    [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
}

[ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionControl2
{
    // IAudioSessionControl
    [PreserveSig] int GetState(out int state);
    [PreserveSig] int GetDisplayName(out nint name);
    [PreserveSig] int SetDisplayName(nint name, nint context);
    [PreserveSig] int GetIconPath(out nint path);
    [PreserveSig] int SetIconPath(nint path, nint context);
    [PreserveSig] int GetGroupingParam(out Guid group);
    [PreserveSig] int SetGroupingParam(nint group, nint context);
    [PreserveSig] int RegisterAudioSessionNotification(nint events);
    [PreserveSig] int UnregisterAudioSessionNotification(nint events);
    // IAudioSessionControl2
    [PreserveSig] int GetSessionIdentifier(out nint id);
    [PreserveSig] int GetSessionInstanceIdentifier(out nint id);
    [PreserveSig] int GetProcessId(out uint pid);
    [PreserveSig] int IsSystemSoundsSession();
    [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
}

[ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISimpleAudioVolume
{
    [PreserveSig] int SetMasterVolume(float level, ref Guid context);
    [PreserveSig] int GetMasterVolume(out float level);
    [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
    [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
}
