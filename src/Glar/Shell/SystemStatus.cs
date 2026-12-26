using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Vortice.WIC;
using Windows.Media.Control;
using Windows.Networking.Connectivity;

namespace Glar;

/// <summary>
/// Volume, network, battery and now-playing media, refreshed in the background.
/// Also power actions and start-with-Windows.
/// </summary>
internal sealed partial class SystemStatus : IDisposable
{
    // ---------------------------------------------------------------- audio

    public float Volume { get; private set; } = 0.5f;
    public bool Muted { get; private set; }
    public string AudioDevice { get; private set; } = "";
    public string AudioDeviceId { get; private set; } = "";

    /// <summary>A speaker, headphones or other output that sound can go to.</summary>
    public sealed record AudioOutput(string Id, string Name);
    private IAudioEndpointVolume? _endpoint;
    private long _nextDeviceCheck;

    // ---------------------------------------------------------------- network

    public enum NetKind { None, Wifi, Ethernet }
    public volatile NetKind Network = NetKind.None;
    public volatile bool Internet;
    public volatile int SignalBars;
    public volatile string Ssid = "";

    // ---------------------------------------------------------------- battery

    public bool HasBattery { get; private set; }
    public int BatteryPercent { get; private set; }
    public bool Charging { get; private set; }

    // ---------------------------------------------------------------- media

    /// <summary>What is playing. Position is in seconds at <see cref="At"/> (TickCount64); Source is the player's app id.</summary>
    public sealed record MediaInfo(string Title, string Artist, bool Playing, IconImage? Art,
        string Source = "", double Position = 0, double Duration = 0, long At = 0)
    {
        /// <summary>The cover, large.</summary>
        public IconImage? Cover { get; init; }
        /// <summary>Three colours of the cover, the strongest first.</summary>
        public System.Numerics.Vector3[] Colors { get; init; } = [];

        /// <summary>Where the track is right now, in seconds.</summary>
        public double Seconds => Math.Clamp(Position + (Playing ? (Environment.TickCount64 - At) / 1000.0 : 0), 0, Duration > 1 ? Duration : double.MaxValue);

        /// <summary>How far through the track, 0..1, or -1 when the player doesn't say.</summary>
        public float Progress
        {
            get
            {
                if (Duration <= 1) return -1;
                double pos = Position + (Playing ? (Environment.TickCount64 - At) / 1000.0 : 0);
                return (float)Math.Clamp(pos / Duration, 0, 1);
            }
        }

        /// <summary>Is this app the player? Matched by app id, program name or window id.</summary>
        public bool IsFrom(AppEntry app)
        {
            if (Source.Length == 0) return false;
            if (app.Id.Equals(Source, StringComparison.OrdinalIgnoreCase)) return true;
            string stem = Source.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? Source[..^4] : Source;
            if (stem.Contains('!')) return false; // a Store app id that didn't match
            string? exe = app.FilePath ?? App.Windows.WindowsOf(app).Select(w => w.ExePath).FirstOrDefault(p => p is not null);
            if (exe is not null && Path.GetFileNameWithoutExtension(exe).Equals(stem, StringComparison.OrdinalIgnoreCase)) return true;
            return stem.Length >= 4 && app.Name.Contains(stem, StringComparison.OrdinalIgnoreCase);
        }
    }
    public volatile MediaInfo? Media;
    private GlobalSystemMediaTransportControlsSessionManager? _media;
    private string _lastTrackKey = "";
    private int _artLooks = 3, _artSize;
    private IconImage? _lastArt, _lastCover;
    private System.Numerics.Vector3[] _lastColors = [];
    private int _mediaBusy;
    private volatile bool _mediaAgain;
    private GlobalSystemMediaTransportControlsSession? _heard;

    private bool _pretend;

    /// <summary>For tools/try.ps1, where nothing can play music: a song that isn't there, with a painted cover.</summary>
    public void PretendSong()
    {
        IconImage Paint(int n)
        {
            var px = new byte[n * n * 4];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float u = x / (float)n, v = y / (float)n, d = MathF.Sqrt((u - 0.62f) * (u - 0.62f) + (v - 0.4f) * (v - 0.4f));
                    var c = d < 0.22f ? new System.Numerics.Vector3(1f, 0.72f, 0.25f) : System.Numerics.Vector3.Lerp(new(0.95f, 0.25f, 0.45f), new(0.2f, 0.16f, 0.62f), Math.Clamp(v * 1.2f + 0.1f * MathF.Sin(u * 9), 0, 1));
                    int i = (y * n + x) * 4;
                    px[i] = (byte)(c.Z * 255); px[i + 1] = (byte)(c.Y * 255); px[i + 2] = (byte)(c.X * 255); px[i + 3] = 255;
                }
            return new IconImage(n, n, px);
        }
        _pretend = Spectrum.Pretend = true;
        var small = Paint(96);
        Media = new MediaInfo("Paper Lanterns", "The Night Swimmers", true, small, "pretend", 31, 214, Environment.TickCount64) { Cover = Paint(360), Colors = CoverColors.Of(small.Pixels) };
        string[] words = ["We lit the paper lanterns", "And let them go at ten", "They drifted over rooftops", "Not coming back again", "Count the windows, count the stars", "Count the headlights of the cars", "Everything is quiet now", "Everything is ours"];
        SongLyrics.Pretend(Media, Enumerable.Range(0, 40).Select(i => new SongLyrics.Line(24 + i * 3.4, words[i % words.Length])).ToList());
        Version++;
    }

    /// <summary>Hears about the current player's changes at once, instead of at the next look.</summary>
    private void Hear(GlobalSystemMediaTransportControlsSession session)
    {
        if (ReferenceEquals(_heard, session) || _heard?.SourceAppUserModelId == session.SourceAppUserModelId) return;
        _heard = session;
        session.MediaPropertiesChanged += (_, _) => _ = PollMediaAsync();
        session.PlaybackInfoChanged += (_, _) => _ = PollMediaAsync();
        session.TimelinePropertiesChanged += (_, _) => _ = PollMediaAsync();
    }

    public int Version { get; private set; }
    private long _nextSlow;

    public void Start()
    {
        _ = InitMediaAsync();
        _ = Radios.InitAsync();
        PollSlow();
    }

    /// <summary>Called a few times a second from the UI thread.</summary>
    public void Poll()
    {
        float oldVol = Volume; bool oldMute = Muted;
        PollAudio();
        if (MathF.Abs(oldVol - Volume) > 0.001f || oldMute != Muted) Version++;
        PollMic();
        PollLayout();

        if (Environment.TickCount64 >= _nextSlow)
        {
            _nextSlow = Environment.TickCount64 + 3000;
            PollSlow();
        }
    }

    private void PollSlow()
    {
        bool oldBat = HasBattery; int oldPct = BatteryPercent; bool oldChg = Charging;
        if (Native.GetSystemPowerStatus(out var ps))
        {
            HasBattery = (ps.BatteryFlag & 128) == 0 && ps.BatteryFlag != 255;
            BatteryPercent = ps.BatteryLifePercent <= 100 ? ps.BatteryLifePercent : 100;
            Charging = ps.ACLineStatus == 1;
        }
        if (oldBat != HasBattery || oldPct != BatteryPercent || oldChg != Charging) Version++;

        Task.Run(PollNetwork);
        _ = PollMediaAsync();
        PollExtras();
    }

    private void PollAudio()
    {
        try
        {
            if (_endpoint is null || Environment.TickCount64 >= _nextDeviceCheck)
            {
                _nextDeviceCheck = Environment.TickCount64 + 5000;
                OpenDefaultDevice();
            }
            if (_endpoint is null) return;
            var ctx = Guid.Empty;
            _endpoint.GetMasterVolumeLevelScalar(out float v);
            _endpoint.GetMute(out bool m);
            Volume = v;
            Muted = m;
        }
        catch (Exception ex)
        {
            Log.Write($"Audio: {ex.Message}");
            _endpoint = null;
        }
    }

    private void OpenDefaultDevice()
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        try
        {
            if (enumerator.GetDefaultAudioEndpoint(0 /* render */, 1 /* multimedia */, out var device) != 0 || device is null)
            {
                _endpoint = null;
                return;
            }
            var iid = typeof(IAudioEndpointVolume).GUID;
            if (device.GetId(out var id) == 0 && id != AudioDeviceId)
            {
                AudioDeviceId = id;
                Version++;
            }
            device.Activate(ref iid, 23 /* CLSCTX_ALL */, 0, out object o);
            if (_endpoint is not null) Marshal.ReleaseComObject(_endpoint);
            _endpoint = (IAudioEndpointVolume)o;
            if (device.OpenPropertyStore(0, out var store) == 0 && store is not null)
            {
                var key = new Native.PROPERTYKEY(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
                if (store.GetValue(ref key, out var pv) == 0)
                {
                    if (pv.vt == 31 && pv.pointerValue != 0) AudioDevice = Marshal.PtrToStringUni(pv.pointerValue) ?? "";
                    Native.PropVariantClear(ref pv);
                }
                Marshal.ReleaseComObject(store);
            }
            Marshal.ReleaseComObject(device);
        }
        finally
        {
            Marshal.ReleaseComObject(enumerator);
        }
    }

    private static string? FriendlyName(IMMDevice device)
    {
        if (device.OpenPropertyStore(0, out var store) != 0 || store is null) return null;
        try
        {
            var key = new Native.PROPERTYKEY(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
            if (store.GetValue(ref key, out var pv) != 0) return null;
            string? name = pv.vt == 31 && pv.pointerValue != 0 ? Marshal.PtrToStringUni(pv.pointerValue) : null;
            Native.PropVariantClear(ref pv);
            return name;
        }
        finally
        {
            Marshal.ReleaseComObject(store);
        }
    }

    /// <summary>The outputs that are plugged in and enabled.</summary>
    public List<AudioOutput> Outputs() => Endpoints(0);

    /// <summary>The microphones that are plugged in and enabled.</summary>
    public List<AudioOutput> Inputs() => Endpoints(1);

    private List<AudioOutput> Endpoints(int flow)
    {
        var list = new List<AudioOutput>();
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        try
        {
            if (enumerator.EnumAudioEndpoints(flow, 1 /* active */, out var devices) != 0 || devices is null) return list;
            devices.GetCount(out uint n);
            for (uint i = 0; i < n; i++)
            {
                if (devices.Item(i, out var d) != 0 || d is null) continue;
                if (d.GetId(out var id) == 0) list.Add(new AudioOutput(id, FriendlyName(d) ?? id));
                Marshal.ReleaseComObject(d);
            }
            Marshal.ReleaseComObject(devices);
        }
        catch (Exception ex)
        {
            Log.Write($"Audio outputs: {ex.Message}");
        }
        finally
        {
            Marshal.ReleaseComObject(enumerator);
        }
        return list.OrderBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Sends all sound to this output, as choosing it in Windows' sound settings would.</summary>
    public void SetOutput(string id)
    {
        try
        {
            var policy = (IPolicyConfig)new PolicyConfigCom();
            for (int role = 0; role < 3; role++) policy.SetDefaultEndpoint(id, role); // console, multimedia, communications
            Marshal.ReleaseComObject(policy);
            _nextDeviceCheck = 0;
            _nextMicCheck = 0;
            PollAudio();
            PollMic();
            Version++;
        }
        catch (Exception ex)
        {
            Log.Write($"Audio output switch failed: {ex.Message}");
        }
    }

    public void SetVolume(float v)
    {
        if (_endpoint is null) return;
        var ctx = Guid.Empty;
        v = Math.Clamp(v, 0f, 1f);
        _endpoint.SetMasterVolumeLevelScalar(v, ref ctx);
        if (Muted && v > 0) _endpoint.SetMute(false, ref ctx);
        Volume = v;
        Version++;
    }

    public void ToggleMute()
    {
        if (_endpoint is null) return;
        var ctx = Guid.Empty;
        _endpoint.SetMute(!Muted, ref ctx);
        Muted = !Muted;
        Version++;
    }

    public string VolumeGlyph => Muted || Volume <= 0.001f ? Glyphs.Mute
        : Volume < 0.34f ? Glyphs.Volume1 : Volume < 0.67f ? Glyphs.Volume2 : Glyphs.Volume3;

    // ---------------------------------------------------------------- network

    private void PollNetwork()
    {
        try
        {
            var profile = NetworkInformation.GetInternetConnectionProfile();
            NetKind kind = NetKind.None;
            bool internet = false;
            int bars = 0;
            string ssid = "";
            if (profile is not null)
            {
                internet = profile.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.InternetAccess;
                if (profile.IsWlanConnectionProfile)
                {
                    kind = NetKind.Wifi;
                    ssid = profile.WlanConnectionProfileDetails?.GetConnectedSsid() ?? profile.ProfileName ?? "";
                    bars = profile.GetSignalBars() ?? 0;
                }
                else
                {
                    kind = NetKind.Ethernet;
                    ssid = profile.ProfileName ?? "";
                }
            }
            if (kind != Network || internet != Internet || bars != SignalBars || ssid != Ssid)
            {
                Network = kind; Internet = internet; SignalBars = bars; Ssid = ssid;
                Version++;
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Network: {ex.Message}");
        }
    }

    public string NetworkGlyph => Network switch
    {
        NetKind.Wifi => Glyphs.Wifi,
        NetKind.Ethernet => Glyphs.Ethernet,
        _ => Glyphs.Globe,
    };

    // ---------------------------------------------------------------- media

    private async Task InitMediaAsync()
    {
        try
        {
            _media = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _media.CurrentSessionChanged += (_, _) => _ = PollMediaAsync();
            await PollMediaAsync();
        }
        catch (Exception ex)
        {
            Log.Write($"Media controls unavailable: {ex.Message}");
        }
    }

    public async Task PollMediaAsync()
    {
        if (_media is null || _pretend) return;
        _mediaAgain = true; // whoever is at it now takes another look afterwards
        while (_mediaAgain && Interlocked.Exchange(ref _mediaBusy, 1) == 0)
        {
            _mediaAgain = false;
            await ReadMediaAsync();
            Interlocked.Exchange(ref _mediaBusy, 0);
        }
    }

    private async Task ReadMediaAsync()
    {
        try
        {
            var session = _media!.GetCurrentSession();
            if (session is null)
            {
                if (Media is not null) { Media = null; Version++; }
                return;
            }
            Hear(session);
            var props = await session.TryGetMediaPropertiesAsync();
            bool playing = session.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            string key = (props?.Title ?? "") + "\u0001" + (props?.Artist ?? "");
            if (key != _lastTrackKey)
            {
                _lastTrackKey = key;
                _lastArt = _lastCover = null;
                _lastColors = [];
                _artLooks = 0;
                _artSize = 0;
            }
            // Players often send the title first and the cover a moment later (until then there is
            // none, or still the last song's): it is looked at again, twice.
            if (_artLooks < 3)
            {
                _artLooks++;
                if (_artLooks < 3) _ = Task.Delay(_artLooks * 1100).ContinueWith(_ => PollMediaAsync());
                if (props?.Thumbnail is not null)
                {
                    try
                    {
                        using var stream = await props.Thumbnail.OpenReadAsync();
                        using var s = stream.AsStreamForRead();
                        using var ms = new MemoryStream();
                        await s.CopyToAsync(ms);
                        var file = ms.ToArray();
                        if (file.Length != _artSize)
                        {
                            _artSize = file.Length;
                            _lastArt = DecodeImage(file, 96);
                            _lastCover = DecodeImage(file, 360);
                            if (_lastArt is not null) _lastColors = CoverColors.Of(_lastArt.Pixels);
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Write($"Album art: {ex.Message}");
                    }
                }
            }
            double pos = 0, dur = 0;
            long at = Environment.TickCount64;
            try
            {
                var tl = session.GetTimelineProperties();
                dur = (tl.EndTime - tl.StartTime).TotalSeconds;
                pos = (tl.Position - tl.StartTime).TotalSeconds;
                // Players report the position only now and then: carry it forward from when it was taken.
                if (playing && tl.LastUpdatedTime.Year > 2000)
                    pos += Math.Clamp((DateTimeOffset.Now - tl.LastUpdatedTime).TotalSeconds, 0, dur);
            }
            catch
            {
                // Some players have no timeline.
            }
            var info = new MediaInfo(props?.Title ?? "", props?.Artist ?? "", playing, _lastArt, session.SourceAppUserModelId ?? "", pos, dur, at) { Cover = _lastCover, Colors = _lastColors };
            bool changed = Media is null || Media.Title != info.Title || Media.Artist != info.Artist || Media.Playing != info.Playing
                || !ReferenceEquals(Media.Art, info.Art) || Media.Source != info.Source;
            Media = info;
            if (changed) Version++;
        }
        catch (Exception ex)
        {
            Log.Write($"Media: {ex.Message}");
        }
    }

    public void MediaCommand(string cmd)
    {
        var session = _media?.GetCurrentSession();
        if (session is null) return;
        _ = cmd switch
        {
            "prev" => session.TrySkipPreviousAsync().AsTask(),
            "next" => session.TrySkipNextAsync().AsTask(),
            _ => session.TryTogglePlayPauseAsync().AsTask(),
        };
        Task.Delay(300).ContinueWith(_ => PollMediaAsync());
    }

    /// <summary>Decodes a PNG/JPEG into a square, premultiplied icon with WIC.</summary>
    private static IconImage? DecodeImage(byte[] data, int size)
    {
        using var wic = new IWICImagingFactory();
        using var pin = data.AsMemory().Pin(); // it is read from here until the end
        using var stream = wic.CreateStream(data);
        using var decoder = wic.CreateDecoderFromStream(stream, DecodeOptions.CacheOnLoad);
        using var frame = decoder.GetFrame(0);
        // Video stills are wide: the middle of them, not all of it squeezed.
        int fw = (int)frame.Size.Width, fh = (int)frame.Size.Height, side = Math.Min(fw, fh);
        if (side < 1) return null;
        using var clip = wic.CreateBitmapClipper();
        clip.Initialize(frame, new Vortice.Mathematics.RectI((fw - side) / 2, (fh - side) / 2, side, side));
        using var scaler = wic.CreateBitmapScaler();
        scaler.Initialize(clip, (uint)size, (uint)size, BitmapInterpolationMode.Fant);
        using var converter = wic.CreateFormatConverter();
        converter.Initialize(scaler, PixelFormat.Format32bppPBGRA, BitmapDitherType.None, null, 0, BitmapPaletteType.Custom);
        var pixels = new byte[size * size * 4];
        converter.CopyPixels((uint)(size * 4), pixels);
        return new IconImage(size, size, pixels);
    }

    // ---------------------------------------------------------------- power & startup

    public static void Lock() => Native.LockWorkStation();
    public static void Sleep() => Native.SetSuspendState(false, false, false);
    public static void SignOut() => Native.ExitWindowsEx(0 /* EWX_LOGOFF */, 0);
    public static void Restart() => Run("shutdown.exe", "/r /t 0");
    public static void ShutDown() => Run("shutdown.exe", "/s /hybrid /t 0");

    public static void Run(string file, string args = "")
    {
        try
        {
            Native.AllowSetForegroundWindow(-1);
            Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Write($"Could not run {file}: {ex.Message}");
        }
    }

    private static void Shell(string exe)
    {
        try
        {
            Native.AllowSetForegroundWindow(-1);
            UserLaunch.Program(exe, [], Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        }
        catch (Exception ex)
        {
            Log.Write($"Could not run {exe}: {ex.Message}");
        }
    }

    /// <summary>Opens a link, a Settings page or a Windows tool.</summary>
    public static void OpenUri(string uri)
    {
        if (!uri.StartsWith("http", StringComparison.OrdinalIgnoreCase)) 
        {
            // The command lines start with ordinary rights, like everything else from the launcher.
            string system = Environment.GetFolderPath(Environment.SpecialFolder.System);
            if (uri == "cmd") Shell(Path.Combine(system, "cmd.exe"));
            else if (uri == "powershell") Shell(Path.Combine(system, @"WindowsPowerShell\v1.0\powershell.exe"));
            else Run(uri);
            return;
        }
        try
        {
            Native.AllowSetForegroundWindow(-1);
            UserLaunch.Open(uri); // the browser never inherits administrator rights
        }
        catch (Exception ex)
        {
            Log.Write($"Could not open the browser: {ex.Message}");
        }
    }

    public static string UserDisplayName()
    {
        try
        {
            var sb = new System.Text.StringBuilder(256);
            uint size = (uint)sb.Capacity;
            if (Native.GetUserNameExW(3 /* NameDisplay */, sb, ref size) && sb.Length > 0) return sb.ToString();
        }
        catch { }
        return Environment.UserName;
    }

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private static (bool On, bool Admin)? _startup;
    private static readonly object _startupLock = new();

    /// <summary>
    /// Registers Glar to start at sign-in (or not). Called whenever settings change, so it
    /// only does something when the answer is new, and off the UI thread: Task Scheduler is slow.
    /// </summary>
    public static void SetStartWithWindows(bool on)
    {
        var want = (on, on && App.Settings.RunAsAdmin);
        if (_startup == want) return;
        _startup = want;
        Task.Run(() =>
        {
            lock (_startupLock) ApplyStartup(want.Item1, want.Item2);
        });
    }

    /// <summary>Leaves the registration as it is until the user changes the setting.</summary>
    public static void KeepStartup(bool on) => _startup = (on, on && App.Settings.RunAsAdmin);

    private static void ApplyStartup(bool on, bool admin)
    {
        try
        {
            // As administrator, a sign-in task starts Glar instead (the Run key can't elevate).
            // If there is no such task, the Run key stays: starting normally beats not starting.
            bool task = false;
            if (Elevation.IsSelfElevated)
            {
                if (admin) task = Elevation.CreateTask();
                else Elevation.DeleteTask();
            }
            else if (admin) task = Elevation.TaskExists();
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true) ?? Registry.CurrentUser.CreateSubKey(RunKey);
            if (on && !task && Environment.ProcessPath is { } exe) key.SetValue("Glar", $"\"{exe}\"");
            else key.DeleteValue("Glar", throwOnMissingValue: false);
        }
        catch (Exception ex)
        {
            Log.Write($"Startup setting: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_endpoint is not null) Marshal.ReleaseComObject(_endpoint);
        _endpoint = null;
    }
}

// ---------------------------------------------------------------- Core Audio COM

[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
internal class MMDeviceEnumeratorCom { }

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumerator
{
    [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
    [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    void Activate(ref Guid iid, int clsCtx, nint activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
    [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
    [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
}

[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceCollection
{
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int Item(uint index, out IMMDevice device);
}

/// <summary>Windows' own (unpublished, but stable since Windows 7) way to change the default audio device.</summary>
[ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
internal class PolicyConfigCom { }

[ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPolicyConfig
{
    [PreserveSig] int GetMixFormat(nint a, nint b);
    [PreserveSig] int GetDeviceFormat(nint a, int b, nint c);
    [PreserveSig] int ResetDeviceFormat(nint a);
    [PreserveSig] int SetDeviceFormat(nint a, nint b, nint c);
    [PreserveSig] int GetProcessingPeriod(nint a, int b, nint c, nint d);
    [PreserveSig] int SetProcessingPeriod(nint a, nint b);
    [PreserveSig] int GetShareMode(nint a, nint b);
    [PreserveSig] int SetShareMode(nint a, nint b);
    [PreserveSig] int GetPropertyValue(nint a, nint b, nint c);
    [PreserveSig] int SetPropertyValue(nint a, nint b, nint c);
    [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);
    [PreserveSig] int SetEndpointVisibility(nint a, int b);
}

[ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioEndpointVolume
{
    void RegisterControlChangeNotify(nint notify);
    void UnregisterControlChangeNotify(nint notify);
    void GetChannelCount(out uint count);
    void SetMasterVolumeLevel(float levelDb, ref Guid context);
    void SetMasterVolumeLevelScalar(float level, ref Guid context);
    void GetMasterVolumeLevel(out float levelDb);
    void GetMasterVolumeLevelScalar(out float level);
    void SetChannelVolumeLevel(uint channel, float levelDb, ref Guid context);
    void SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
    void GetChannelVolumeLevel(uint channel, out float levelDb);
    void GetChannelVolumeLevelScalar(uint channel, out float level);
    void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
    void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
}
