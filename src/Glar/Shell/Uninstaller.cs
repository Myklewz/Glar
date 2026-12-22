using Microsoft.Win32;

namespace Glar;

/// <summary>Starts an app's own uninstaller, and can tell when the app is gone.</summary>
internal static class Uninstaller
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";

    public static void Start(AppEntry app)
    {
        string? cmd = Find(app);
        try
        {
            if (cmd is not null)
            {
                // "C:\path\unins.exe" /args, sometimes without the quotes.
                string exe, args;
                if (cmd.StartsWith('"')) { int q = cmd.IndexOf('"', 1); exe = cmd[1..q]; args = cmd[(q + 1)..].Trim(); }
                else
                {
                    int e = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                    (exe, args) = e < 0 ? (cmd, "") : (cmd[..(e + 4)], cmd[(e + 4)..].Trim());
                }
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, args) { UseShellExecute = true });
                return;
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Uninstaller of {app.Name}: {ex.Message}");
        }
        SystemStatus.OpenUri("ms-settings:appsfeatures");
    }

    private static string? Find(AppEntry app)
    {
        if (app.TargetPath is not { } target) return null;
        foreach (var (root, view) in new[] { (RegistryHive.CurrentUser, RegistryView.Default), (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32) })
        {
            using var hive = RegistryKey.OpenBaseKey(root, view);
            using var all = hive.OpenSubKey(Key);
            if (all is null) continue;
            foreach (var name in all.GetSubKeyNames())
            {
                using var k = all.OpenSubKey(name);
                if (k?.GetValue("UninstallString") is not string cmd || cmd.Length == 0) continue;
                string icon = (k.GetValue("DisplayIcon") as string ?? "").Trim('"').Split(',')[0].Trim('"');
                string home = (k.GetValue("InstallLocation") as string ?? "").Trim('"').TrimEnd('\\');
                bool same = icon.Equals(target, StringComparison.OrdinalIgnoreCase)
                    || (home.Length > 3 && target.StartsWith(home + "\\", StringComparison.OrdinalIgnoreCase))
                    || string.Equals(k.GetValue("DisplayName") as string, app.Name, StringComparison.CurrentCultureIgnoreCase);
                if (same) return cmd;
            }
        }
        return null;
    }

    /// <summary>Is the app no longer installed?</summary>
    public static bool Gone(AppEntry app)
    {
        if (app.IsExe) return !File.Exists(app.Id[4..]) && !Directory.Exists(app.Id[4..]);
        try
        {
            System.Runtime.InteropServices.Marshal.ReleaseComObject(ShellInterop.CreateItem(app.IconSource));
            return app.TargetPath is { } t && Path.IsPathRooted(t) && !File.Exists(t);
        }
        catch
        {
            return true; // no longer in the list of apps
        }
    }
}
