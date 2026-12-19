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

    /// <summary>Keep the frame before the latest too (the genie needs a window's last picture).</summary>
    public bool KeepPrevious;
    public ID3D11Texture2D? Previous { get; private set; }
    /// <summary>TickCount64 when the latest frame was copied.</summary>
    public long LatestTick { get; private set; }

    /// <summary>
    /// The newest frame taken before <paramref name="eventTime"/> (GetTickCount ms): a window
    /// that just minimised is still in it.
    /// </summary>
    public ID3D11Texture2D? FrameBefore(uint eventTime)
    {
        if (Previous is not null && (int)((uint)LatestTick - eventTime) >= 0) return Previous;
        return Desktop;
    }

    // What changed on screen since the panels last looked (output-local px). The dock
    // only needs a new frame when something changes behind it, not anywhere on screen.
    private readonly List<RawRect> _dirty = new();
    private bool _allDirty = true;
    private RawRect[] _rectBuf = new RawRect[64];
    private OutduplMoveRect[] _moveBuf = new OutduplMoveRect[16];

    /// <summary>True if anything changed inside the rectangle (output-local px) since <see cref="ClearDirty"/>.</summary>
    public bool Touches(RawRect r)
    {
        if (_allDirty) return true;
        foreach (var d in _dirty)
        {
            if (d.Left < r.Right && d.Right > r.Left && d.Top < r.Bottom && d.Bottom > r.Top) return true;
        }
        return false;
    }

    public void ClearDirty()
    {
        _dirty.Clear();
        _allDirty = false;
    }

    private unsafe void CollectChanges(OutduplFrameInfo info)
    {
        if (_allDirty) return;
        if (info.TotalMetadataBufferSize == 0 || _dirty.Count > 256)
        {
            _allDirty = true;
            return;
        }
        try
        {
            uint need;
            var hr = _duplication!.GetFrameMoveRects((uint)(_moveBuf.Length * sizeof(OutduplMoveRect)), _moveBuf, out need);
            if (hr.Code == unchecked((int)0x887A0003)) // DXGI_ERROR_MORE_DATA
            {
                _moveBuf = new OutduplMoveRect[need / sizeof(OutduplMoveRect) + 8];
                hr = _duplication.GetFrameMoveRects((uint)(_moveBuf.Length * sizeof(OutduplMoveRect)), _moveBuf, out need);
            }
            if (hr.Failure) { _allDirty = true; return; }
            for (int i = 0; i < need / sizeof(OutduplMoveRect); i++)
            {
                var m = _moveBuf[i];
                var dst = m.DestinationRect;
                _dirty.Add(dst);
                _dirty.Add(new RawRect(m.SourcePoint.X, m.SourcePoint.Y, m.SourcePoint.X + dst.Right - dst.Left, m.SourcePoint.Y + dst.Bottom - dst.Top));
            }

            hr = _duplication.GetFrameDirtyRects((uint)(_rectBuf.Length * sizeof(RawRect)), _rectBuf, out need);
            if (hr.Code == unchecked((int)0x887A0003))
            {
                _rectBuf = new RawRect[need / sizeof(RawRect) + 16];
                hr = _duplication.GetFrameDirtyRects((uint)(_rectBuf.Length * sizeof(RawRect)), _rectBuf, out need);
            }
            if (hr.Failure) { _allDirty = true; return; }
            for (int i = 0; i < need / sizeof(RawRect); i++) _dirty.Add(_rectBuf[i]);
        }
        catch
        {
            // Some versions throw for a full buffer instead of returning MORE_DATA: grow for next time.
            if (_rectBuf.Length < 4096) _rectBuf = new RawRect[_rectBuf.Length * 2];
            if (_moveBuf.Length < 1024) _moveBuf = new OutduplMoveRect[_moveBuf.Length * 2];
            _allDirty = true;
        }
    }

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
            _allDirty = true;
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
            if (KeepPrevious)
            {
                var fd = frame.Description;
                if (Previous is null || Previous.Description.Width != fd.Width || Previous.Description.Height != fd.Height || Previous.Description.Format != fd.Format)
                {
                    Previous?.Dispose();
                    Previous = CreateFrameTexture(fd);
                }
                (Desktop, Previous) = (Previous, Desktop);
            }
            else if (Previous is not null)
            {
                Previous.Dispose();
                Previous = null;
            }
            _context.CopyResource(Desktop!, frame);
            LatestTick = Environment.TickCount64;
            HasImage = true;
            CollectChanges(info);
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

        Desktop = CreateFrameTexture(frameDesc);
    }

    private ID3D11Texture2D CreateFrameTexture(Texture2DDescription frameDesc)
    {
        return _device.CreateTexture2D(new Texture2DDescription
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
        Previous?.Dispose();
        Previous = null;
        _output.Dispose();
    }
}
