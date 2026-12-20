using System.Numerics;
using System.Runtime.InteropServices;
using Vortice;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace GlassDock;

/// <summary>
/// The genie: a minimised window pours into its dock icon, and grows back out of it.
///
/// When a window starts to minimise, its picture is copied out of the screen capture the
/// glass already runs (the frame just before it disappeared). A click-through overlay
/// then draws that picture warped along a funnel: the bottom edge pinches toward the
/// icon first, then the whole window slides down into it. Restoring from the dock plays
/// the same thing backwards, and only then brings the real window back.
/// </summary>
internal sealed partial class GlassEngine
{
    private static string GenieSource
    {
        get
        {
            using var stream = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("Genie.hlsl")
                ?? throw new InvalidOperationException("Genie.hlsl is missing from the build.");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GenieConstants
    {
        public Vector4 Src, Dst;
        public Vector2 SnapSize;
        public float T, Alpha;
        public Vector4 Mouth;
    }

    private sealed class GenieSnapshot : IDisposable
    {
        public required ID3D11Texture2D Texture;
        public required ID3D11ShaderResourceView Srv;
        public Native.RECT Rect; // screen px
        public void Dispose() { Srv.Dispose(); Texture.Dispose(); }
    }

    private sealed class GenieRun
    {
        public required GenieSnapshot Snap;
        public Native.RECT Icon;
        public bool Restore;
        public float Time, Duration;
        public Action? Done;
        public nint Window;
        public bool Armed;      // waiting, still, over the window that is about to minimise
        public long ArmedUntil; // gives up after this (TickCount64)
    }

    private readonly Dictionary<nint, GenieSnapshot> _snaps = new();
    private readonly List<nint> _snapOrder = new();
    private GenieRun? _genie;
    private nint _genieWindow;
    private IDXGISwapChain1? _genieSwap;
    private IDCompositionTarget? _genieTarget;
    private IDCompositionVisual? _genieVisual;
    private ID3D11VertexShader? _genieVs;
    private ID3D11PixelShader? _geniePs;
    private ID3D11Buffer? _genieConstants;
    private int _genieW, _genieH;
    private Native.RECT _genieRect;
    private long _genieHideAt;
    private bool _genieEnabled;

    // The other monitors, watched only for the genie: a window on a neighbouring screen
    // needs its picture too, and then flies across to the dock.
    private readonly List<DesktopCapture> _otherScreens = new();

    // Window pictures kept in memory while the graphics are rebuilt (the screen slept, the
    // PC was locked, a monitor changed). Without this, every minimised window lost its
    // genie after a while of not using the PC.
    private readonly List<(nint Hwnd, byte[] Pixels, int W, int H, Format Format, Native.RECT Rect)> _keptSnaps = new();

    /// <summary>On: the capture keeps the frame before the latest, so a window's last picture is at hand.</summary>
    public bool GenieEnabled
    {
        get => _genieEnabled;
        set
        {
            _genieEnabled = value;
            if (_capture is not null) _capture.KeepPrevious = value;
            if (!value)
            {
                DropGenieSnapshots();
                DropOtherScreens();
            }
            else if (Ready)
            {
                if (_otherScreens.Count == 0) WatchOtherScreens();
                WarmGenie();
            }
        }
    }

    public bool GenieBusy => _genie is not null;

    /// <summary>
    /// Compiles the genie's shader and makes its window ahead of time. Doing it on the first
    /// minimise took long enough that the window was gone before the animation started.
    /// Also brings back the window pictures kept through a graphics rebuild.
    /// </summary>
    private void WarmGenie()
    {
        if (!_genieEnabled || _device is null) return;
        try
        {
            EnsureGenieResources();
            RestoreKeptSnapshots();
        }
        catch (Exception ex)
        {
            Log.Write($"Genie warm-up failed: {ex.Message}");
        }
    }

    private void KeepSnapshots()
    {
        _keptSnaps.Clear();
        if (_device is null || _context is null) return;
        foreach (nint hwnd in _snapOrder)
        {
            if (!_snaps.TryGetValue(hwnd, out var s) || !Native.IsWindow(hwnd)) continue;
            try
            {
                var d = s.Texture.Description;
                if (d.Format != Format.B8G8R8A8_UNorm) continue; // HDR pictures aren't kept
                using var staging = _device.CreateTexture2D(new Texture2DDescription
                {
                    Width = d.Width, Height = d.Height, MipLevels = 1, ArraySize = 1, Format = d.Format,
                    SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging,
                    CPUAccessFlags = CpuAccessFlags.Read,
                });
                _context.CopySubresourceRegion(staging, 0, 0, 0, 0, s.Texture, 0);
                var map = _context.Map(staging, 0, MapMode.Read);
                int w = (int)d.Width, h = (int)d.Height, row = w * 4;
                var px = new byte[row * h];
                unsafe
                {
                    for (int y = 0; y < h; y++)
                        Marshal.Copy((nint)((byte*)map.DataPointer + (long)y * map.RowPitch), px, y * row, row);
                }
                _context.Unmap(staging, 0);
                _keptSnaps.Add((hwnd, px, w, h, d.Format, s.Rect));
            }
            catch (Exception ex)
            {
                Log.Write($"Genie: could not keep a window picture: {ex.Message}");
            }
        }
    }

    private void RestoreKeptSnapshots()
    {
        if (_keptSnaps.Count == 0 || _device is null) return;
        foreach (var k in _keptSnaps)
        {
            if (!Native.IsWindow(k.Hwnd) || !Native.IsIconic(k.Hwnd) || _snaps.ContainsKey(k.Hwnd)) continue;
            var tex = _device.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)k.W, Height = (uint)k.H, MipLevels = 0, ArraySize = 1, Format = k.Format,
                SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget, MiscFlags = ResourceOptionFlags.GenerateMips,
            });
            unsafe
            {
                fixed (byte* p = k.Pixels)
                    _context!.UpdateSubresource(tex, 0, null, (nint)p, (uint)(k.W * 4), 0);
            }
            var srv = _device.CreateShaderResourceView(tex);
            _context!.GenerateMips(srv);
            _snaps[k.Hwnd] = new GenieSnapshot { Texture = tex, Srv = srv, Rect = k.Rect };
            _snapOrder.Add(k.Hwnd);
        }
        _keptSnaps.Clear();
    }

    /// <summary>Starts capturing every other monitor on the same graphics card (others can't share our device).</summary>
    private void WatchOtherScreens()
    {
        DropOtherScreens();
        if (_device is null || _capture is null) return;
        try
        {
            using var dxgi = _device.QueryInterface<IDXGIDevice>();
            using var adapter = dxgi.GetAdapter();
            var main = _capture.Bounds;
            for (uint o = 0; adapter.EnumOutputs(o, out IDXGIOutput? output).Success; o++)
            {
                var r = output.Description.DesktopCoordinates;
                if (!output.Description.AttachedToDesktop || (r.Left == main.Left && r.Top == main.Top))
                {
                    output.Dispose();
                    continue;
                }
                var o1 = output.QueryInterface<IDXGIOutput1>();
                output.Dispose();
                var cap = new DesktopCapture(_device, _context!, o1) { KeepPrevious = true };
                cap.SetPaused(_paused);
                _otherScreens.Add(cap);
                Log.Write($"Genie also watches the monitor at {r.Left},{r.Top}");
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Other monitors unavailable for the genie: {ex.Message}");
        }
    }

    private void DropOtherScreens()
    {
        foreach (var c in _otherScreens) c.Dispose();
        _otherScreens.Clear();
    }

    /// <summary>Keeps the other monitors' pictures fresh (cheap: a copy on the graphics card when something changed).</summary>
    private void PollOtherScreens()
    {
        foreach (var c in _otherScreens)
        {
            c.Update(0);
            c.ClearDirty();
        }
    }

    private void PauseOtherScreens(bool paused)
    {
        foreach (var c in _otherScreens) c.SetPaused(paused);
    }

    /// <summary>The capture of the monitor holding most of this rectangle.</summary>
    private DesktopCapture? CaptureFor(Native.RECT rect)
    {
        int cx = (rect.Left + rect.Right) / 2, cy = (rect.Top + rect.Bottom) / 2;
        static bool Has(RawRect b, int x, int y) => x >= b.Left && x < b.Right && y >= b.Top && y < b.Bottom;
        if (_capture is not null && Has(_capture.Bounds, cx, cy)) return _capture;
        foreach (var c in _otherScreens) if (Has(c.Bounds, cx, cy)) return c;
        return _capture;
    }

    /// <summary>Copies the window's picture from the last frame that still showed it.</summary>
    public bool GenieCapture(nint hwnd, Native.RECT rect, uint eventTime, bool latest = false)
    {
        if (!Ready || !_genieEnabled || StreamingMode || _capture is null) return false;
        try
        {
            _capture.KeepPrevious = true;
            var cap = CaptureFor(rect);
            if (cap is null || !cap.HasImage) return false;
            var frame = latest ? cap.Desktop : cap.FrameBefore(eventTime);
            if (frame is null) return false;
            var o = cap.Bounds;
            var fd = frame.Description;
            int l = Math.Clamp(rect.Left - o.Left, 0, (int)fd.Width), t = Math.Clamp(rect.Top - o.Top, 0, (int)fd.Height);
            int r = Math.Clamp(rect.Right - o.Left, 0, (int)fd.Width), b = Math.Clamp(rect.Bottom - o.Top, 0, (int)fd.Height);
            if (r - l < 16 || b - t < 16) return false;

            var tex = _device!.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)(r - l),
                Height = (uint)(b - t),
                MipLevels = 0,
                ArraySize = 1,
                Format = fd.Format,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
                MiscFlags = ResourceOptionFlags.GenerateMips,
            });
            _context!.CopySubresourceRegion(tex, 0, 0, 0, 0, frame, 0, new Box(l, t, 0, r, b, 1));
            var srv = _device.CreateShaderResourceView(tex);
            _context.GenerateMips(srv);

            if (_snaps.Remove(hwnd, out var old) && !IsRunning(old)) old.Dispose();
            _snapOrder.Remove(hwnd);
            _snaps[hwnd] = new GenieSnapshot { Texture = tex, Srv = srv, Rect = new Native.RECT(l + o.Left, t + o.Top, r + o.Left, b + o.Top) };
            _snapOrder.Add(hwnd);
            // A few pictures at most: each one is a full window.
            while (_snapOrder.Count > 5)
            {
                nint oldest = _snapOrder[0];
                _snapOrder.RemoveAt(0);
                if (_snaps.Remove(oldest, out var s) && !IsRunning(s)) s.Dispose();
            }
            return true;
        }
        catch (Exception ex)
        {
            Log.Write($"Genie capture failed: {ex.Message}");
            return false;
        }
    }

    private bool IsRunning(GenieSnapshot s) => _genie is not null && ReferenceEquals(_genie.Snap, s);

    public bool GenieHasSnapshot(nint hwnd) => _snaps.ContainsKey(hwnd);

    /// <summary>The window came back some other way (Alt+Tab, the taskbar…): its picture is stale.</summary>
    public void GenieForget(nint hwnd)
    {
        if (_snaps.Remove(hwnd, out var s) && !IsRunning(s)) s.Dispose();
        _snapOrder.Remove(hwnd);
    }

    /// <summary>Plays the genie into the icon (or, with restore, out of it, calling done at the end).</summary>
    public bool GenieStart(nint hwnd, Native.RECT icon, bool restore, Action? done)
    {
        if (!Ready || !_snaps.TryGetValue(hwnd, out var snap)) return false;
        if (_genie is not null) FinishGenie(); // one at a time: the previous one ends at once
        _genie = new GenieRun { Snap = snap, Icon = icon, Restore = restore, Duration = restore ? 0.3f : 0.36f, Done = done };
        if (restore)
        {
            // Its picture goes with it: the next minimise takes a fresh one.
            _snaps.Remove(hwnd);
            _snapOrder.Remove(hwnd);
        }
        var s = snap.Rect;
        _genieRect = new Native.RECT(Math.Min(s.Left, icon.Left) - 4, Math.Min(s.Top, icon.Top) - 4,
            Math.Max(s.Right, icon.Right) + 4, Math.Max(s.Bottom, icon.Bottom) + 4);
        _genieHideAt = 0;
        // The first frame goes up right now, in the same moment the window disappears:
        // waiting for the next loop pass left a blink with neither on screen.
        try
        {
            DrawGenie(_genie, restore ? 1 : 0);
            Commit();
        }
        catch (Exception ex)
        {
            Log.Write($"Genie failed: {ex.Message}");
            FinishGenie();
            return false;
        }
        return true;
    }

    /// <summary>
    /// Puts the window's current picture exactly over it, ready to fly into the icon the
    /// moment the window minimises (<see cref="GenieGo"/>).
    /// </summary>
    public bool GenieArm(nint hwnd, Native.RECT rect, Native.RECT icon, Action? done)
    {
        if (_genie is { Armed: true }) DisarmGenie();
        if (!GenieCapture(hwnd, rect, 0, latest: true)) return false;
        if (!GenieStart(hwnd, icon, restore: false, done)) return false;
        _genie!.Window = hwnd;
        _genie.Armed = true;
        _genie.ArmedUntil = Environment.TickCount64 + 4000; // a long press still works
        return true;
    }

    /// <summary>The window it was waiting for has minimised: start flying. False if it wasn't waiting for this one.</summary>
    public bool GenieGo(nint hwnd)
    {
        if (_genie is not { Armed: true } run || run.Window != hwnd) return false;
        run.Armed = false;
        run.Time = 0;
        return true;
    }

    /// <summary>The mouse button came up: if the window doesn't minimise right after, it was a cancelled press.</summary>
    public void GenieReleased()
    {
        if (_genie is { Armed: true } run) run.ArmedUntil = Math.Min(run.ArmedUntil, Environment.TickCount64 + 400);
    }

    private void DisarmGenie()
    {
        var run = _genie;
        if (run is null) return;
        _genie = null;
        if (!_snaps.ContainsValue(run.Snap)) run.Snap.Dispose();
        HideGenieWindow();
    }

    /// <summary>Advances and draws the genie. True while it runs.</summary>
    public bool GenieStep(float dt)
    {
        if (_genieHideAt != 0 && Environment.TickCount64 >= _genieHideAt)
        {
            _genieHideAt = 0;
            HideGenieWindow();
        }
        var run = _genie;
        if (run is null) return _genieHideAt != 0;
        if (run.Armed)
        {
            // Still waiting: it already shows the window as it is. Give up if nothing happens
            // or the window turns out not to be minimising.
            if (Environment.TickCount64 >= run.ArmedUntil || !Native.IsWindow(run.Window)) DisarmGenie();
            return false;
        }
        try
        {
            run.Time += dt;
            float k = Math.Clamp(run.Time / run.Duration, 0, 1);
            float t = run.Restore ? 1 - k : k;
            DrawGenie(run, t);
            if (k >= 1) FinishGenie();
        }
        catch (Exception ex)
        {
            Log.Write($"Genie failed: {ex.Message}");
            FinishGenie();
            HideGenieWindow();
        }
        return true;
    }

    private void FinishGenie()
    {
        var run = _genie;
        _genie = null;
        if (run is null) return;
        if (!_snaps.ContainsValue(run.Snap)) run.Snap.Dispose();
        // The overlay stays a moment on its last frame, so the real window can appear under it
        // (restore) without a blank frame in between.
        _genieHideAt = Environment.TickCount64 + (run.Restore ? 70 : 0);
        if (!run.Restore) { HideGenieWindow(); _genieHideAt = 0; }
        try { run.Done?.Invoke(); } catch (Exception ex) { Log.Write($"Genie finish: {ex.Message}"); }
    }

    private void DrawGenie(GenieRun run, float t)
    {
        EnsureGenieResources();
        var gr = _genieRect;
        int w = Math.Max(1, gr.Right - gr.Left), h = Math.Max(1, gr.Bottom - gr.Top);
        if (_genieSwap is null || w > _genieW || h > _genieH)
        {
            ReleaseGenieSurface();
            _genieW = Math.Max(w, _genieW);
            _genieH = Math.Max(h, _genieH);
            _genieSwap = _factory!.CreateSwapChainForComposition(_device!, new SwapChainDescription1
            {
                Width = (uint)_genieW,
                Height = (uint)_genieH,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                BufferUsage = Usage.RenderTargetOutput,
                BufferCount = 2,
                Scaling = Scaling.Stretch,
                SwapEffect = SwapEffect.FlipSequential,
                AlphaMode = Vortice.DXGI.AlphaMode.Premultiplied,
            });
            _dcomp!.CreateTargetForHwnd(_genieWindow, true, out _genieTarget).CheckError();
            _dcomp.CreateVisual(out _genieVisual).CheckError();
            _genieVisual.SetContent(_genieSwap).CheckError();
            _genieTarget.SetRoot(_genieVisual).CheckError();
            _dcomp.Commit();
        }
        float ox = gr.Left, oy = gr.Top;
        var s = run.Snap.Rect;
        var ic = run.Icon;
        var c = new GenieConstants
        {
            Src = new Vector4(s.Left - ox, s.Top - oy, s.Right - ox, s.Bottom - oy),
            Dst = new Vector4(ic.Left - ox, ic.Top - oy, ic.Right - ox, ic.Bottom - oy),
            SnapSize = new Vector2(s.Right - s.Left, s.Bottom - s.Top),
            T = t,
            Alpha = 1 - SmoothStep(0.82f, 1f, t),
            // The icon's front tips forward and its top edge comes down to about a third of the
            // way: that is the mouth. Widened a little, as the tipped front looks wider.
            Mouth = new Vector4(
                ic.Left - ox - (ic.Right - ic.Left) * 0.18f,
                ic.Right - ox + (ic.Right - ic.Left) * 0.18f,
                ic.Top - oy + (ic.Bottom - ic.Top) * 0.30f,
                SmoothStep(0.04f, 0.25f, t)),
        };

        using var back = _genieSwap.GetBuffer<ID3D11Texture2D>(0);
        using var rtv = _device!.CreateRenderTargetView(back);
        var ctx = _context!;
        ctx.ClearRenderTargetView(rtv, new Color4(0, 0, 0, 0));
        ctx.OMSetRenderTargets(rtv);
        ctx.OMSetBlendState(null);
        ctx.RSSetViewport(new Viewport(0, 0, _genieW, _genieH));
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.IASetInputLayout(null);
        ctx.VSSetShader(_genieVs);
        ctx.PSSetShader(_geniePs);
        ctx.UpdateSubresource(in c, _genieConstants!);
        ctx.PSSetConstantBuffer(0, _genieConstants!);
        ctx.PSSetShaderResource(0, run.Snap.Srv);
        ctx.PSSetSampler(0, _sampler!);
        ctx.Draw(3, 0);
        ctx.PSSetShaderResource(0, null!);
        ctx.OMSetRenderTargets((ID3D11RenderTargetView)null!);
        _genieSwap.Present(0, PresentFlags.None);
        // Only now is the overlay moved and shown: the new picture is ready, so it never
        // appears for a frame with the last animation's leftovers.
        Native.SetWindowPos(_genieWindow, Native.HWND_TOPMOST, gr.Left, gr.Top, _genieW, _genieH,
            Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
    }

    /// <summary>Hides the overlay and leaves it empty, so nothing old can flash when it shows next.</summary>
    private void HideGenieWindow()
    {
        if (_genieWindow == 0) return;
        Native.ShowWindow(_genieWindow, 0);
        try
        {
            if (_genieSwap is not null && _device is not null)
            {
                using var back = _genieSwap.GetBuffer<ID3D11Texture2D>(0);
                using var rtv = _device.CreateRenderTargetView(back);
                _context!.ClearRenderTargetView(rtv, new Color4(0, 0, 0, 0));
                _genieSwap.Present(0, PresentFlags.None);
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Genie clear: {ex.Message}");
        }
    }

    private static float SmoothStep(float a, float b, float x)
    {
        float k = Math.Clamp((x - a) / (b - a), 0, 1);
        return k * k * (3 - 2 * k);
    }

    private void EnsureGenieResources()
    {
        if (_genieVs is null)
        {
            _genieVs = _device!.CreateVertexShader(Compiler.Compile(GenieSource, "VSMain", "Genie.hlsl", "vs_4_0", ShaderFlags.OptimizationLevel3).Span);
            _geniePs = _device.CreatePixelShader(Compiler.Compile(GenieSource, "PSMain", "Genie.hlsl", "ps_4_0", ShaderFlags.OptimizationLevel3).Span);
            _genieConstants = _device.CreateBuffer(new BufferDescription((uint)Marshal.SizeOf<GenieConstants>(), BindFlags.ConstantBuffer, ResourceUsage.Default));
        }
        if (_genieWindow == 0)
        {
            nint instance = Native.GetModuleHandleW(null);
            _genieWindow = Native.CreateWindowExW(
                Native.WS_EX_TOPMOST | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_NOREDIRECTIONBITMAP
                | Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT,
                "GlassDock.Visual", "Glass Dock Genie", Native.WS_POPUP, 0, 0, 1, 1, 0, 0, instance, 0);
            if (_genieWindow == 0) throw new InvalidOperationException("Could not create the genie window.");
            Native.SetLayeredWindowAttributes(_genieWindow, 0, 255, Native.LWA_ALPHA);
            Native.SetWindowDisplayAffinity(_genieWindow, Native.WDA_EXCLUDEFROMCAPTURE);
        }
    }

    private void ReleaseGenieSurface()
    {
        _genieVisual?.Dispose(); _genieVisual = null;
        _genieTarget?.Dispose(); _genieTarget = null;
        _genieSwap?.Dispose(); _genieSwap = null;
        _genieW = _genieH = 0;
    }

    private void DropGenieSnapshots()
    {
        foreach (var s in _snaps.Values) if (!IsRunning(s)) s.Dispose();
        _snaps.Clear();
        _snapOrder.Clear();
    }

    /// <summary>Called from Reset: everything GPU-side goes; the window stays.</summary>
    private void ReleaseGenie()
    {
        var run = _genie;
        if (_genieEnabled) KeepSnapshots();
        DropGenieSnapshots(); // skips the running one…
        _genie = null;
        run?.Snap.Dispose();  // …which goes here
        ReleaseGenieSurface();
        _genieVs?.Dispose(); _genieVs = null;
        _geniePs?.Dispose(); _geniePs = null;
        _genieConstants?.Dispose(); _genieConstants = null;
        if (_genieWindow != 0) Native.ShowWindow(_genieWindow, 0);
        _genieHideAt = 0;
        DropOtherScreens();
    }
}
