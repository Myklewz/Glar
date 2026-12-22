namespace Glar;

/// <summary>
/// Undoes what Glar did to the rest of the PC for a while, from the notes it left on disk.
/// Runs at startup, in the crash watchdog, with --restore-taskbar and when uninstalling;
/// a normal quit puts everything back itself, and leaves nothing to do here.
/// </summary>
internal static class Rescue
{
    /// <summary>True while the app runs and looks after these things itself.</summary>
    public static volatile bool Live;

    public static void Run()
    {
        if (Live) return;
        Parking.Rescue();
        BossSound.Restore();
    }

    /// <summary>The app is going down unexpectedly: don't wait for the watchdog.</summary>
    public static void RunNow()
    {
        Live = false;
        Run();
    }
}
