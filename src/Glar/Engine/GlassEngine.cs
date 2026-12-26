using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using Vortice;
using Vortice.D3DCompiler;
using Vortice.Direct2D1;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;
using FeatureLevel = Vortice.Direct3D.FeatureLevel;
using Filter = Vortice.Direct3D11.Filter;
using D2DAlphaMode = Vortice.DCommon.AlphaMode;
using D2DPixelFormat = Vortice.DCommon.PixelFormat;

namespace Glar;

/// <summary>
/// Owns the GPU and draws every glass panel. All on the UI thread.
///
/// For each panel, every time it changes:
///   1. the area of the screen behind it is copied from the desktop capture and
///      mip-mapped (cheap blur);
///   2. Glass.hlsl draws the glass into the panel's transparent swap chain;
///   3. the panel's view draws its content (icons, text) on top with Direct2D;
///   4. DirectComposition shows the result, and fades and zooms it for open
///      and close animations.
/// </summary>
internal sealed partial class GlassEngine : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct GlassConstants // must match the cbuffer in Glass.hlsl
    {
        public Vector2 WindowSize, CaptureOrigin, CaptureSize, GlassCenter, GlassHalfSize;
        public float CornerRadius, Bevel, Thickness, Ior;
        public float Refraction, Dispersion, Frost, Scale;
        public float Tint, Saturation, Reflection, Specular;
        public float ShadowAlpha, ShadowRadius;
        public Vector2 LightDir;
        public float Opacity, Sheen;
        public Vector3 TintColor;
        public float RimLight;
        public Vector2 Cursor;
        public float CursorRadius, CursorAmount;
        public Vector2 RippleAt;
        public float RippleAge, GlowCount;
        public fixed float Glow[GlassFx.MaxGlows * 4];
        public fixed float GlowColor[GlassFx.MaxGlows * 4];
        public float BumpCount, BumpPad1, BumpPad2, BumpPad3;
        public fixed float BumpRect[MaxBumps * 4];
        public fixed float BumpShape[MaxBumps * 4];
        public fixed float BumpTint[MaxBumps * 4];
    }

    /// <summary>Glass shapes per panel: raised buttons and tiles, pressed-in wells.</summary>
    public const int MaxBumps = 48;

    private IDXGIFactory2? _factory;
    private ID3D11Device? _device;

    /// <summary>Graphics card memory this process uses right now, in MB (-1 if unknown).</summary>
    public long GpuMemoryMB
    {
        get
        {
            try
            {
                if (_device is null) return -1;
                using var dxgi = _device.QueryInterface<IDXGIDevice>();
                using var adapter = dxgi.GetAdapter();
                using var a3 = adapter.QueryInterface<IDXGIAdapter3>();
                var info = a3.QueryVideoMemoryInfo(0, MemorySegmentGroup.Local);
                return (long)(info.CurrentUsage / 1048576);
            }
            catch { return -1; }
        }
    }
    private ID3D11DeviceContext? _context;
    private DesktopCapture? _capture;
    private ID3D11VertexShader? _vs;
    private ID3D11PixelShader? _ps;
    private ID3D11SamplerState? _sampler;
    private ID3D11Buffer? _constants;
    private ID3D11Texture2D? _lumaStaging;
    private IDCompositionDevice? _dcomp;
    private ID2D1Factory1? _d2dFactory;
    private ID2D1Device? _d2dDevice;
    private ID2D1DeviceContext? _d2d;
    private IDWriteFactory? _dwrite;
    private readonly List<GlassPanel> _panels = new();
    private bool _paused;
    private bool _compDirty;

    /// <summary>One monitor's wallpaper, bent where the live screen can't be.</summary>
    private sealed class Wall
    {
        public required Native.RECT Monitor;
        public required WallpaperImage Image;
        public ID3D11Texture2D? Texture;
        public ID3D11ShaderResourceView? Srv;
        public void Release() { Srv?.Dispose(); Srv = null; Texture?.Dispose(); Texture = null; }
    }
    private readonly List<Wall> _walls = new();

    /// <summary>
    /// Streaming mode: the panels are visible to screen capture (Discord, OBS), so they
    /// can't bend the live screen (they would see themselves). They bend the wallpaper,
    /// or one plain colour (<see cref="Solid"/>).
    /// </summary>
    public bool StreamingMode { get; private set; }

    /// <summary>The colour behind the glass, if it isn't a picture.</summary>
    public Color4? Solid { get; private set; }

    /// <summary>
    /// The panels stay visible to a screenshot for a moment: until they are hidden from the
    /// capture again no new screen image is taken, or the glass would show itself.
    /// </summary>
    public volatile bool Held;

    public DrawContext? Draw { get; private set; }
    public bool Ready => _device is not null;
    private long _readyAt;
    private bool _lateLogged;

    /// <summary>
    /// What a panel bends, and the part of the desktop it shows: its monitor's live picture,
    /// or that monitor's wallpaper in streaming mode and wherever the screen can't be captured
    /// (some monitors, often one on another graphics chip, refuse it). Without the wallpaper
    /// the dock would draw nothing there and simply vanish.
    /// </summary>
    private (ID3D11Texture2D? Picture, RawRect Area) BehindOf(Native.RECT at)
    {
        if (!StreamingMode)
        {
            var cap = CaptureFor(at);
            if (cap is { HasImage: true, Desktop: { } live } && live.Description.Format == Format.B8G8R8A8_UNorm) return (live, cap.Bounds);
            if (Environment.TickCount64 - _readyAt <= 1200) return default;
        }
        var m = MonitorAt(at);
        return (WallFor(at)?.Texture, new RawRect(m.Left, m.Top, m.Right, m.Bottom));
    }

    private static Native.RECT MonitorAt(Native.RECT r) => Native.GetMonitorInfo(Native.MonitorFromPoint(
        new Native.POINT((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2), Native.MONITOR_DEFAULTTONEAREST)).rcMonitor;

    public void Register(GlassPanel panel) => _panels.Add(panel);

    /// <summary>Forgets a panel for good and frees what it holds on the graphics card.</summary>
    public void Unregister(GlassPanel panel)
    {
        ReleasePanel(panel);
        _panels.Remove(panel);
        _compDirty = true;
    }

    // ------------------------------------------------------------------ lifetime

    public void Initialize()
    {
        _factory = DXGI.CreateDXGIFactory1<IDXGIFactory2>();
        var (adapter, output) = FindPrimaryOutput();
        using (adapter)
        {
            FeatureLevel[] levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0];
            D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport, levels,
                out ID3D11Device device, out ID3D11DeviceContext context).CheckError();
            _device = device;
            _context = context;
        }
        _capture = new DesktopCapture(_device, _context, output) { KeepPrevious = _genieEnabled };

        CreateShaders();

        using (var dxgiDevice = _device.QueryInterface<IDXGIDevice>())
        {
            _dcomp = DComp.DCompositionCreateDevice<IDCompositionDevice>(dxgiDevice);
            _d2dFactory = D2D1.D2D1CreateFactory<ID2D1Factory1>(Vortice.Direct2D1.FactoryType.SingleThreaded);
            _d2dDevice = _d2dFactory.CreateDevice(dxgiDevice);
        }
        _d2d = _d2dDevice.CreateDeviceContext(DeviceContextOptions.None);
        _d2d.TextAntialiasMode = Vortice.Direct2D1.TextAntialiasMode.Grayscale;
        _dwrite = DWrite.DWriteCreateFactory<IDWriteFactory>(Vortice.DirectWrite.FactoryType.Shared);
        try
        {
            // Greyscale text on a see-through surface comes out pale and thin with the default
            // settings: raise the contrast so stems are solid, as on an opaque window.
            using var f1 = _dwrite.QueryInterface<IDWriteFactory1>();
            using var rp = f1.CreateCustomRenderingParams(1.9f, 0.6f, 1.8f, 0f, PixelGeometry.Flat, RenderingMode.NaturalSymmetric);
            _d2d.TextRenderingParams = rp;
        }
        catch (Exception ex)
        {
            Log.Write($"Text tuning unavailable: {ex.Message}");
        }
        Draw = new DrawContext(_d2d, _dwrite);

        foreach (var p in _panels) p.Dirty = true;
        _readyAt = Environment.TickCount64;
        if (_genieEnabled || _watchAll) WatchOtherScreens();
        if (_genieEnabled) WarmGenie();
        ApplyPauses();
        _lateLogged = false;
        Log.Write($"Engine ready: {_device.FeatureLevel}, monitor {_capture.Bounds.Left},{_capture.Bounds.Top} {_capture.Bounds.Right - _capture.Bounds.Left}x{_capture.Bounds.Bottom - _capture.Bounds.Top}");
    }

    private (IDXGIAdapter1, IDXGIOutput1) FindPrimaryOutput()
    {
        var mon = TargetMonitor.Right > TargetMonitor.Left ? TargetMonitor : Native.PrimaryMonitor().rcMonitor;
        var adapters = new List<IDXGIAdapter1>();
        var outputs = new List<(IDXGIAdapter1 Adapter, IDXGIOutput Output)>();
        for (uint a = 0; _factory!.EnumAdapters1(a, out IDXGIAdapter1? adapter).Success; a++)
        {
            adapters.Add(adapter);
            for (uint o = 0; adapter.EnumOutputs(o, out IDXGIOutput? output).Success; o++)
            {
                outputs.Add((adapter, output));
            }
        }
        try
        {
            if (outputs.Count == 0) throw new InvalidOperationException("No monitor found to capture.");
            var best = outputs.FirstOrDefault(x =>
            {
                var r = x.Output.Description.DesktopCoordinates;
                return r.Left == mon.Left && r.Top == mon.Top;
            });
            if (best.Output is null)
            {
                Log.Write($"No graphics output at {mon.Left},{mon.Top}; outputs: " + string.Join(", ", outputs.Select(x =>
                {
                    var r = x.Output.Description.DesktopCoordinates;
                    return $"{r.Left},{r.Top} {r.Right - r.Left}x{r.Bottom - r.Top}";
                })));
                best = outputs[0];
            }
            return (best.Adapter.QueryInterface<IDXGIAdapter1>(), best.Output.QueryInterface<IDXGIOutput1>());
        }
        finally
        {
            foreach (var (_, o) in outputs) o.Dispose();
            foreach (var a in adapters) a.Dispose();
        }
    }

    private void CreateShaders()
    {
        string Resource(string name)
        {
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
                ?? throw new InvalidOperationException($"{name} is missing from the build.");
            using var r = new StreamReader(s);
            return r.ReadToEnd();
        }
        string source = Resource("Glass.hlsl").Replace("#include \"GlassCore.hlsli\"", Resource("GlassCore.hlsli"));

        // d3dcompiler_47.dll ships with Windows 10 and 11.
        ReadOnlyMemory<byte> vs = Compiler.Compile(source, "VSMain", "Glass.hlsl", "vs_4_0", ShaderFlags.OptimizationLevel3);
        ReadOnlyMemory<byte> ps = Compiler.Compile(source, "PSMain", "Glass.hlsl", "ps_4_0", ShaderFlags.OptimizationLevel3);
        _vs = _device!.CreateVertexShader(vs.Span);
        _ps = _device.CreatePixelShader(ps.Span);
        _sampler = _device.CreateSamplerState(new SamplerDescription
        {
            Filter = Filter.MinMagMipLinear,
            AddressU = TextureAddressMode.Clamp,
            AddressV = TextureAddressMode.Clamp,
            AddressW = TextureAddressMode.Clamp,
            MaxAnisotropy = 1,
            ComparisonFunc = ComparisonFunction.Never,
            MaxLOD = float.MaxValue,
        });
        _constants = _device.CreateBuffer(new BufferDescription((uint)Marshal.SizeOf<GlassConstants>(), BindFlags.ConstantBuffer, ResourceUsage.Default));
        _lumaStaging = CreateStaging(LumaGrid, LumaGrid);
    }

    /// <summary>Throws everything away after a GPU error; the next frame rebuilds it.</summary>
    public void Reset()
    {
        ReleaseEffects();
        ReleaseGenie();
        foreach (var p in _panels) ReleasePanel(p);
        foreach (var w in _walls) w.Release();
        Draw?.Dispose(); Draw = null;
        _d2d?.Dispose(); _d2d = null;
        _d2dDevice?.Dispose(); _d2dDevice = null;
        _d2dFactory?.Dispose(); _d2dFactory = null;
        _dwrite?.Dispose(); _dwrite = null;
        _dcomp?.Dispose(); _dcomp = null;
        _lumaStaging?.Dispose(); _lumaStaging = null;
        _constants?.Dispose(); _constants = null;
        _sampler?.Dispose(); _sampler = null;
        _ps?.Dispose(); _ps = null;
        _vs?.Dispose(); _vs = null;
        _capture?.Dispose(); _capture = null;
        _resting.Clear();
        _context?.ClearState();
        _context?.Dispose(); _context = null;
        _device?.Dispose(); _device = null;
        _factory?.Dispose(); _factory = null;
    }

    public void Dispose() => Reset();

    /// <summary>Stops capturing the screens (for fullscreen games) or starts again.</summary>
    public void SetPaused(bool paused)
    {
        _paused = paused;
        ApplyPauses();
    }

    private readonly List<Native.RECT> _quiet = new();

    /// <summary>Monitors a fullscreen game or video fills: those aren't captured, the others go on.</summary>
    public void SetQuiet(IEnumerable<Native.RECT> monitors)
    {
        var now = monitors.ToList();
        if (now.Count == _quiet.Count && now.All(_quiet.Contains)) return;
        _quiet.Clear();
        _quiet.AddRange(now);
        ApplyPauses();
    }

    private readonly HashSet<DesktopCapture> _resting = new();

    private void ApplyPauses()
    {
        foreach (var c in Captures())
        {
            var b = c.Bounds;
            bool rest = _paused || StreamingMode || _quiet.Contains(new Native.RECT(b.Left, b.Top, b.Right, b.Bottom));
            if (rest ? _resting.Add(c) : _resting.Remove(c)) c.SetPaused(rest);
        }
    }

    private IEnumerable<DesktopCapture> Captures()
    {
        if (_capture is not null) yield return _capture;
        foreach (var c in _otherScreens) yield return c;
    }

    private bool _watchAll;

    /// <summary>On when there are docks on other monitors too: their pictures are kept fresh as well.</summary>
    public bool WatchAll
    {
        get => _watchAll;
        set
        {
            if (_watchAll == value) return;
            _watchAll = value;
            if (!Ready) return;
            if (value && _otherScreens.Count == 0) { WatchOtherScreens(); ApplyPauses(); }
            else if (!value && !_genieEnabled) DropOtherScreens();
        }
    }

    /// <summary>Copies new screen images if there are any. Returns true when a backdrop changed.</summary>
    public bool PollCapture()
    {
        if (_paused || StreamingMode || Held) return false;
        bool changed = false;
        foreach (var c in Captures())
        {
            if (c.Update(0) != CaptureResult.NewImage) continue;
            // A screen without glass on it is only watched for the pictures of its windows.
            if (c == _capture || _panels.Any(p => p.IsShown && CaptureFor(p.Bounds) == c)) changed = true;
            else c.ClearDirty();
        }
        if (!_lateLogged && Ready && Environment.TickCount64 - _readyAt > 1250)
        {
            // A screen that still can't be captured: the glass there shows over the wallpaper meanwhile.
            _lateLogged = true;
            if (_panels.Any(p => p.IsShown && CaptureFor(p.Bounds) is not { HasImage: true }))
                Log.Write("No screen image from a monitor yet: the glass there bends the wallpaper until it comes");
            foreach (var p in _panels) p.Dirty = true;
        }
        return changed;
    }

    /// <summary>The monitor whose graphics card draws the glass (the one the first dock is on). Takes effect on the next Initialize.</summary>
    public Native.RECT TargetMonitor { get; set; }

    /// <summary>
    /// Did the screen change behind this panel since the last <see cref="ClearCaptureChanges"/>?
    /// The margin covers how far the glass reaches sideways (refraction and frost).
    /// </summary>
    public bool CaptureTouches(GlassPanel p)
    {
        if (StreamingMode || CaptureFor(p.Bounds) is not { } cap) return false;
        var b = p.Bounds;
        var o = cap.Bounds;
        int m = (int)(96 * p.Scale);
        return cap.Touches(new RawRect(b.Left - o.Left - m, b.Top - o.Top - m, b.Right - o.Left + m, b.Bottom - o.Top + m));
    }

    public void ClearCaptureChanges()
    {
        foreach (var c in Captures()) c.ClearDirty();
    }

    /// <summary>What the glass shows: the live screen, or a still (the wallpaper, or one colour).</summary>
    public void SetBehind(bool streaming, Color4? solid)
    {
        if (StreamingMode && !streaming) { _readyAt = Environment.TickCount64; _lateLogged = false; }
        StreamingMode = streaming;
        Solid = streaming ? solid : null;
        ApplyPauses();
        foreach (var p in _panels) { p.Dirty = true; p.NextLumaTicks = 0; }
    }

    /// <summary>Takes a monitor's wallpaper (loaded on another thread, called on the UI thread).</summary>
    public void SetWallpaper(Native.RECT monitor, WallpaperImage? image)
    {
        foreach (var old in _walls.Where(w => w.Monitor.Equals(monitor)).ToList()) { old.Release(); _walls.Remove(old); }
        if (image is not null) _walls.Add(new Wall { Monitor = monitor, Image = image });
        foreach (var p in _panels) p.Dirty = true;
    }

    /// <summary>Lets go of the wallpapers of monitors that have no dock any more.</summary>
    public void KeepWallpapers(IReadOnlyCollection<Native.RECT> monitors)
    {
        foreach (var old in _walls.Where(w => !monitors.Contains(w.Monitor)).ToList()) { old.Release(); _walls.Remove(old); }
    }

    /// <summary>The wallpaper of the monitor this is on (any other if that isn't there), on the graphics card with a full mip chain (for frost).</summary>
    private Wall? WallFor(Native.RECT at)
    {
        int cx = (at.Left + at.Right) / 2, cy = (at.Top + at.Bottom) / 2;
        var wall = _walls.FirstOrDefault(w => w.Monitor.Contains(cx, cy)) ?? _walls.FirstOrDefault();
        if (wall is null || wall.Texture is not null || _device is null) return wall;
        var img = wall.Image;
        uint mips = (uint)Math.Max(1, (int)Math.Floor(Math.Log2(Math.Max(img.Width, img.Height))) + 1);
        wall.Texture = _device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)img.Width,
            Height = (uint)img.Height,
            MipLevels = mips,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
            MiscFlags = ResourceOptionFlags.GenerateMips,
        });
        unsafe
        {
            fixed (byte* data = img.Bgra)
            {
                _context!.UpdateSubresource(wall.Texture, 0, null, (nint)data, (uint)(img.Width * 4), 0);
            }
        }
        wall.Srv = _device.CreateShaderResourceView(wall.Texture);
        _context!.GenerateMips(wall.Srv);
        return wall;
    }

    // ------------------------------------------------------------------ per-panel resources

    private void EnsurePanelResources(GlassPanel p)
    {
        int w = Math.Max(1, p.Bounds.Width), h = Math.Max(1, p.Bounds.Height);
        if (p.SwapChain is null)
        {
            p.SwapChain = _factory!.CreateSwapChainForComposition(_device!, new SwapChainDescription1
            {
                Width = (uint)w,
                Height = (uint)h,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                BufferUsage = Usage.RenderTargetOutput,
                BufferCount = 2,
                Scaling = Scaling.Stretch,
                SwapEffect = SwapEffect.FlipSequential,
                AlphaMode = Vortice.DXGI.AlphaMode.Premultiplied,
            });
            p.SwapWidth = w;
            p.SwapHeight = h;
            CreateTargets(p);

            _dcomp!.CreateTargetForHwnd(p.VisualHandle, true, out p.CompTarget).CheckError();
            _dcomp.CreateVisual(out p.CompVisual).CheckError();
            _dcomp.CreateEffectGroup(out p.CompEffect).CheckError();
            _dcomp.CreateScaleTransform(out p.CompScale).CheckError();
            p.CompVisual.SetContent(p.SwapChain).CheckError();
            p.CompVisual.SetEffect(p.CompEffect).CheckError();
            p.CompVisual.SetTransform(p.CompScale).CheckError();
            p.CompTarget.SetRoot(p.CompVisual).CheckError();
            _compDirty = true;
        }
        else if (w != p.SwapWidth || h != p.SwapHeight)
        {
            _d2d!.Target = null;
            p.D2DTarget?.Dispose(); p.D2DTarget = null;
            p.Rtv?.Dispose(); p.Rtv = null;
            _context!.ClearState();
            _context.Flush();
            p.SwapChain.ResizeBuffers(2, (uint)w, (uint)h, Format.B8G8R8A8_UNorm, SwapChainFlags.None).CheckError();
            p.SwapWidth = w;
            p.SwapHeight = h;
            CreateTargets(p);
        }
    }

    private void CreateTargets(GlassPanel p)
    {
        using var buffer = p.SwapChain!.GetBuffer<ID3D11Texture2D>(0);
        p.Rtv = _device!.CreateRenderTargetView(buffer);
        using var surface = buffer.QueryInterface<IDXGISurface>();
        p.D2DTarget = _d2d!.CreateBitmapFromDxgiSurface(surface, new BitmapProperties1(
            new D2DPixelFormat(Format.B8G8R8A8_UNorm, D2DAlphaMode.Premultiplied), 96, 96,
            BitmapOptions.Target | BitmapOptions.CannotDraw));
    }

    public void ReleasePanel(GlassPanel p)
    {
        if (_d2d is not null) _d2d.Target = null;
        p.D2DTarget?.Dispose(); p.D2DTarget = null;
        p.Rtv?.Dispose(); p.Rtv = null;
        p.BackdropSrv?.Dispose(); p.BackdropSrv = null;
        p.Backdrop?.Dispose(); p.Backdrop = null;
        p.BackdropWidth = p.BackdropHeight = 0;
        p.CompScale?.Dispose(); p.CompScale = null;
        p.CompEffect?.Dispose(); p.CompEffect = null;
        p.CompVisual?.Dispose(); p.CompVisual = null;
        p.CompTarget?.Dispose(); p.CompTarget = null;
        p.SwapChain?.Dispose(); p.SwapChain = null;
        p.Dirty = true;
    }

    private void EnsureBackdrop(GlassPanel p, int width, int height)
    {
        if (p.Backdrop is not null && p.BackdropWidth == width && p.BackdropHeight == height) return;
        p.BackdropSrv?.Dispose();
        p.Backdrop?.Dispose();
        uint mips = (uint)Math.Max(1, (int)Math.Floor(Math.Log2(Math.Max(width, height))) + 1);
        p.Backdrop = _device!.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = mips,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
            MiscFlags = ResourceOptionFlags.GenerateMips,
        });
        p.BackdropSrv = _device.CreateShaderResourceView(p.Backdrop);
        p.BackdropWidth = width;
        p.BackdropHeight = height;
    }

    // ------------------------------------------------------------------ drawing

    /// <summary>Renders a panel and presents it.</summary>
    public void Render(GlassPanel p)
    {
        if (!Ready || p.Bounds.Width <= 0) return;
        EnsurePanelResources(p);
        if (!PrepareBackdrop(p, out var constants)) return;
        DrawPanel(p, constants, p.Rtv!, p.D2DTarget!);
        var hr = p.SwapChain!.Present(0, PresentFlags.None);
        if (hr.Failure)
        {
            throw new InvalidOperationException($"Present failed (0x{hr.Code:X8})");
        }
        p.Dirty = false;
    }

    /// <summary>Pushes the panel's fade and zoom to DirectComposition.</summary>
    public void UpdateComposition(GlassPanel p)
    {
        if (p.CompEffect is null || p.CompScale is null) return;
        p.CompEffect.SetOpacity(Math.Clamp(p.Opacity.Value, 0f, 1f));
        float s = p.Scale;
        p.CompScale.SetCenterX(p.ZoomOrigin.X * s);
        p.CompScale.SetCenterY(p.ZoomOrigin.Y * s);
        p.CompScale.SetScaleX(p.Zoom.Value);
        p.CompScale.SetScaleY(p.Zoom.Value);
        _compDirty = true;
    }

    public void Commit()
    {
        if (_compDirty && _dcomp is not null)
        {
            _dcomp.Commit();
            _compDirty = false;
        }
    }

    /// <summary>Is the panel on a monitor whose changes redraw the glass by themselves?</summary>
    public bool BehindIsWatched(GlassPanel p) => StreamingMode || CaptureFor(p.Bounds) is not null;

    private bool PrepareBackdrop(GlassPanel p, out GlassConstants constants)
    {
        constants = default;
        var look = App.Look;
        var b = p.Bounds;
        var (source, monitor) = BehindOf(b);
        if (Solid is not null)
        {
            var m = MonitorAt(b);
            monitor = new RawRect(m.Left, m.Top, m.Right, m.Bottom);
        }
        else if (source is null) return false;
        int monW = monitor.Right - monitor.Left, monH = monitor.Bottom - monitor.Top;
        float s = p.Scale;
        // Every panel is the same glass as the dock (the glass style picks it for all of them).
        float frost = (float)look.DockFrost;
        float thickness = (float)(look.ThicknessDip * s);

        // Capture a margin around the window: the rim bends in pixels from further away.
        int pad = (int)Math.Ceiling(thickness * 1.6 * look.Refraction * (1 + look.Dispersion) + 2 * Math.Pow(2, frost) + 4);
        int rw = Math.Min(b.Width + 2 * pad, monW), rh = Math.Min(b.Height + 2 * pad, monH);
        int rl = Math.Clamp(b.Left - pad, monitor.Left, monitor.Right - rw);
        int rt = Math.Clamp(b.Top - pad, monitor.Top, monitor.Bottom - rh);
        if (rw <= 0 || rh <= 0) return false;

        EnsureBackdrop(p, rw, rh);
        if (Solid is { } colour)
        {
            using var fill = _device!.CreateRenderTargetView(p.Backdrop!, new RenderTargetViewDescription(p.Backdrop!, RenderTargetViewDimension.Texture2D));
            _context!.ClearRenderTargetView(fill, colour);
        }
        else
        {
            var sd = source!.Description;
            // A wallpaper of another size than this monitor stands in for its own: any part of it does.
            int sx = Math.Clamp(rl - monitor.Left, 0, Math.Max(0, (int)sd.Width - rw)), sy = Math.Clamp(rt - monitor.Top, 0, Math.Max(0, (int)sd.Height - rh));
            int cw = Math.Min(rw, (int)sd.Width - sx), ch = Math.Min(rh, (int)sd.Height - sy);
            if (cw <= 0 || ch <= 0) return false;
            _context!.CopySubresourceRegion(p.Backdrop!, 0, 0, 0, 0, source, 0, new Box(sx, sy, 0, sx + cw, sy + ch, 1));
        }
        _context.GenerateMips(p.BackdropSrv!);

        if (Environment.TickCount64 >= p.NextLumaTicks)
        {
            p.NextLumaTicks = Environment.TickCount64 + 350;
            SampleBrightness(p, b.Left - rl, b.Top - rt);
        }

        var g = p.Glass;
        float gw = g.W * s, gh = g.H * s;
        // The rounded edge is never wider than the corner rounding: past that it would meet
        // itself and show creases running in from the corners.
        float maxBevel = Math.Max(1, Math.Min(Math.Min(gw, gh) / 2 - 1, p.Radius * s));
        float bevel = look.BevelDip < 0 ? maxBevel : Math.Min((float)(look.BevelDip * s), maxBevel);
        constants = MakeConstants(s, frost, (float)look.DockTint,
            new Vector2(b.Width, b.Height), new Vector2(b.Left - rl, b.Top - rt), new Vector2(rw, rh),
            new Vector2(g.CenterX * s, g.CenterY * s), new Vector2(gw, gh), p.Radius * s, bevel, 1);
        ApplyFx(ref constants, p.View.Fx, s);
        return true;
    }

    private static GlassConstants MakeConstants(float s, float frost, float tint, Vector2 windowSize, Vector2 captureOrigin,
        Vector2 captureSize, Vector2 center, Vector2 size, float radius, float bevel, float opacity)
    {
        var look = App.Look;
        double angle = look.LightAngleDeg * Math.PI / 180;
        return new GlassConstants
        {
            WindowSize = windowSize,
            CaptureOrigin = captureOrigin,
            CaptureSize = captureSize,
            GlassCenter = center,
            GlassHalfSize = size / 2,
            CornerRadius = Math.Min(radius, Math.Min(size.X, size.Y) / 2),
            Bevel = Math.Max(1, bevel),
            Thickness = (float)(look.ThicknessDip * s),
            Ior = (float)look.Ior,
            Refraction = (float)look.Refraction,
            Dispersion = (float)look.Dispersion,
            Frost = frost,
            Scale = s,
            Tint = tint,
            Saturation = (float)look.Saturation,
            Reflection = (float)look.Reflection,
            Specular = (float)look.Specular,
            ShadowAlpha = (float)look.ShadowAlpha,
            ShadowRadius = (float)(look.ShadowRadiusDip * s),
            LightDir = new Vector2((float)Math.Cos(angle), (float)Math.Sin(angle)),
            Opacity = opacity,
            Sheen = (float)look.Sheen,
            TintColor = look.TintRgb,
            RimLight = (float)look.RimLight,
        };
    }

    /// <summary>Copies the view's living-glass state (lens, ripple, colour bleed) into the constants, in px.</summary>
    private static unsafe void ApplyFx(ref GlassConstants c, GlassFx fx, float s)
    {
        c.RippleAge = -1;
        if (App.Settings.LivingGlass)
        {
            c.Cursor = fx.Cursor * s;
            c.CursorRadius = fx.CursorRadius * s;
            c.CursorAmount = fx.CursorAmount;
            c.RippleAt = fx.RippleAt * s;
            c.RippleAge = fx.RippleAge;
        }
        int n = Math.Min(fx.Glows.Count, GlassFx.MaxGlows);
        c.GlowCount = n;
        for (int i = 0; i < n; i++)
        {
            var gl = fx.Glows[i];
            c.Glow[i * 4] = gl.Center.X * s;
            c.Glow[i * 4 + 1] = gl.Center.Y * s;
            c.Glow[i * 4 + 2] = gl.Radius * s;
            c.Glow[i * 4 + 3] = gl.Strength;
            c.GlowColor[i * 4] = gl.Color.X;
            c.GlowColor[i * 4 + 1] = gl.Color.Y;
            c.GlowColor[i * 4 + 2] = gl.Color.Z;
        }
    }

    /// <summary>Reads the average colour behind the panel (the 1×1 mip) to choose light or dark content.</summary>
    private const int LumaGrid = 16;

    /// <summary>
    /// Measures the brightness right behind the glass itself (not the whole window,
    /// which for the dock is the full width of the screen) from a small mip level.
    /// </summary>
    private void SampleBrightness(GlassPanel p, int originX, int originY)
    {
        try
        {
            var g = p.Glass;
            float sc = p.Scale;
            int x0 = originX + (int)(g.X * sc), y0 = originY + (int)(g.Y * sc);
            int x1 = originX + (int)(g.Right * sc), y1 = originY + (int)(g.Bottom * sc);
            var desc = p.Backdrop!.Description;
            // The level at which the glass is at most LumaGrid texels wide.
            int level = 0;
            while (level < desc.MipLevels - 1 && ((x1 - x0) >> level) > LumaGrid) level++;
            int lw = Math.Max(1, (int)desc.Width >> level), lh = Math.Max(1, (int)desc.Height >> level);
            int l = Math.Clamp(x0 >> level, 0, lw - 1), t = Math.Clamp(y0 >> level, 0, lh - 1);
            int r = Math.Clamp((x1 >> level) + 1, l + 1, Math.Min(lw, l + LumaGrid));
            int bt = Math.Clamp((y1 >> level) + 1, t + 1, Math.Min(lh, t + LumaGrid));
            _context!.CopySubresourceRegion(_lumaStaging!, 0, 0, 0, 0, p.Backdrop, (uint)level, new Box(l, t, 0, r, bt, 1));
            var map = _context.Map(_lumaStaging!, 0, MapMode.Read);
            float bl = 0, gr = 0, rd = 0;
            int n = 0;
            Span<float> cells = stackalloc float[LumaGrid * LumaGrid];
            unsafe
            {
                for (int y = 0; y < bt - t; y++)
                {
                    byte* row = (byte*)map.DataPointer + y * map.RowPitch;
                    for (int x = 0; x < r - l; x++)
                    {
                        bl += row[x * 4] / 255f; gr += row[x * 4 + 1] / 255f; rd += row[x * 4 + 2] / 255f;
                        cells[n] = 0.2126f * row[x * 4 + 2] / 255f + 0.7152f * row[x * 4 + 1] / 255f + 0.0722f * row[x * 4] / 255f;
                        n++;
                    }
                }
            }
            _context.Unmap(_lumaStaging!, 0);
            bl /= Math.Max(1, n); gr /= Math.Max(1, n); rd /= Math.Max(1, n);
            float luma = 0.2126f * rd + 0.7152f * gr + 0.0722f * bl;
            // The glass leans toward its tint colour (white for milky glass, near black for
            // smoked glass): judge the ink on what you actually see through it.
            var look = App.Look;
            float tint = (float)look.DockTint;
            var tc = look.TintRgb;
            float tintLuma = 0.2126f * tc.X + 0.7152f * tc.Y + 0.0722f * tc.Z;
            luma = luma + (tintLuma - luma) * tint;
            // Hysteresis, so the ink doesn't flicker on mid-grey backdrops.
            if (p.Ink.Target < 0.5f && luma > 0.66f) p.Ink.Target = 1;
            else if (p.Ink.Target > 0.5f && luma < 0.56f) p.Ink.Target = 0;
            if (p.View.OwnInk is { } own) p.Ink.Target = own;
            if (p.View is not PopupView || p.View.OwnInk is not null) { p.Veil.Target = 0; return; }
            // How much of the glass is too close to the ink's own brightness?
            bool white = p.Ink.Target < 0.5f;
            float bad = 0;
            for (int i = 0; i < n; i++)
                bad += white ? Math.Clamp((cells[i] - 0.48f) / 0.27f, 0, 1) : Math.Clamp((0.5f - cells[i]) / 0.25f, 0, 1);
            float veil = MathF.Min(1, bad / Math.Max(1, n) * 1.9f) * (white ? 0.29f : 0.27f);
            if (MathF.Abs(veil - p.Veil.Target) > 0.03f || veil == 0) p.Veil.Target = veil;
        }
        catch (Exception ex)
        {
            Log.Write($"Brightness sample failed: {ex.Message}");
        }
    }

    private void DrawPanel(GlassPanel p, GlassConstants constants, ID3D11RenderTargetView rtv, ID2D1Bitmap1 d2dTarget)
    {
        CollectBumps(p, ref constants);
        _context!.UpdateSubresource(in constants, _constants!);
        _context.OMSetRenderTargets(rtv);
        _context.RSSetViewport(new Viewport(0, 0, constants.WindowSize.X, constants.WindowSize.Y));
        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _context.IASetInputLayout(null);
        _context.VSSetShader(_vs);
        _context.PSSetShader(_ps);
        _context.PSSetShaderResource(0, p.BackdropSrv!);
        _context.PSSetSampler(0, _sampler!);
        _context.PSSetConstantBuffer(0, _constants!);
        _context.Draw(3, 0);
        _context.PSSetShaderResource(0, null!);
        _context.OMSetRenderTargets((ID3D11RenderTargetView)null!);

        // Content on top, with Direct2D on the same device.
        var dc = Draw!;
        dc.Scale = p.Scale;
        dc.Ink = p.Ink.Value;
        _d2d!.Target = d2dTarget;
        _d2d.BeginDraw();
        _d2d.Transform = Matrix3x2.CreateScale(p.Scale);
        // While a popup glides to a new size, what doesn't fit yet stays hidden.
        bool clip = p.View is PopupView { Resizing: true };
        if (clip) dc.PushClip(p.Glass);
        if (p.View.TakesAlbum && Album.On) Ui.Stain(dc, p.Glass, p.Radius, Album.Colors, 0.60f * Album.Amount);
        if (p.Veil.Value > 0.005f)
            dc.FillRound(p.Glass.Inflate(-1), p.Radius - 1, p.Ink.Value < 0.5f ? new Color4(0.02f, 0.03f, 0.07f, p.Veil.Value) : new Color4(1, 1, 1, p.Veil.Value));
        try
        {
            p.View.Draw(dc);
        }
        catch (Exception ex)
        {
            Log.Write($"{p.Name}: drawing failed: {ex}");
        }
        finally
        {
            if (clip) dc.PopClip();
            _d2d.Transform = Matrix3x2.Identity;
            _d2d.EndDraw();
            _d2d.Target = null;
        }
    }

    /// <summary>
    /// Asks the view where its controls are (a draw pass that paints nothing), so the
    /// glass can be raised or pressed in under each one.
    /// </summary>
    private unsafe void CollectBumps(GlassPanel p, ref GlassConstants c)
    {
        var dc = Draw!;
        dc.Scale = p.Scale;
        dc.Ink = p.Ink.Value;
        dc.BeginCollect();
        if (p.View is PopupView { Resizing: true }) dc.PushClip(p.Glass);
        try
        {
            p.View.Draw(dc);
        }
        catch (Exception ex)
        {
            Log.Write($"{p.Name}: measuring controls failed: {ex.Message}");
        }
        finally
        {
            dc.EndCollect();
        }
        float s = p.Scale;
        // The glass is a little thicker than a button is tall; a bump's rounded edge is
        // about as wide as a fingertip, so wide tiles stay flat on top.
        int n = 0;
        foreach (var b in dc.Bumps)
        {
            if (n >= MaxBumps) break;
            var r = b.Rect;
            float hw = r.W * s / 2, hh = r.H * s / 2, rad = b.Radius * s;
            float bevel = Math.Max(1, Math.Min(Math.Min(Math.Min(hw, hh), Math.Max(rad, 4 * s)), 10 * s));
            c.BumpRect[n * 4] = r.CenterX * s;
            c.BumpRect[n * 4 + 1] = r.CenterY * s;
            c.BumpRect[n * 4 + 2] = hw;
            c.BumpRect[n * 4 + 3] = hh;
            c.BumpShape[n * 4] = rad;
            c.BumpShape[n * 4 + 1] = b.Lift;
            c.BumpShape[n * 4 + 2] = bevel;
            c.BumpShape[n * 4 + 3] = b.TintAmount;
            c.BumpTint[n * 4] = b.Tint.R;
            c.BumpTint[n * 4 + 1] = b.Tint.G;
            c.BumpTint[n * 4 + 2] = b.Tint.B;
            n++;
        }
        c.BumpCount = n;
    }

    // ------------------------------------------------------------------ screenshot

    /// <summary>
    /// Normal screenshot tools can't see the panels: they are left out of screen
    /// capture on purpose. This draws every visible panel again offscreen, lays
    /// them over the captured monitor image and saves a PNG.
    /// </summary>
    public string? Screenshot(Native.RECT monitor)
    {
        if (Compose(monitor) is not { } rgba) return null;
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Glar");
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, $"Glar_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.png");
        Png.Write(file, monitor.Width, monitor.Height, rgba);
        Log.Write($"Screenshot saved: {file}");
        return file;
    }

    /// <summary>A whole monitor as it looks, dock included, as BGRA.</summary>
    public byte[]? ScreenPixels(Native.RECT monitor)
    {
        if (StreamingMode) return ScreenGrab.Screen(monitor);
        if (Compose(monitor) is not { } px) return null;
        SwapRedBlue(px);
        return px;
    }

    private static void SwapRedBlue(byte[] px)
    {
        for (int i = 0; i < px.Length; i += 4) (px[i], px[i + 2]) = (px[i + 2], px[i]);
    }

    private byte[]? Compose(Native.RECT at)
    {
        if (!Ready) return null;
        int monW = at.Width, monH = at.Height;
        var monitor = new RawRect(at.Left, at.Top, at.Right, at.Bottom);
        if (StreamingMode || CaptureFor(at) is not { HasImage: true, Desktop: { } source } || source.Description.Format != Format.B8G8R8A8_UNorm)
        {
            // Streaming mode: the panels are in an ordinary picture of the screen already.
            if (ScreenGrab.Screen(at) is not { } still) return null;
            SwapRedBlue(still);
            if (StreamingMode) return still;
            foreach (var p in PanelsOn(at)) CompositePanel(p, still, monitor, monW, monH);
            return still;
        }

        byte[] rgba = new byte[monW * monH * 4];
        using (var deskStaging = CreateStaging((uint)monW, (uint)monH))
        {
            var sd = source.Description;
            _context!.CopySubresourceRegion(deskStaging, 0, 0, 0, 0, source, 0,
                new Box(0, 0, 0, Math.Min(monW, (int)sd.Width), Math.Min(monH, (int)sd.Height), 1));
            var desk = _context.Map(deskStaging, 0, MapMode.Read);
            unsafe
            {
                for (int y = 0; y < monH; y++)
                {
                    byte* src = (byte*)desk.DataPointer + (long)y * desk.RowPitch;
                    int o = y * monW * 4;
                    for (int x = 0; x < monW; x++, src += 4, o += 4)
                    {
                        rgba[o] = src[2]; rgba[o + 1] = src[1]; rgba[o + 2] = src[0]; rgba[o + 3] = 255;
                    }
                }
            }
            _context.Unmap(deskStaging, 0);
        }

        foreach (var p in PanelsOn(at)) CompositePanel(p, rgba, monitor, monW, monH);
        return rgba;
    }

    private IEnumerable<GlassPanel> PanelsOn(Native.RECT at) => _panels.Where(p => p.IsShown && p.Opacity.Value > 0.01f
        && p.Bounds.Left < at.Right && p.Bounds.Right > at.Left && p.Bounds.Top < at.Bottom && p.Bounds.Bottom > at.Top).OrderBy(p => p.Name == "Dock" ? 0 : 1);

    private void CompositePanel(GlassPanel p, byte[] rgba, RawRect monitor, int monW, int monH)
    {
        int w = p.Bounds.Width, h = p.Bounds.Height;
        if (w <= 0 || h <= 0 || !PrepareBackdrop(p, out var constants)) return;

        using var tex = _device!.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)w,
            Height = (uint)h,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget,
        });
        using (var rtv = _device.CreateRenderTargetView(tex))
        using (var surface = tex.QueryInterface<IDXGISurface>())
        using (var target = _d2d!.CreateBitmapFromDxgiSurface(surface, new BitmapProperties1(
            new D2DPixelFormat(Format.B8G8R8A8_UNorm, D2DAlphaMode.Premultiplied), 96, 96, BitmapOptions.Target | BitmapOptions.CannotDraw)))
        {
            DrawPanel(p, constants, rtv, target);
        }

        using var staging = CreateStaging((uint)w, (uint)h);
        _context!.CopyResource(staging, tex);
        var map = _context.Map(staging, 0, MapMode.Read);
        float opacity = Math.Clamp(p.Opacity.Value, 0, 1);
        unsafe
        {
            int offX = p.Bounds.Left - monitor.Left, offY = p.Bounds.Top - monitor.Top;
            for (int y = 0; y < h; y++)
            {
                int my = y + offY;
                if (my < 0 || my >= monH) continue;
                byte* row = (byte*)map.DataPointer + (long)y * map.RowPitch;
                for (int x = 0; x < w; x++)
                {
                    int mx = x + offX;
                    if (mx < 0 || mx >= monW) continue;
                    byte* g = row + x * 4;
                    float a = g[3] / 255f * opacity;
                    if (a <= 0) continue;
                    int o = (my * monW + mx) * 4;
                    float inv = 1 - a;
                    rgba[o] = (byte)Math.Min(255, g[2] * opacity + rgba[o] * inv);
                    rgba[o + 1] = (byte)Math.Min(255, g[1] * opacity + rgba[o + 1] * inv);
                    rgba[o + 2] = (byte)Math.Min(255, g[0] * opacity + rgba[o + 2] * inv);
                }
            }
        }
        _context.Unmap(staging, 0);
    }

    private ID3D11Texture2D CreateStaging(uint width, uint height) => _device!.CreateTexture2D(new Texture2DDescription
    {
        Width = width,
        Height = height,
        MipLevels = 1,
        ArraySize = 1,
        Format = Format.B8G8R8A8_UNorm,
        SampleDescription = new SampleDescription(1, 0),
        Usage = ResourceUsage.Staging,
        CPUAccessFlags = CpuAccessFlags.Read,
    });

    public RawRect MonitorBounds => _capture?.Bounds ?? default;
}
