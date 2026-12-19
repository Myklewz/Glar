namespace GlassDock;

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
            TaskbarControl.RunWatchdog(pid);
            return 0;
        }

        using var singleInstance = new Mutex(true, @"Local\GlassDock.SingleInstance", out bool isFirst);
        if (!isFirst) return 0;

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Log.Write($"Unhandled: {e.ExceptionObject}");
            TaskbarControl.Restore();
        };

        try
        {
            Log.Write($"Starting Glass Dock {typeof(Program).Assembly.GetName().Version}");
            using var app = new App();
            return app.Run();
        }
        catch (Exception ex)
        {
            Log.Write($"Fatal: {ex}");
            TaskbarControl.Restore();
            Native.MessageBoxW(0, ex.Message, "Glass Dock", Native.MB_ICONERROR);
            return 1;
        }
    }
}
