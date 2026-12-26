namespace Glar;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Physical pixels everywhere, so window coordinates match the captured screen image.
        Native.SetProcessDpiAwarenessContext(Native.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);

        if (args.Length >= 1 && args[0] == "--restore-taskbar")
        {
            TaskbarControl.Restore();
            return 0;
        }
        if (args.Length >= 2 && args[0] == "--watchdog" && int.TryParse(args[1], out int pid))
        {
            TaskbarControl.RunWatchdog(pid, args.Contains("--safe"));
            return 0;
        }

        // Glar.exe --play shutdown: shows an effect in the Glar that is running (for recording one).
        if (args.Length >= 2 && args[0] == "--play")
        {
            nint running = Native.FindWindowW("Glar.Main", null);
            int which = args[1] == "panel" ? 100 : Array.IndexOf(["crush", "phone", "pin", "swallow", "settings", "extras", "modes", "clipboard", "player", "timer", "note", "control", "song", "mode", "volume"], args[1]) is >= 0 and var t ? 101 + t : Array.FindIndex(App.EffectList, e => e.Key == args[1]);
            if (running == 0 || which < 0) return 1;
            Native.PostMessageW(running, Native.RegisterWindowMessageW("Glar.Play"), which, 0);
            return 0;
        }
        if (args.Length >= 2 && args[0] == "--effects") return EffectSheet.Run(args[1], args.Length > 2 && args[2] != "film" ? args[2] : null, args.Contains("film"));

        // For tools/try.ps1: starts a program with ordinary rights.
        if (args.Length >= 2 && args[0] == "--ordinary" && App._tracing) return UserLaunch.Ordinary(args[1], args[2..]) ? 0 : 1;
        // Helpers with ordinary rights, for a Glar that runs as administrator.
        if (args.Length >= 2 && args[0] == "--drops" && nint.TryParse(args[1], out nint main)) return DropBridge.Run(main);
        if (args.Length >= 3 && args[0] == "--files") return ShellFiles.RunAsUser(args[1], args[2]);

        if (args.Length >= 1 && args[0] == "--uninstall")
        {
            Installer.Uninstall(quiet: args.Contains("--quiet"));
            return 0;
        }
        // Started by an update or the installer: let the old process finish first.
        if (args.Length >= 2 && args[0] == "--wait-for" && int.TryParse(args[1], out int oldPid))
        {
            try { System.Diagnostics.Process.GetProcessById(oldPid).WaitForExit(15000); } catch { /* already gone */ }
        }

        if (Elevation.HandOver()) return 0;

        Mutex singleInstance;
        bool isFirst;
        try
        {
            singleInstance = new Mutex(true, @"Local\Glar.SingleInstance", out isFirst);
        }
        catch (UnauthorizedAccessException)
        {
            return 0; // Glar already runs, as administrator
        }
        using var _ = singleInstance;
        if (!isFirst) return 0;

        // Formerly Glass Dock: bring its settings and install over to the new name.
        try
        {
            if (Migration.Run()) return 0;
        }
        catch { /* never stops the app from starting */ }

        // A hard crash writes its stack trace to the error output: keep it for the watchdog.
        CrashReport.CaptureErrors();
        CrashReport.SafeMode = args.Contains("--safe");

        // A downloaded update takes over here, before anything starts.
        Updater.Cleanup();
        if (Updater.ApplyPending()) return 0;
        Installer.RefreshRegistration();

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Log.Write($"Unhandled: {e.ExceptionObject}");
            Rescue.RunNow();
            TaskbarControl.Restore();
        };

        try
        {
            Log.Write($"Starting Glar {typeof(Program).Assembly.GetName().Version}{(CrashReport.SafeMode ? " (safe mode)" : "")}");
            using var app = new App();
            return app.Run();
        }
        catch (Exception ex)
        {
            Log.Write($"Fatal: {ex}");
            Rescue.RunNow();
            TaskbarControl.Restore();
            Native.MessageBoxW(0, ex.Message, "Glar", Native.MB_ICONERROR);
            return 1;
        }
    }
}
