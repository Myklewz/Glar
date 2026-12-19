using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GlassDock;

/// <summary>
/// Finds out why Glass Dock stopped when it didn't quit on its own.
///
/// The dock sends the runtime's error output to crash-details.txt, which is where a
/// hard crash writes its stack trace. The watchdog process waits for the dock, and if
/// it ended with an error it copies that trace, plus the matching Windows error
/// report, into log.txt. Then it starts the dock again once, in safe mode (no drag
/// and drop), so a crash doesn't leave you without a taskbar.
/// </summary>
internal static class CrashReport
{
    private static string DetailsPath => Path.Combine(AppPaths.Folder, "crash-details.txt");
    private static nint _stderr;

    /// <summary>Started with --safe after a crash: drag and drop stays off for this run.</summary>
    public static bool SafeMode { get; set; }

    /// <summary>Sends the runtime's error output to crash-details.txt.</summary>
    public static void CaptureErrors()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Folder);
            _stderr = CreateFileW(DetailsPath, GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, 0, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, 0);
            if (_stderr != -1 && _stderr != 0) SetStdHandle(STD_ERROR_HANDLE, _stderr);
        }
        catch
        {
            // Diagnostics only.
        }
    }

    /// <summary>Runs in the watchdog after the dock's process ended.</summary>
    public static void AfterExit(uint exitCode, bool wasSafe)
    {
        if (exitCode == 0) return;
        try
        {
            Log.Write($"Glass Dock stopped unexpectedly (0x{exitCode:X8}){(wasSafe ? " in safe mode" : "")}");
            string details = ReadDetails();
            if (details.Length > 0) Log.Write("Crash details:" + Environment.NewLine + details);
            string events = ReadWindowsReport();
            if (events.Length > 0) Log.Write("Windows error report:" + Environment.NewLine + events);
            if (details.Length == 0 && events.Length == 0) Log.Write("No crash details were recorded.");
        }
        catch (Exception ex)
        {
            Log.Write($"Crash report failed: {ex.Message}");
        }
    }

    /// <summary>Starts the dock again after a crash. Only once: a crash in safe mode isn't retried.</summary>
    public static void Restart(bool wasSafe)
    {
        if (wasSafe) return;
        try
        {
            string? exe = Environment.ProcessPath;
            if (exe is null) return;
            Log.Write("Restarting in safe mode (drag and drop off)");
            Process.Start(new ProcessStartInfo(exe, "--safe") { UseShellExecute = false });
        }
        catch (Exception ex)
        {
            Log.Write($"Restart failed: {ex.Message}");
        }
    }

    private static string ReadDetails()
    {
        try
        {
            if (!File.Exists(DetailsPath)) return "";
            using var fs = new FileStream(DetailsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(fs);
            string text = r.ReadToEnd().Trim();
            return text.Length > 12000 ? text[..12000] + Environment.NewLine + "…" : text;
        }
        catch
        {
            return "";
        }
    }

    /// <summary>The Application Error and .NET Runtime entries Windows logged for this crash.</summary>
    private static string ReadWindowsReport()
    {
        // Windows writes the entry around the time the error box is closed: give it a moment.
        for (int attempt = 0; attempt < 6; attempt++)
        {
            string text = QueryEvents();
            if (text.Length > 0) return text;
            Thread.Sleep(2500);
        }
        return "";
    }

    private static string QueryEvents()
    {
        try
        {
            var psi = new ProcessStartInfo("wevtutil.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
            };
            foreach (var a in new[]
            {
                "qe", "Application", "/c:6", "/rd:true", "/f:text",
                "/q:*[System[(Provider[@Name='Application Error'] or Provider[@Name='.NET Runtime']) and TimeCreated[timediff(@SystemTime) <= 180000]]]",
            }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return "";
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(10000);

            // Keep only the entries about Glass Dock.
            var entries = output.Split("Event[", StringSplitOptions.RemoveEmptyEntries)
                .Where(e => e.Contains("GlassDock", StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Trim())
                .ToList();
            string text = string.Join(Environment.NewLine + Environment.NewLine, entries);
            return text.Length > 12000 ? text[..12000] + Environment.NewLine + "…" : text;
        }
        catch
        {
            return "";
        }
    }

    private const int STD_ERROR_HANDLE = -12;
    private const uint GENERIC_WRITE = 0x40000000, FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, CREATE_ALWAYS = 2, FILE_ATTRIBUTE_NORMAL = 0x80;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll")] private static extern bool SetStdHandle(int which, nint handle);
}
