using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Glar;

/// <summary>
/// Starts things with the user's ordinary rights. A program started by an elevated Glar
/// would be elevated too (a browser running as administrator, say), so then they are
/// started with the desktop's own token instead. When Glar isn't elevated, nothing changes.
/// </summary>
internal static class UserLaunch
{
    /// <summary>Opens a file, link or shell item the way double-clicking it would.</summary>
    public static void Open(string target)
    {
        if (Elevation.IsSelfElevated && Start(Explorer, new[] { target }, null)) return;
        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    }

    /// <summary>Starts a program with arguments.</summary>
    public static void Program(string exe, IReadOnlyList<string> args, string? folder)
    {
        if (Elevation.IsSelfElevated && Start(exe, args, folder)) return;
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (folder is not null) psi.WorkingDirectory = folder;
        Process.Start(psi);
    }

    private static string Explorer => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    /// <summary>Starts one of our own helpers without administrator rights. False if that can't be done.</summary>
    public static bool Ordinary(string exe, IReadOnlyList<string> args) => Start(exe, args, null, ordinary: true);

    private static bool Start(string exe, IReadOnlyList<string> args, string? folder, bool ordinary = false)
    {
        nint process = 0, token = 0, primary = 0;
        try
        {
            nint shell = GetShellWindow();
            if (shell == 0) return false;
            Native.GetWindowThreadProcessId(shell, out uint pid);
            process = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
            if (process == 0) return false;
            if (!OpenProcessToken(process, 0x0002 | 0x0008 /* DUPLICATE | QUERY */, out token)) return false;
            // ASSIGN_PRIMARY | DUPLICATE | QUERY | ADJUST_DEFAULT | ADJUST_SESSIONID
            if (!DuplicateTokenEx(token, 0x0001 | 0x0002 | 0x0008 | 0x0080 | 0x0100, 0, 2 /* impersonation */, 1 /* primary */, out primary)) return false;

            // Where account control is off the desktop itself is elevated: lower the copy then.
            if (ordinary && !Native.LowerToMedium(primary)) return false;

            var line = new StringBuilder();
            AppendArgument(line, exe);
            foreach (var a in args) AppendArgument(line.Append(' '), a);
            var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>() };
            folder ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!CreateProcessWithTokenW(primary, 0, exe, line, 0, 0, folder, ref si, out var pi))
            {
                Log.Write($"Could not start {Path.GetFileName(exe)} without administrator rights: error {Marshal.GetLastWin32Error()}");
                return false;
            }
            CloseHandle(pi.hProcess);
            CloseHandle(pi.hThread);
            return true;
        }
        finally
        {
            if (primary != 0) CloseHandle(primary);
            if (token != 0) CloseHandle(token);
            if (process != 0) CloseHandle(process);
        }
    }

    /// <summary>Quotes one argument by the rules Windows programs parse them with.</summary>
    private static void AppendArgument(StringBuilder sb, string arg)
    {
        sb.Append('"');
        int slashes = 0;
        foreach (char c in arg)
        {
            if (c == '\\') { slashes++; continue; }
            sb.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
            slashes = 0;
        }
        sb.Append('\\', slashes * 2).Append('"');
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public nint lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public nint lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION { public nint hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint h);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(nint process, uint access, out nint token);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(nint token, uint access, nint attributes, int level, int type, out nint copy);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessWithTokenW(nint token, uint logonFlags, string app, StringBuilder commandLine, uint flags,
        nint environment, string? folder, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
}
