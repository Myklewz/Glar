using System.Runtime.InteropServices;

namespace Glar;

/// <summary>
/// How the music sounds at the moment, as a few bars from low to high. It listens to what the
/// speakers play (nothing is recorded or kept), and only while something on screen asks.
/// </summary>
internal static class Spectrum
{
    public const int Count = 8;
    private static readonly float[] _bands = new float[Count];
    private static long _wanted;
    private static int _running;
    /// <summary>For tools/try.ps1, where there are no speakers.</summary>
    internal static bool Pretend;

    /// <summary>How loud each band is, 0…1. Asking keeps it listening for another moment.</summary>
    public static float Band(int i)
    {
        if (Pretend) return 0.5f + 0.45f * MathF.Sin(Environment.TickCount64 / (190f + 37 * i) + i * 1.7f);
        Volatile.Write(ref _wanted, Environment.TickCount64);
        if (Interlocked.CompareExchange(ref _running, 1, 0) == 0)
            new Thread(Listen) { IsBackground = true, Name = "Spectrum" }.Start();
        return Volatile.Read(ref _bands[Math.Clamp(i, 0, Count - 1)]);
    }

    /// <summary>The beat: the lowest bands together.</summary>
    public static float Bass => (Band(0) + Band(1)) / 2;

    private static bool Wanted => Environment.TickCount64 - Volatile.Read(ref _wanted) < 1500;

    private static void Listen()
    {
        try
        {
            while (Wanted)
            {
                try { Session(); }
                catch (Exception ex)
                {
                    Log.Write($"Spectrum: {ex.Message}"); // no speakers, or they were unplugged
                    for (int i = 0; i < 30 && Wanted; i++) { Fade(); Thread.Sleep(100); }
                }
            }
        }
        finally
        {
            Array.Clear(_bands);
            _running = 0;
        }
    }

    private static void Fade()
    {
        for (int i = 0; i < Count; i++) _bands[i] *= 0.6f;
    }

    private static void Session()
    {
        var devices = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        IMMDevice? device = null;
        IAudioClient? client = null;
        IAudioCaptureClient? capture = null;
        nint format = 0;
        try
        {
            if (devices.GetDefaultAudioEndpoint(0 /* render */, 1 /* multimedia */, out device) < 0 || device is null) throw new InvalidOperationException("no speakers");
            device.GetId(out string id);
            var iid = typeof(IAudioClient).GUID;
            device.Activate(ref iid, 23 /* CLSCTX_ALL */, 0, out object o);
            client = (IAudioClient)o;
            Marshal.ThrowExceptionForHR(client.GetMixFormat(out format));
            short tag = Marshal.ReadInt16(format), channels = Marshal.ReadInt16(format, 2), bits = Marshal.ReadInt16(format, 14);
            int rate = Marshal.ReadInt32(format, 4);
            // The mix is always 32-bit float in practice; 16-bit is there for old drivers.
            bool isFloat = bits == 32 && (tag == 3 || tag == -2);
            if (!isFloat && bits != 16) throw new NotSupportedException($"{bits}-bit sound");
            Marshal.ThrowExceptionForHR(client.Initialize(0 /* shared */, 0x00020000 /* LOOPBACK */, 2_000_000, 0, format, 0));
            var cap = typeof(IAudioCaptureClient).GUID;
            Marshal.ThrowExceptionForHR(client.GetService(ref cap, out object c));
            capture = (IAudioCaptureClient)c;
            Marshal.ThrowExceptionForHR(client.Start());

            var ring = new float[Analyser.Size];
            int at = 0;
            var analyser = new Analyser(rate);
            long quiet = Environment.TickCount64, nextDevice = quiet + 3000;
            while (Wanted)
            {
                Thread.Sleep(15);
                bool any = false;
                while (capture.GetNextPacketSize(out uint frames) >= 0 && frames > 0)
                {
                    Marshal.ThrowExceptionForHR(capture.GetBuffer(out nint data, out frames, out uint flags, out _, out _));
                    any = true;
                    unsafe
                    {
                        for (uint i = 0; i < frames; i++)
                        {
                            float v = 0;
                            if ((flags & 2 /* silent */) == 0)
                                for (int k = 0; k < channels; k++)
                                    v += isFloat ? ((float*)data)[i * channels + k] : ((short*)data)[i * channels + k] / 32768f;
                            ring[at] = v / Math.Max((short)1, channels);
                            at = (at + 1) % ring.Length;
                        }
                    }
                    capture.ReleaseBuffer(frames);
                }
                long now = Environment.TickCount64;
                if (any) quiet = now;
                if (now - quiet > 60) Fade(); // nothing playing: Windows sends nothing at all
                else analyser.Run(ring, at, _bands);
                if (now < nextDevice) continue;
                nextDevice = now + 3000;
                // Sound moved to other speakers: follow it.
                if (devices.GetDefaultAudioEndpoint(0, 1, out var current) < 0 || current is null) return;
                current.GetId(out string other);
                Marshal.ReleaseComObject(current);
                if (other != id) return;
            }
            client.Stop();
        }
        finally
        {
            if (format != 0) Marshal.FreeCoTaskMem(format);
            if (capture is not null) Marshal.ReleaseComObject(capture);
            if (client is not null) Marshal.ReleaseComObject(client);
            if (device is not null) Marshal.ReleaseComObject(device);
            Marshal.ReleaseComObject(devices);
        }
    }

    /// <summary>Turns the last moment of sound into bars.</summary>
    internal sealed class Analyser
    {
        public const int Size = 2048;
        private readonly float[] _re = new float[Size], _im = new float[Size], _window = new float[Size];
        private readonly int[] _edges = new int[Count + 1];
        private float _peak = 0.02f;

        public Analyser(int rate)
        {
            for (int i = 0; i < Size; i++) _window[i] = 0.5f - 0.5f * MathF.Cos(2 * MathF.PI * i / Size);
            // From 40 Hz to 12 kHz in equal steps to the ear.
            for (int i = 0; i <= Count; i++)
                _edges[i] = Math.Clamp((int)MathF.Round(40 * MathF.Pow(300, i / (float)Count) * Size / rate), 1, Size / 2 - 1);
            for (int i = 1; i <= Count; i++) _edges[i] = Math.Max(_edges[i], _edges[i - 1] + 1);
        }

        public void Run(float[] ring, int start, float[] bands)
        {
            for (int i = 0; i < Size; i++) { _re[i] = ring[(start + i) % Size] * _window[i]; _im[i] = 0; }
            Transform(_re, _im);
            Span<float> level = stackalloc float[Count];
            float top = 0;
            for (int b = 0; b < Count; b++)
            {
                float e = 0;
                for (int k = _edges[b]; k < _edges[b + 1]; k++) e = MathF.Max(e, MathF.Sqrt(_re[k] * _re[k] + _im[k] * _im[k]));
                // High notes carry less energy than they seem to.
                level[b] = e / Size * (1 + b * 0.55f);
                top = MathF.Max(top, level[b]);
            }
            // Quiet music moves as much as loud music: measured against the loudest of late.
            _peak = MathF.Max(MathF.Max(_peak * 0.9985f, top), 0.0015f);
            for (int b = 0; b < Count; b++)
            {
                float v = MathF.Pow(Math.Clamp(level[b] / _peak, 0, 1), 0.7f), was = bands[b];
                bands[b] = v > was ? was + (v - was) * 0.65f : was + (v - was) * 0.16f; // up at once, down gently
            }
        }

        /// <summary>A Fourier transform in place; the length is a power of two.</summary>
        public static void Transform(float[] re, float[] im)
        {
            int n = re.Length;
            for (int i = 1, j = 0; i < n; i++)
            {
                int bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j ^= bit;
                if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
            }
            for (int len = 2; len <= n; len <<= 1)
            {
                float a = -2 * MathF.PI / len, wr = MathF.Cos(a), wi = MathF.Sin(a);
                for (int i = 0; i < n; i += len)
                {
                    float cr = 1, ci = 0;
                    for (int k = 0; k < len / 2; k++)
                    {
                        int p = i + k, q = p + len / 2;
                        float tr = re[q] * cr - im[q] * ci, ti = re[q] * ci + im[q] * cr;
                        re[q] = re[p] - tr; im[q] = im[p] - ti;
                        re[p] += tr; im[p] += ti;
                        (cr, ci) = (cr * wr - ci * wi, cr * wi + ci * wr);
                    }
                }
            }
        }
    }
}

[ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioClient
{
    [PreserveSig] int Initialize(int shareMode, uint flags, long bufferDuration, long periodicity, nint format, nint session);
    [PreserveSig] int GetBufferSize(out uint frames);
    [PreserveSig] int GetStreamLatency(out long latency);
    [PreserveSig] int GetCurrentPadding(out uint frames);
    [PreserveSig] int IsFormatSupported(int shareMode, nint format, out nint closest);
    [PreserveSig] int GetMixFormat(out nint format);
    [PreserveSig] int GetDevicePeriod(out long usual, out long least);
    [PreserveSig] int Start();
    [PreserveSig] int Stop();
    [PreserveSig] int Reset();
    [PreserveSig] int SetEventHandle(nint handle);
    [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
}

[ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioCaptureClient
{
    [PreserveSig] int GetBuffer(out nint data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpc);
    [PreserveSig] int ReleaseBuffer(uint frames);
    [PreserveSig] int GetNextPacketSize(out uint frames);
}
