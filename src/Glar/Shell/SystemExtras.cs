using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Windows.Media.Control;

namespace Glar;

/// <summary>
/// The rest of the quick controls: microphone, seeking, keyboard layouts, the Recycle Bin,
/// removable drives, night light, do not disturb and screen brightness.
/// </summary>
internal sealed partial class SystemStatus
{
    // ---------------------------------------------------------------- microphone

    public bool HasMic { get; private set; }
    public bool MicMuted { get; private set; }
    public string MicDevice { get; private set; } = "";
    public string MicDeviceId { get; private set; } = "";
    private IAudioEndpointVolume? _mic;
    private long _nextMicCheck;

    private void PollMic()
    {
        try
        {
            if (Environment.TickCount64 >= _nextMicCheck)
            {
                _nextMicCheck = Environment.TickCount64 + 5000;
                OpenDefaultMic();
            }
            bool had = HasMic, muted = MicMuted;
            if (_mic is null) HasMic = false;
            else
            {
                _mic.GetMute(out bool m);
                MicMuted = m;
                HasMic = true;
            }
            if (had != HasMic || muted != MicMuted) Version++;
        }
        catch (Exception ex)
        {
            Log.Write($"Microphone: {ex.Message}");
            _mic = null;
        }
    }

    private void OpenDefaultMic()
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        try
        {
            if (enumerator.GetDefaultAudioEndpoint(1 /* capture */, 2 /* communications */, out var device) != 0 || device is null)
            {
                if (_mic is not null) Marshal.ReleaseComObject(_mic);
                _mic = null;
                return;
            }
            if (device.GetId(out var id) == 0 && id != MicDeviceId)
            {
                MicDeviceId = id;
                MicDevice = FriendlyName(device) ?? "";
                Version++;
            }
            var iid = typeof(IAudioEndpointVolume).GUID;
            device.Activate(ref iid, 23, 0, out object o);
            if (_mic is not null) Marshal.ReleaseComObject(_mic);
            _mic = (IAudioEndpointVolume)o;
            Marshal.ReleaseComObject(device);
        }
        finally
        {
            Marshal.ReleaseComObject(enumerator);
        }
    }

    public void ToggleMicMute()
    {
        if (_mic is null) return;
        var ctx = Guid.Empty;
        _mic.SetMute(!MicMuted, ref ctx);
        MicMuted = !MicMuted;
        Version++;
        Osd.Show(MicMuted ? "\uEC54" : "\uE720", L.T("microphone"), MicMuted ? L.T("mute") : L.T("on"), !MicMuted);
    }

    // ---------------------------------------------------------------- seeking

    /// <summary>Jumps the current track to a point, 0…1 of its length.</summary>
    public void SeekMedia(double fraction)
    {
        var session = _media?.GetCurrentSession();
        var m = Media;
        if (session is null || m is null || m.Duration <= 1) return;
        try
        {
            var tl = session.GetTimelineProperties();
            var target = tl.StartTime + TimeSpan.FromSeconds(Math.Clamp(fraction, 0, 1) * m.Duration);
            _ = session.TryChangePlaybackPositionAsync(target.Ticks).AsTask();
            Media = m with { Position = target.TotalSeconds - tl.StartTime.TotalSeconds, At = Environment.TickCount64 };
            Version++;
            Task.Delay(600).ContinueWith(_ => PollMediaAsync());
        }
        catch (Exception ex)
        {
            Log.Write($"Seek: {ex.Message}");
        }
    }

    /// <summary>True when the player lets the position be changed.</summary>
    public bool CanSeek
    {
        get
        {
            try
            {
                return _media?.GetCurrentSession()?.GetPlaybackInfo()?.Controls?.IsPlaybackPositionEnabled == true;
            }
            catch
            {
                return false;
            }
        }
    }

    // ---------------------------------------------------------------- keyboard layouts

    [DllImport("user32.dll")] private static extern int GetKeyboardLayoutList(int n, [Out] nint[]? list);
    [DllImport("user32.dll")] private static extern nint GetKeyboardLayout(uint thread);
    private const uint WM_INPUTLANGCHANGEREQUEST = 0x0050;

    public int LayoutCount { get; private set; }
    public nint CurrentLayout { get; private set; }

    public static nint[] Layouts()
    {
        int n = GetKeyboardLayoutList(0, null);
        if (n <= 0) return [];
        var list = new nint[n];
        GetKeyboardLayoutList(n, list);
        return list;
    }

    private nint _layoutWindow;

    private void PollLayout()
    {
        int count = Layouts().Length;
        nint fg = App.Windows.Foreground;
        nint cur = fg != 0 ? GetKeyboardLayout(Native.GetWindowThreadProcessId(fg, out _)) : GetKeyboardLayout(0);
        bool sameWindow = fg == _layoutWindow;
        _layoutWindow = fg;
        if (sameWindow && cur != CurrentLayout && CurrentLayout != 0 && count > 1)
            Osd.Show("\uE765", LayoutCode(cur), LayoutName(cur));
        if (count != LayoutCount || cur != CurrentLayout)
        {
            LayoutCount = count;
            CurrentLayout = cur;
            Version++;
        }
    }

    private static CultureInfo? CultureOf(nint hkl)
    {
        try
        {
            return CultureInfo.GetCultureInfo((int)(hkl & 0xFFFF));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>A short code for the layout, as the taskbar shows it: ENG, DEU, FRA…</summary>
    public static string LayoutCode(nint hkl) => CultureOf(hkl)?.ThreeLetterISOLanguageName.ToUpperInvariant() ?? "?";

    public static string LayoutName(nint hkl) => CultureOf(hkl)?.DisplayName ?? LayoutCode(hkl);

    /// <summary>Switches the window in front to another layout (the next one when hkl is 0).</summary>
    public void SetLayout(nint hkl = 0)
    {
        var all = Layouts();
        if (all.Length < 2) return;
        if (hkl == 0)
        {
            int i = Array.IndexOf(all, CurrentLayout);
            hkl = all[(i + 1) % all.Length];
        }
        nint fg = App.Windows.Foreground;
        if (fg == 0) return;
        Native.PostMessageW(fg, WM_INPUTLANGCHANGEREQUEST, 0, hkl);
    }

    // ---------------------------------------------------------------- recycle bin

    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHQueryRecycleBinW(string? root, ref SHQUERYRBINFO info);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHEmptyRecycleBinW(nint hwnd, string? root, int flags);

    public const string RecycleBin = "::{645FF040-5081-101B-9F08-00AA002F954E}";
    public long BinItems { get; private set; }
    public long BinBytes { get; private set; }

    private void PollBin()
    {
        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        if (SHQueryRecycleBinW(null, ref info) != 0) return;
        if ((info.i64NumItems > 0) != (BinItems > 0)) App.Icons.Forget(RecycleBin); // the icon changes between empty and full
        if (info.i64NumItems != BinItems || info.i64Size != BinBytes)
        {
            BinItems = info.i64NumItems;
            BinBytes = info.i64Size;
            Version++;
        }
    }

    /// <summary>Empties the bin (Windows asks first).</summary>
    public void EmptyBin(Action? emptied = null)
    {
        Task.Run(() =>
        {
            int hr = SHEmptyRecycleBinW(0, null, 0);
            PollBin();
            if (hr == 0 && BinItems == 0 && emptied is not null) App.Post(emptied);
        });
    }

    public static void OpenBin() => SystemStatus.Run("explorer.exe", "shell:RecycleBinFolder");

    /// <summary>Moves files and folders to the Recycle Bin.</summary>
    public void Recycle(IEnumerable<string> paths)
    {
        var list = paths.ToList();
        if (ShellFiles.AsUser("recycle", "", list)) return;
        Task.Run(() =>
        {
            RecycleNow(list);
            PollBin();
        });
    }

    public static void RecycleNow(IEnumerable<string> list)
    {
        foreach (var p in list)
        {
            try
            {
                if (Directory.Exists(p))
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(p, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                else if (File.Exists(p))
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(p, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            }
            catch (Exception ex)
            {
                Log.Write($"Recycle {p}: {ex.Message}");
            }
        }
    }

    // ---------------------------------------------------------------- removable drives

    public sealed record Drive(string Root, string Label, long Size);
    public List<Drive> Drives { get; private set; } = new();

    private void PollDrives()
    {
        var list = new List<Drive>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady) continue;
                bool usb = d.DriveType == DriveType.Removable || (d.DriveType == DriveType.Fixed && IsUsb(d.Name));
                if (!usb) continue;
                string label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? d.Name.TrimEnd('\\') : $"{d.VolumeLabel} ({d.Name.TrimEnd('\\')})";
                list.Add(new Drive(d.Name, label, d.TotalSize));
            }
            catch
            {
                // a drive that went away while we looked
            }
        }
        if (!list.SequenceEqual(Drives))
        {
            Drives = list;
            Version++;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STORAGE_PROPERTY_QUERY { public int PropertyId; public int QueryType; public byte Extra; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateFileW(string name, uint access, uint share, nint sec, uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(nint h, uint code, nint inBuf, int inSize, nint outBuf, int outSize, out int returned, nint overlapped);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint h);

    private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x2D1400, FSCTL_LOCK_VOLUME = 0x90018, FSCTL_DISMOUNT_VOLUME = 0x90020,
        IOCTL_STORAGE_MEDIA_REMOVAL = 0x2D4804, IOCTL_STORAGE_EJECT_MEDIA = 0x2D4808;

    private static nint OpenVolume(string root, uint access) =>
        CreateFileW(@"\\.\" + root.TrimEnd('\\'), access, 3 /* share read/write */, 0, 3 /* open existing */, 0, 0);

    /// <summary>Is the drive on USB? (USB hard disks report themselves as fixed drives.)</summary>
    private static unsafe bool IsUsb(string root)
    {
        nint h = OpenVolume(root, 0);
        if (h == -1) return false;
        try
        {
            var q = new STORAGE_PROPERTY_QUERY(); // StorageDeviceProperty, PropertyStandardQuery
            var buf = new byte[1024];
            fixed (byte* b = buf)
            {
                if (!DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, (nint)(&q), sizeof(STORAGE_PROPERTY_QUERY), (nint)b, buf.Length, out _, 0)) return false;
            }
            // STORAGE_DEVICE_DESCRIPTOR: BusType is the int at offset 28; 7 = USB.
            return BitConverter.ToInt32(buf, 28) == 7;
        }
        finally
        {
            CloseHandle(h);
        }
    }

    /// <summary>Makes a drive safe to unplug. False if something still has files open on it.</summary>
    public unsafe bool Eject(Drive drive)
    {
        nint h = OpenVolume(drive.Root, 0xC0000000 /* read | write */);
        if (h == -1) return false;
        try
        {
            if (!DeviceIoControl(h, FSCTL_LOCK_VOLUME, 0, 0, 0, 0, out _, 0)) return false;
            DeviceIoControl(h, FSCTL_DISMOUNT_VOLUME, 0, 0, 0, 0, out _, 0);
            byte prevent = 0;
            DeviceIoControl(h, IOCTL_STORAGE_MEDIA_REMOVAL, (nint)(&prevent), 1, 0, 0, out _, 0);
            DeviceIoControl(h, IOCTL_STORAGE_EJECT_MEDIA, 0, 0, 0, 0, out _, 0);
            return true;
        }
        finally
        {
            CloseHandle(h);
            PollDrives();
        }
    }

    /// <summary>Ejects and says so on screen.</summary>
    public bool EjectAndTell(Drive drive)
    {
        bool ok = Eject(drive);
        if (ok) App.ClosePopups(); // the confirmation takes the panel's place
        Osd.Show("\uE88E", drive.Label, ok ? L.T("eject.done") : L.T("eject.busy"), ok);
        return ok;
    }

    // ---------------------------------------------------------------- night light

    private const string NightLightKey = @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\"
        + @"default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";

    public bool HasNightLight { get; private set; }
    public bool NightLight { get; private set; }

    private static byte[]? NightLightData()
    {
        using var k = Registry.CurrentUser.OpenSubKey(NightLightKey);
        return k?.GetValue("Data") as byte[];
    }

    /// <summary>The state is a small record Windows keeps for the Settings app: byte 18 is 0x15 when on, 0x13 when off.</summary>
    private static bool? NightLightOn(byte[]? d) =>
        d is { Length: > 24 } && d[0] == 0x43 && d[1] == 0x42 && (d[18] == 0x15 || d[18] == 0x13) ? d[18] == 0x15 : null;

    private void PollNightLight()
    {
        var on = NightLightOn(NightLightData());
        if (on.HasValue != HasNightLight || (on ?? false) != NightLight)
        {
            HasNightLight = on.HasValue;
            NightLight = on ?? false;
            Version++;
        }
    }

    public void ToggleNightLight()
    {
        try
        {
            var d = NightLightData();
            var on = NightLightOn(d);
            if (on is null || d is null)
            {
                OpenUri("ms-settings:nightlight");
                return;
            }
            var list = d.ToList();
            // Newer than before, or Windows ignores it: bump the change stamp.
            for (int i = 10; i < 15; i++)
            {
                if (list[i] != 0xFF) { list[i]++; break; }
            }
            if (on.Value)
            {
                list[18] = 0x13;
                if (list[23] == 0x10 && list[24] == 0x00) list.RemoveRange(23, 2);
            }
            else
            {
                list[18] = 0x15;
                if (!(list[23] == 0x10 && list[24] == 0x00)) list.InsertRange(23, new byte[] { 0x10, 0x00 });
            }
            using var k = Registry.CurrentUser.OpenSubKey(NightLightKey, writable: true);
            k?.SetValue("Data", list.ToArray(), RegistryValueKind.Binary);
            NightLight = !on.Value;
            Version++;
        }
        catch (Exception ex)
        {
            Log.Write($"Night light: {ex.Message}");
            OpenUri("ms-settings:nightlight");
        }
    }

    // ---------------------------------------------------------------- do not disturb

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageTimeoutW(nint hwnd, uint msg, nint wParam, string lParam, uint flags, uint timeout, out nint result);

    private const string ToastsKey = @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings";
    public bool DoNotDisturb { get; private set; }

    private void PollDnd()
    {
        using var k = Registry.CurrentUser.OpenSubKey(ToastsKey);
        bool dnd = k?.GetValue("NOC_GLOBAL_SETTING_TOASTS_ENABLED") is int v && v == 0;
        if (dnd != DoNotDisturb) { DoNotDisturb = dnd; Version++; }
    }

    /// <summary>Tells every window that a Windows setting has changed.</summary>
    public static void TellEveryone(string what) => SendMessageTimeoutW(0xFFFF, 0x001A /* WM_SETTINGCHANGE */, 0, what, 2, 200, out _);

    /// <summary>Silences notifications through Windows' main notifications switch.</summary>
    public void ToggleDoNotDisturb()
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(ToastsKey);
            k.SetValue("NOC_GLOBAL_SETTING_TOASTS_ENABLED", DoNotDisturb ? 1 : 0, RegistryValueKind.DWord);
            DoNotDisturb = !DoNotDisturb;
            // Off the UI thread: a program that hangs would hold it up.
            Task.Run(() => TellEveryone("Notifications"));
            Version++;
        }
        catch (Exception ex)
        {
            Log.Write($"Do not disturb: {ex.Message}");
        }
    }

    // ---------------------------------------------------------------- brightness

    public Brightness Screen { get; } = new();

    // ---------------------------------------------------------------- Wi‑Fi and Bluetooth

    public Wireless Radios { get; } = new();

    // ---------------------------------------------------------------- calendar

    public Agenda Agenda { get; } = new();

    // ---------------------------------------------------------------- polling

    private void PollExtras()
    {
        PollNightLight();
        PollDnd();
        Task.Run(() =>
        {
            try { PollBin(); } catch (Exception ex) { Log.Write($"Recycle Bin: {ex.Message}"); }
            try { PollDrives(); } catch (Exception ex) { Log.Write($"Drives: {ex.Message}"); }
        });
    }
}
