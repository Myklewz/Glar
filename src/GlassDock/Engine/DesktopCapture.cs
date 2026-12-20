using System.Runtime.InteropServices;
using Vortice;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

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
        _rotation = desc.Rotation is ModeRotation.Rotate90 or ModeRotation.Rotate180 or ModeRotation.Rotate270 ? desc.Rotation : ModeRotation.Identity;
        if (_rotation != ModeRotation.Identity) Log.Write($"Monitor at {Bounds.Left},{Bounds.Top} is rotated ({_rotation}): its image is turned upright");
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
            var fd = Upright(frame.Description);
            EnsureDesktopTexture(fd);
            if (KeepPrevious)
            {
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
            if (_rotation == ModeRotation.Identity)
            {
                _context.CopyResource(Desktop!, frame);
                CollectChanges(info);
            }
            else
            {
                TurnUpright(frame);
                _allDirty = true; // the change rectangles are sideways too: just say everything changed
            }
            LatestTick = Environment.TickCount64;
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

        Desktop = CreateFrameTexture(frameDesc);
    }

    // ------------------------------------------------------------------ rotated monitors

    // A portrait (rotated) monitor hands over its image the way the panel scans it, i.e.
    // sideways. It is turned upright here, on the graphics card, so everything else can
    // treat it like any other screen.
    private readonly ModeRotation _rotation;
    private ID3D11Texture2D? _raw;
    private ID3D11ShaderResourceView? _rawSrv;
    private ID3D11VertexShader? _turnVs;
    private ID3D11PixelShader? _turnPs;
    private ID3D11Buffer? _turnConstants;
    private ID3D11SamplerState? _turnSampler;

    private const string TurnShader = @"
cbuffer C : register(b0) { float4 Rot; };
Texture2D Src : register(t0);
SamplerState Smp : register(s0);
void VSMain(uint id : SV_VertexID, out float4 pos : SV_Position, out float2 uv : TEXCOORD0)
{
    uv = float2((id << 1) & 2, id & 2);
    pos = float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
}
float4 PSMain(float4 pos : SV_Position, float2 uv : TEXCOORD0) : SV_Target
{
    float2 s = uv;
    if (Rot.x == 1) s = float2(uv.y, 1 - uv.x);          // 90
    else if (Rot.x == 2) s = float2(1 - uv.x, 1 - uv.y); // 180
    else if (Rot.x == 3) s = float2(1 - uv.y, uv.x);     // 270
    return Src.SampleLevel(Smp, s, 0);
}";

    /// <summary>The frame's description as the desktop sees it (width and height swapped when on its side).</summary>
    private Texture2DDescription Upright(Texture2DDescription d)
    {
        if (_rotation is ModeRotation.Rotate90 or ModeRotation.Rotate270) (d.Width, d.Height) = (d.Height, d.Width);
        return d;
    }

    private void TurnUpright(ID3D11Texture2D frame)
    {
        var fd = frame.Description;
        if (_raw is null || _raw.Description.Width != fd.Width || _raw.Description.Height != fd.Height || _raw.Description.Format != fd.Format)
        {
            _rawSrv?.Dispose();
            _raw?.Dispose();
            _raw = _device.CreateTexture2D(new Texture2DDescription
            {
                Width = fd.Width, Height = fd.Height, MipLevels = 1, ArraySize = 1, Format = fd.Format,
                SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
            });
            _rawSrv = _device.CreateShaderResourceView(_raw);
        }
        if (_turnVs is null)
        {
            _turnVs = _device.CreateVertexShader(Compiler.Compile(TurnShader, "VSMain", "Turn.hlsl", "vs_4_0", ShaderFlags.OptimizationLevel3).Span);
            _turnPs = _device.CreatePixelShader(Compiler.Compile(TurnShader, "PSMain", "Turn.hlsl", "ps_4_0", ShaderFlags.OptimizationLevel3).Span);
            _turnConstants = _device.CreateBuffer(new BufferDescription(16, BindFlags.ConstantBuffer, ResourceUsage.Default));
            _turnSampler = _device.CreateSamplerState(new SamplerDescription(Filter.MinMagMipPoint, TextureAddressMode.Clamp, TextureAddressMode.Clamp, TextureAddressMode.Clamp));
            float r = _rotation switch { ModeRotation.Rotate90 => 1, ModeRotation.Rotate180 => 2, _ => 3 };
            var rot = new System.Numerics.Vector4(r, 0, 0, 0);
            _context.UpdateSubresource(in rot, _turnConstants);
        }
        _context.CopyResource(_raw, frame);

        var dd = Desktop!.Description;
        using var rtv = _device.CreateRenderTargetView(Desktop);
        _context.OMSetRenderTargets(rtv);
        _context.OMSetBlendState(null);
        _context.RSSetState(null);
        _context.RSSetViewport(new Viewport(0, 0, dd.Width, dd.Height));
        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _context.IASetInputLayout(null);
        _context.VSSetShader(_turnVs);
        _context.PSSetShader(_turnPs);
        _context.PSSetConstantBuffer(0, _turnConstants!);
        _context.PSSetShaderResource(0, _rawSrv!);
        _context.PSSetSampler(0, _turnSampler!);
        _context.Draw(3, 0);
        _context.PSSetShaderResource(0, null!);
        _context.OMSetRenderTargets((ID3D11RenderTargetView)null!);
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
            BindFlags = _rotation == ModeRotation.Identity ? BindFlags.None : BindFlags.RenderTarget,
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
        _rawSrv?.Dispose(); _raw?.Dispose();
        _turnVs?.Dispose(); _turnPs?.Dispose(); _turnConstants?.Dispose(); _turnSampler?.Dispose();
        _output.Dispose();
    }
}
