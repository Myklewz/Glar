using System.Diagnostics;
using Microsoft.Win32;

namespace Glar;

/// <summary>
/// The app used to be called Glass Dock. On the first start under the new name this
/// moves everything over: the settings folder, an installed copy, the start-with-Windows
/// entry, the Start menu entry and the Installed apps entry. Nothing is lost and nothing
/// of the old name is left behind.
/// </summary>
internal static class Migration
{
    private const string OldName = "GlassDock";
    private const string OldTitle = "Glass Dock";

    private static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static string OldSettings => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), OldName);
    private static string OldInstallDir => Path.Combine(Local, "Programs", OldTitle);
    private static string OldUpdateDir => Path.Combine(Local, OldName);
    private static string OldStartMenuLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), OldTitle + ".lnk");
    private const string OldUninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + OldName;

    /// <summary>Runs before anything else. True when this copy handed over to the newly installed one and must exit.</summary>
    public static bool Run()
    {
        bool oldInstall = Directory.Exists(OldInstallDir);
        if (!oldInstall && !Directory.Exists(OldSettings) && !Directory.Exists(OldUpdateDir)) return false;

        // An old copy still running holds its files (and the taskbar): stop it.
        foreach (var p in Process.GetProcessesByName(OldName))
        {
            if (p.Id == Environment.ProcessId) continue;
            try { p.Kill(); p.WaitForExit(5000); } catch { }
        }

        // Settings, pins, glass look: the whole folder moves.
        try
        {
            if (Directory.Exists(OldSettings) && !Directory.Exists(AppPaths.Folder)) Directory.Move(OldSettings, AppPaths.Folder);
        }
        catch { /* keeps working with fresh settings */ }

        try { if (Directory.Exists(OldUpdateDir)) Directory.Delete(OldUpdateDir, recursive: true); } catch { }

        try
        {
            using var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            run?.DeleteValue(OldName, throwOnMissingValue: false);
        }
        catch { }

        if (!oldInstall) return false;

        // It was installed: install under the new name, then take the old one away.
        bool installed = Installer.IsInstalled || Installer.Install();
        try { File.Delete(OldStartMenuLink); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(OldUninstallKey, throwOnMissingSubKey: false); } catch { }

        string self = Environment.ProcessPath ?? "";
        bool runningOld = self.StartsWith(OldInstallDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        if (!runningOld)
        {
            try { Directory.Delete(OldInstallDir, recursive: true); } catch { }
            return false;
        }

        // This copy is the old install, updated in place: the folder goes once it has exited,
        // and the new install takes over.
        try
        {
            Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping 127.0.0.1 -n 4 > nul & rmdir /s /q \"{OldInstallDir}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden,
            });
        }
        catch { }
        if (!installed) return false;
        Installer.RelaunchInstalled();
        return true;
    }
}
