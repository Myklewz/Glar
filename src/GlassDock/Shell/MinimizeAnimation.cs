using System.Runtime.InteropServices;

namespace GlassDock;

/// <summary>
/// Windows' own minimise animation, which Glass Dock replaces with its genie.
///
/// The change is made for this session only (not written to the user's profile), so a
/// sign-out or restart always brings the original back. On top of that the old value is
/// noted in min-animation.txt, and quitting, the crash watchdog and --restore-taskbar
/// put it back.
/// </summary>
internal static class MinimizeAnimation
{
    private static string StateFile => Path.Combine(AppPaths.Folder, "min-animation.txt");

    [StructLayout(LayoutKind.Sequential)]
    private struct ANIMATIONINFO
    {
        public uint cbSize;
        public int iMinAnimate;
    }

    private const uint SPI_GETANIMATION = 0x0048, SPI_SETANIMATION = 0x0049, SPIF_SENDCHANGE = 0x02;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfoW(uint action, uint param, ref ANIMATIONINFO info, uint winIni);

    private static bool Get(out bool on)
    {
        var ai = new ANIMATIONINFO { cbSize = (uint)Marshal.SizeOf<ANIMATIONINFO>() };
        bool ok = SystemParametersInfoW(SPI_GETANIMATION, ai.cbSize, ref ai, 0);
        on = ai.iMinAnimate != 0;
        return ok;
    }

    private static void Set(bool on)
    {
        var ai = new ANIMATIONINFO { cbSize = (uint)Marshal.SizeOf<ANIMATIONINFO>(), iMinAnimate = on ? 1 : 0 };
        SystemParametersInfoW(SPI_SETANIMATION, ai.cbSize, ref ai, SPIF_SENDCHANGE);
    }

    /// <summary>Turns the system animation off (remembering that it was on). Safe to call repeatedly.</summary>
    public static void Disable()
    {
        try
        {
            if (!Get(out bool on) || !on) return;
            Directory.CreateDirectory(AppPaths.Folder);
            File.WriteAllText(StateFile, "1");
            Set(false);
            Log.Write("Windows' minimise animation off (the genie takes over)");
        }
        catch (Exception ex)
        {
            Log.Write($"Could not turn off the minimise animation: {ex.Message}");
        }
    }

    /// <summary>Puts the system animation back if Glass Dock turned it off.</summary>
    public static void Restore()
    {
        try
        {
            if (!File.Exists(StateFile)) return;
            Set(true);
            File.Delete(StateFile);
            Log.Write("Windows' minimise animation restored");
        }
        catch (Exception ex)
        {
            Log.Write($"Could not restore the minimise animation: {ex.Message}");
        }
    }
}
