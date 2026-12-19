using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using ComTypes = System.Runtime.InteropServices.ComTypes;

namespace GlassDock;

/// <summary>
/// Installs Glass Dock for the current user, no admin rights needed: the program
/// goes to %LOCALAPPDATA%\Programs\Glass Dock, gets a Start menu entry and an
/// entry in Settings › Apps › Installed apps, from where it uninstalls cleanly.
/// </summary>
internal static class Installer
{
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\GlassDock";

    public static string InstallDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Glass Dock");
    public static string InstalledExe => Path.Combine(InstallDir, "GlassDock.exe");
    private static string StartMenuLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Glass Dock.lnk");

    public static bool IsInstalled => File.Exists(InstalledExe);
    public static bool RunningInstalled => string.Equals(Environment.ProcessPath, InstalledExe, StringComparison.OrdinalIgnoreCase);

    public static string VersionText
    {
        get
        {
            var v = typeof(Installer).Assembly.GetName().Version ?? new Version(1, 0, 0);
            return $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";
        }
    }

    /// <summary>Copies this exe into place and registers it. Returns false (and logs why) on failure.</summary>
    public static bool Install()
    {
        try
        {
            var self = Environment.ProcessPath ?? throw new InvalidOperationException("Unknown program path");
            Directory.CreateDirectory(InstallDir);
            if (!RunningInstalled) File.Copy(self, InstalledExe, overwrite: true);
            CreateShortcut(StartMenuLink, InstalledExe, "A glass dock for Windows");
            Register(InstalledExe);
            Log.Write($"Installed to {InstallDir}");
            return true;
        }
        catch (Exception ex)
        {
            Log.Write($"Install failed: {ex}");
            return false;
        }
    }

    /// <summary>Keeps the Installed apps entry current (version, size) after an update.</summary>
    public static void RefreshRegistration()
    {
        if (!RunningInstalled) return;
        try { Register(InstalledExe); } catch (Exception ex) { Log.Write($"Registration: {ex.Message}"); }
    }

    private static void Register(string exe)
    {
        using var key = Registry.CurrentUser.CreateSubKey(UninstallKey);
        key.SetValue("DisplayName", "Glass Dock");
        key.SetValue("DisplayVersion", VersionText);
        key.SetValue("Publisher", "Glass Dock");
        key.SetValue("DisplayIcon", $"\"{exe}\",0");
        key.SetValue("InstallLocation", InstallDir);
        key.SetValue("UninstallString", $"\"{exe}\" --uninstall");
        key.SetValue("QuietUninstallString", $"\"{exe}\" --uninstall --quiet");
        key.SetValue("URLInfoAbout", "https://github.com/Myklewz/glar");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        try { key.SetValue("EstimatedSize", (int)(new FileInfo(exe).Length / 1024), RegistryValueKind.DWord); } catch { }
    }

    /// <summary>Starts the installed copy once this process has exited.</summary>
    public static void RelaunchInstalled() => StartAfterExit(InstalledExe);

    /// <summary>Starts an exe that waits for this process to end before it runs (one instance at a time).</summary>
    public static void StartAfterExit(string exe)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
        psi.ArgumentList.Add("--wait-for");
        psi.ArgumentList.Add(Environment.ProcessId.ToString());
        Process.Start(psi);
    }

    /// <summary>Removes everything the installer added and puts the Windows taskbar back.</summary>
    public static void Uninstall(bool quiet)
    {
        // Stop a running dock first (it holds the taskbar hidden).
        foreach (var p in Process.GetProcessesByName("GlassDock"))
        {
            if (p.Id == Environment.ProcessId) continue;
            try { p.Kill(); p.WaitForExit(5000); } catch { }
        }
        TaskbarControl.Restore();
        try
        {
            using var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            run?.DeleteValue("GlassDock", throwOnMissingValue: false);
        }
        catch { }
        try { File.Delete(StartMenuLink); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false); } catch { }
        // The running exe can't delete itself: a hidden command does it a moment after we exit.
        try
        {
            Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping 127.0.0.1 -n 3 > nul & rmdir /s /q \"{InstallDir}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden,
            });
        }
        catch { }
        if (!quiet)
        {
            Native.MessageBoxW(0, $"Glass Dock has been removed.\n\nYour settings are kept in {AppPaths.Folder}.", "Glass Dock", 0x40 /* MB_ICONINFORMATION */);
        }
    }

    private static void CreateShortcut(string linkPath, string target, string description)
    {
        var link = (IShellLinkW)new ShellLinkCom();
        try
        {
            link.SetPath(target);
            link.SetWorkingDirectory(Path.GetDirectoryName(target)!);
            link.SetDescription(description);
            link.SetIconLocation(target, 0);
            Directory.CreateDirectory(Path.GetDirectoryName(linkPath)!);
            ((ComTypes.IPersistFile)link).Save(linkPath, true);
        }
        finally
        {
            Marshal.ReleaseComObject(link);
        }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLinkCom { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath(nint file, int cch, nint findData, uint flags);
        void GetIDList(out nint pidl);
        void SetIDList(nint pidl);
        void GetDescription(nint name, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory(nint dir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments(nint args, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int cmd);
        void SetShowCmd(int cmd);
        void GetIconLocation(nint path, int cch, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(nint hwnd, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }
}
