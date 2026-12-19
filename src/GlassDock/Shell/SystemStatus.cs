using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Vortice.WIC;
using Windows.Media.Control;
using Windows.Networking.Connectivity;

namespace GlassDock;

/// <summary>
/// Volume, network, battery and now-playing media, refreshed in the background.
/// Also power actions and start-with-Windows.
/// </summary>
internal sealed class SystemStatus : IDisposable
{
    // ---------------------------------------------------------------- audio

    public float Volume { get; private set; } = 0.5f;
    public bool Muted { get; private set; }
    public string AudioDevice { get; private set; } = "";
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

    public sealed record MediaInfo(string Title, string Artist, bool Playing, IconImage? Art);
    public volatile MediaInfo? Media;
    private GlobalSystemMediaTransportControlsSessionManager? _media;
    private string _lastTrackKey = "";
    private IconImage? _lastArt;
    private int _mediaBusy;

    public int Version { get; private set; }
    private long _nextSlow;

    public void Start()
    {
        _ = InitMediaAsync();
        PollSlow();
    }

    /// <summary>Called a few times a second from the UI thread.</summary>
    public void Poll()
    {
        float oldVol = Volume; bool oldMute = Muted;
        PollAudio();
        if (MathF.Abs(oldVol - Volume) > 0.001f || oldMute != Muted) Version++;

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
            await PollMediaAsync();
        }
        catch (Exception ex)
        {
            Log.Write($"Media controls unavailable: {ex.Message}");
        }
    }

    public async Task PollMediaAsync()
    {
        if (_media is null || Interlocked.Exchange(ref _mediaBusy, 1) == 1) return;
        try
        {
            var session = _media.GetCurrentSession();
            if (session is null)
            {
                if (Media is not null) { Media = null; Version++; }
                return;
            }
            var props = await session.TryGetMediaPropertiesAsync();
            bool playing = session.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            string key = (props?.Title ?? "") + "\u0001" + (props?.Artist ?? "");
            if (key != _lastTrackKey)
            {
                _lastTrackKey = key;
                _lastArt = null;
                if (props?.Thumbnail is not null)
                {
                    try
                    {
                        using var stream = await props.Thumbnail.OpenReadAsync();
                        using var s = stream.AsStreamForRead();
                        using var ms = new MemoryStream();
                        await s.CopyToAsync(ms);
                        _lastArt = DecodeImage(ms.ToArray(), 96);
                    }
                    catch (Exception ex)
                    {
                        Log.Write($"Album art: {ex.Message}");
                    }
                }
            }
            var info = new MediaInfo(props?.Title ?? "", props?.Artist ?? "", playing, _lastArt);
            if (Media is null || Media.Title != info.Title || Media.Artist != info.Artist || Media.Playing != info.Playing || !ReferenceEquals(Media.Art, info.Art))
            {
                Media = info;
                Version++;
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Media: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _mediaBusy, 0);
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
        using var stream = wic.CreateStream(data);
        using var decoder = wic.CreateDecoderFromStream(stream, DecodeOptions.CacheOnLoad);
        using var frame = decoder.GetFrame(0);
        using var scaler = wic.CreateBitmapScaler();
        scaler.Initialize(frame, (uint)size, (uint)size, BitmapInterpolationMode.Fant);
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

    public static void OpenUri(string uri) => Run(uri);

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

    public static void SetStartWithWindows(bool on)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true) ?? Registry.CurrentUser.CreateSubKey(RunKey);
            if (on && Environment.ProcessPath is { } exe) key.SetValue("GlassDock", $"\"{exe}\"");
            else key.DeleteValue("GlassDock", throwOnMissingValue: false);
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
    [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out nint devices);
    [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    void Activate(ref Guid iid, int clsCtx, nint activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
    [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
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
