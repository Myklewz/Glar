using System.Runtime.InteropServices;

namespace Glar;

/// <summary>A window that was closed, with what it takes to open it again.</summary>
internal sealed class ClosedWindow
{
    public required AppEntry App;
    public string? Exe;
    public string[] Args = [];
    /// <summary>For Explorer: the folder it showed.</summary>
    public string? Folder;
    public Native.WINDOWPLACEMENT Placement;
    public Native.RECT Monitor;
    public float Scale = 1;
    public long At;
    // The way it broke, to play it back. Only kept for a while.
    public ShatterFlight? Flight;
    public EffectPicture? Picture;

    public void Forget() { Picture?.Dispose(); Picture = null; Flight = null; }

    /// <summary>
    /// Notes how the window's program was started: usually that names the file it has open.
    /// Asked before the window closes, off the UI thread.
    /// </summary>
    public void Remember(nint hwnd, uint pid)
    {
        Exe = Native.GetProcessPath(pid);
        if (Exe is not null && Exe.EndsWith(@"\explorer.exe", StringComparison.OrdinalIgnoreCase)) { Folder = ExplorerFolder(hwnd); return; }
        var all = CommandLine(pid);
        if (all.Length > 1) Args = all[1..];
    }

    public void Open()
    {
        try
        {
            Native.AllowSetForegroundWindow(-1);
            if (Folder is not null) { UserLaunch.Program(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), [Folder], null); return; }
            // Store apps start by their identity; so does everything that was started plainly.
            bool store = Exe is null || Exe.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) || Exe.Contains(@"\SystemApps\", StringComparison.OrdinalIgnoreCase);
            // Helper switches (--type=…) belong to a child process, not to what the user opened.
            var files = Args.Where(a => !a.StartsWith("--type", StringComparison.Ordinal)).ToArray();
            if (!store && files.Length > 0 && File.Exists(Exe)) UserLaunch.Program(Exe!, files, null);
            else App.Launch();
        }
        catch (Exception ex)
        {
            Log.Write($"Undo close of {App.Name}: {ex.Message}");
            App.Launch();
        }
    }

    [DllImport("kernel32.dll")] private static extern nint OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint h);
    [DllImport("ntdll.dll")] private static extern int NtQueryInformationProcess(nint h, int what, nint buffer, int size, out int needed);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern nint CommandLineToArgvW(string line, out int count);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint p);

    [StructLayout(LayoutKind.Sequential)]
    private struct UNICODE_STRING { public ushort Length, Max; public nint Buffer; }

    private static string[] CommandLine(uint pid)
    {
        nint h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == 0) return [];
        nint buf = 0;
        try
        {
            const int ProcessCommandLineInformation = 60;
            NtQueryInformationProcess(h, ProcessCommandLineInformation, 0, 0, out int size);
            if (size is <= 0 or > 1 << 20) return [];
            buf = Marshal.AllocHGlobal(size);
            if (NtQueryInformationProcess(h, ProcessCommandLineInformation, buf, size, out _) != 0) return [];
            var u = Marshal.PtrToStructure<UNICODE_STRING>(buf);
            string line = Marshal.PtrToStringUni(u.Buffer, u.Length / 2);
            if (line.Length == 0) return [];
            nint argv = CommandLineToArgvW(line, out int n);
            if (argv == 0) return [];
            try { return Enumerable.Range(0, n).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * nint.Size)) ?? "").ToArray(); }
            finally { LocalFree(argv); }
        }
        finally
        {
            if (buf != 0) Marshal.FreeHGlobal(buf);
            CloseHandle(h);
        }
    }

    private static string? ExplorerFolder(nint hwnd)
    {
        try
        {
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type is null) return null;
            dynamic shell = Activator.CreateInstance(type)!;
            foreach (dynamic w in shell.Windows())
            {
                if (w is null || (long)w.HWND != hwnd) continue;
                string path = w.Document.Folder.Self.Path;
                return path;
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Explorer's folder: {ex.Message}");
        }
        return null;
    }
}
