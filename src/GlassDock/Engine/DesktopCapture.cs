using Vortice;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace GlassDock;

internal enum CaptureResult
{
    NoChange,
    NewImage,
}

/// <summary>
/// Keeps an up-to-date GPU copy of one monitor using the Desktop Duplication
/// API. The image never leaves the graphics card.
///
/// Windows marked with WDA_EXCLUDEFROMCAPTURE (the dock itself) are left out of
/// this image, so it shows exactly what is behind the glass.
/// </summary>
internal sealed class DesktopCapture : IDisposable
{
    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly IDXGIOutput1 _output;
    private IDXGIOutputDuplication? _duplication;
    private long _nextRetryTicks;
    private int _retryDelay = 125;

    /// <summary>The latest full image of the monitor (output-local coordinates).</summary>
    public ID3D11Texture2D? Desktop { get; private set; }

    /// <summary>The monitor's rectangle in virtual-desktop coordinates.</summary>
    public RawRect Bounds { get; }

    public bool HasImage { get; private set; }

    private bool _paused;

    /// <summary>Releases the duplication while a fullscreen game runs, and restarts it afterwards.</summary>
    public void SetPaused(bool paused)
    {
        _paused = paused;
        if (paused)
        {
            _duplication?.Dispose();
            _duplication = null;
        }
        else
        {
            _nextRetryTicks = 0;
        }
    }

    public DesktopCapture(ID3D11Device device, ID3D11DeviceContext context, IDXGIOutput1 output)
    {
        _device = device;
        _context = context;
        _output = output;
        var desc = output.Description;
        Bounds = desc.DesktopCoordinates;
        if (desc.Rotation is not (ModeRotation.Identity or ModeRotation.Unspecified))
        {
            Log.Write($"Monitor is rotated ({desc.Rotation}). Rotated monitors are not supported yet, so the glass will look wrong.");
        }
        TryStart();
    }

    private void TryStart()
    {
        try
        {
            _duplication = _output.DuplicateOutput(_device);
        }
        catch (Exception ex)
        {
            // This fails for a moment on the secure desktop (UAC, Ctrl+Alt+Del), during
            // mode switches and while a fullscreen-exclusive game owns the screen.
            _duplication = null;
            _retryDelay = Math.Min(_retryDelay * 2, 4000);
            _nextRetryTicks = Environment.TickCount64 + _retryDelay;
            if (_retryDelay <= 500) Log.Write($"Desktop duplication unavailable, retrying: {ex.Message}");
        }
    }

    /// <summary>Waits up to <paramref name="timeoutMs"/> for the screen to change and copies the new image.</summary>
    public CaptureResult Update(uint timeoutMs)
    {
        if (_paused)
        {
            return CaptureResult.NoChange;
        }
        if (_duplication is null)
        {
            if (Environment.TickCount64 < _nextRetryTicks)
            {
                return CaptureResult.NoChange;
            }
            TryStart();
            if (_duplication is null)
            {
                return CaptureResult.NoChange;
            }
        }

        var hr = _duplication.AcquireNextFrame(timeoutMs, out OutduplFrameInfo info, out IDXGIResource? resource);
        if (hr == Vortice.DXGI.ResultCode.WaitTimeout)
        {
            return CaptureResult.NoChange;
        }
        if (hr.Failure)
        {
            // Usually ACCESS_LOST: a resolution or mode change, or the secure desktop.
            // Throw the duplication away and start a new one.
            if (_retryDelay <= 250) Log.Write($"Desktop duplication lost (0x{hr.Code:X8}), restarting it.");
            resource?.Dispose();
            _duplication.Dispose();
            _duplication = null;
            _retryDelay = Math.Min(_retryDelay * 2, 4000);
            _nextRetryTicks = Environment.TickCount64 + _retryDelay;
            return CaptureResult.NoChange;
        }

        try
        {
            // LastPresentTime == 0 means only the mouse moved: no new image.
            if (resource is null || (info.LastPresentTime == 0 && HasImage))
            {
                return CaptureResult.NoChange;
            }

            _retryDelay = 125;
            using var frame = resource.QueryInterface<ID3D11Texture2D>();
            EnsureDesktopTexture(frame.Description);
            _context.CopyResource(Desktop!, frame);
            HasImage = true;
            return CaptureResult.NewImage;
        }
        finally
        {
            resource?.Dispose();
            _duplication.ReleaseFrame();
        }
    }

    private void EnsureDesktopTexture(Texture2DDescription frameDesc)
    {
        if (Desktop is not null)
        {
            var d = Desktop.Description;
            if (d.Width == frameDesc.Width && d.Height == frameDesc.Height && d.Format == frameDesc.Format)
            {
                return;
            }
            Desktop.Dispose();
        }

        Desktop = _device.CreateTexture2D(new Texture2DDescription
        {
            Width = frameDesc.Width,
            Height = frameDesc.Height,
            MipLevels = 1,
            ArraySize = 1,
            Format = frameDesc.Format,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.None,
            MiscFlags = ResourceOptionFlags.None,
        });
    }

    public void Dispose()
    {
        _duplication?.Dispose();
        _duplication = null;
        Desktop?.Dispose();
        Desktop = null;
        _output.Dispose();
    }
}
