using System.Management;
using System.Runtime.InteropServices;

namespace Glar;

/// <summary>
/// Screen brightness: a laptop's own panel through WMI, an external monitor over DDC/CI.
/// Monitors answer slowly (tens of milliseconds), so all of it runs off the UI thread and
/// only the latest value asked for is sent.
/// </summary>
internal sealed class Brightness
{
    public bool Available { get; private set; }
    /// <summary>0…100.</summary>
    public int Value { get; private set; } = 50;
    public int Version { get; private set; }

    private nint _monitor;
    private bool _wmi;
    private int _pending = -1;
    private int _busy;

    /// <summary>Reads the brightness of the monitor the dock is on.</summary>
    public void Refresh(nint monitor)
    {
        _monitor = monitor;
        Task.Run(() =>
        {
            try
            {
                if (ReadWmi() is int w) { _wmi = true; Publish(true, w); return; }
                _wmi = false;
                if (ReadDdc(monitor) is int d) { Publish(true, d); return; }
                Publish(false, Value);
            }
            catch (Exception ex)
            {
                Log.Write($"Brightness: {ex.Message}");
                Publish(false, Value);
            }
        });
    }

    private void Publish(bool available, int value)
    {
        if (available == Available && value == Value) return;
        Available = available;
        Value = value;
        Version++;
    }

    public void Set(int value)
    {
        value = Math.Clamp(value, 0, 100);
        Value = value;
        Version++;
        Interlocked.Exchange(ref _pending, value);
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        Task.Run(() =>
        {
            try
            {
                int v;
                while ((v = Interlocked.Exchange(ref _pending, -1)) >= 0)
                {
                    if (_wmi) WriteWmi(v);
                    else WriteDdc(_monitor, v);
                }
            }
            catch (Exception ex)
            {
                Log.Write($"Brightness: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _busy, 0);
                // A value that arrived just as the loop ended still has to go out.
                int late = Volatile.Read(ref _pending);
                if (late >= 0) Set(late);
            }
        });
    }

    // ---------------------------------------------------------------- laptop panels (WMI)

    private static int? ReadWmi()
    {
        try
        {
            using var s = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active=TRUE");
            foreach (ManagementObject o in s.Get())
            {
                using (o) return Convert.ToInt32(o["CurrentBrightness"]);
            }
        }
        catch (ManagementException)
        {
            // no built-in panel
        }
        return null;
    }

    private static void WriteWmi(int v)
    {
        using var s = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM WmiMonitorBrightnessMethods WHERE Active=TRUE");
        foreach (ManagementObject o in s.Get())
        {
            using (o) o.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)v });
        }
    }

    // ---------------------------------------------------------------- external monitors (DDC/CI)

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PHYSICAL_MONITOR
    {
        public nint Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
    }

    [DllImport("dxva2.dll")] private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint hmon, out uint count);
    [DllImport("dxva2.dll")] private static extern bool GetPhysicalMonitorsFromHMONITOR(nint hmon, uint count, [Out] PHYSICAL_MONITOR[] monitors);
    [DllImport("dxva2.dll")] private static extern bool DestroyPhysicalMonitors(uint count, PHYSICAL_MONITOR[] monitors);
    [DllImport("dxva2.dll")] private static extern bool GetMonitorBrightness(nint h, out uint min, out uint current, out uint max);
    [DllImport("dxva2.dll")] private static extern bool SetMonitorBrightness(nint h, uint value);

    private static T? WithMonitors<T>(nint hmon, Func<PHYSICAL_MONITOR[], T?> f)
    {
        if (hmon == 0 || !GetNumberOfPhysicalMonitorsFromHMONITOR(hmon, out uint n) || n == 0) return default;
        var arr = new PHYSICAL_MONITOR[n];
        if (!GetPhysicalMonitorsFromHMONITOR(hmon, n, arr)) return default;
        try
        {
            return f(arr);
        }
        finally
        {
            DestroyPhysicalMonitors(n, arr);
        }
    }

    private static int? ReadDdc(nint hmon) => WithMonitors<int?>(hmon, arr =>
    {
        foreach (var m in arr)
        {
            if (GetMonitorBrightness(m.Handle, out uint min, out uint cur, out uint max) && max > min)
                return (int)Math.Round((cur - min) * 100.0 / (max - min));
        }
        return null;
    });

    private static void WriteDdc(nint hmon, int v) => WithMonitors<bool>(hmon, arr =>
    {
        foreach (var m in arr)
        {
            if (GetMonitorBrightness(m.Handle, out uint min, out _, out uint max) && max > min)
                SetMonitorBrightness(m.Handle, (uint)Math.Round(min + (max - min) * v / 100.0));
        }
        return true;
    });
}
