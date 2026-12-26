using System.Numerics;
using System.Runtime.InteropServices;
using Vortice;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Glar;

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
        public float Edge;
        public Vector2 Size;
        public float Pad;
    }

    /// <summary>
    /// A window's picture. On the graphics card only while it animates; while its window
    /// sits minimised it waits in ordinary memory (<see cref="Pixels"/>), which also lets
    /// it outlive a graphics rebuild.
    /// </summary>
    private sealed class GenieSnapshot : IDisposable
    {
        public ID3D11Texture2D? Texture;
        public ID3D11ShaderResourceView? Srv;
        public byte[]? Pixels;
        public int W, H;
        public Format Format;
        public Native.RECT Rect; // screen px
        public void Dispose() { Srv?.Dispose(); Texture?.Dispose(); Srv = null; Texture = null; }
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
                if (!_watchAll) DropOtherScreens();
            }
            else if (Ready)
            {
                if (_otherScreens.Count == 0) { WatchOtherScreens(); ApplyPauses(); }
                WarmGenie();
            }
        }
    }

    public bool GenieBusy => _genie is not null;

    /// <summary>
    /// Compiles the genie's shader and makes its window ahead of time. Doing it on the first
    /// minimise took long enough that the window was gone before the animation started.
    /// </summary>
    private void WarmGenie()
    {
        if (!_genieEnabled || _device is null) return;
        try
        {
            EnsureGenieResources();
            // Pictures of windows that came back while the graphics were down are stale.
            foreach (nint hwnd in _snapOrder.ToArray())
                if (!Native.IsWindow(hwnd) || !Native.IsIconic(hwnd)) GenieForget(hwnd);
        }
        catch (Exception ex)
        {
            Log.Write($"Genie warm-up failed: {ex.Message}");
        }
    }

    /// <summary>Moves a picture off the graphics card into ordinary memory. False if it can't (HDR).</summary>
    private bool Park(GenieSnapshot snap)
    {
        if (snap.Texture is null) return snap.Pixels is not null;
        if (_device is null || _context is null) return false;
        var d = snap.Texture.Description;
        if (d.Format != Format.B8G8R8A8_UNorm) return false;
        using var staging = _device.CreateTexture2D(new Texture2DDescription
        {
            Width = d.Width, Height = d.Height, MipLevels = 1, ArraySize = 1, Format = d.Format,
            SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging,
            CPUAccessFlags = CpuAccessFlags.Read,
        });
        _context.CopySubresourceRegion(staging, 0, 0, 0, 0, snap.Texture, 0);
        var map = _context.Map(staging, 0, MapMode.Read);
        int w = (int)d.Width, h = (int)d.Height, row = w * 4;
        var px = new byte[row * h];
        unsafe
        {
            for (int y = 0; y < h; y++)
                Marshal.Copy((nint)((byte*)map.DataPointer + (long)y * map.RowPitch), px, y * row, row);
        }
        _context.Unmap(staging, 0);
        snap.Pixels = px;
        snap.W = w; snap.H = h; snap.Format = d.Format;
        snap.Dispose();
        return true;
    }

    /// <summary>Puts a parked picture back on the graphics card, ready to draw.</summary>
    private void Unpark(GenieSnapshot snap)
    {
        if (snap.Texture is not null || snap.Pixels is null) return;
        var tex = _device!.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)snap.W, Height = (uint)snap.H, MipLevels = 0, ArraySize = 1, Format = snap.Format,
            SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget, MiscFlags = ResourceOptionFlags.GenerateMips,
        });
        unsafe
        {
            fixed (byte* p = snap.Pixels)
                _context!.UpdateSubresource(tex, 0, null, (nint)p, (uint)(snap.W * 4), 0);
        }
        snap.Texture = tex;
        snap.Srv = _device.CreateShaderResourceView(tex);
        _context!.GenerateMips(snap.Srv);
        snap.Pixels = null;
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
                _otherScreens.Add(cap);
                Log.Write($"Also watching the monitor at {r.Left},{r.Top}");
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Other monitors unavailable: {ex.Message}");
        }
    }

    private void DropOtherScreens()
    {
        foreach (var c in _otherScreens) { _resting.Remove(c); c.Dispose(); }
        _otherScreens.Clear();
    }

    /// <summary>The capture of the monitor holding the middle of this rectangle; null if that one isn't captured.</summary>
    private DesktopCapture? CaptureFor(Native.RECT rect)
    {
        int cx = (rect.Left + rect.Right) / 2, cy = (rect.Top + rect.Bottom) / 2;
        static bool Has(RawRect b, int x, int y) => x >= b.Left && x < b.Right && y >= b.Top && y < b.Bottom;
        if (_capture is not null && Has(_capture.Bounds, cx, cy)) return _capture;
        foreach (var c in _otherScreens) if (Has(c.Bounds, cx, cy)) return c;
        return null;
    }

    /// <summary>Copies the window's picture from the last frame that still showed it.</summary>
    public bool GenieCapture(nint hwnd, Native.RECT rect, uint eventTime, bool latest = false)
    {
        if (!Ready || !_genieEnabled) return false;
        try
        {
            if (_capture is not null) _capture.KeepPrevious = true;
            var cap = StreamingMode || Held ? null : CaptureFor(rect);
            // No live picture there: a still does, as long as the window is still in view.
            if (cap is null || !cap.HasImage) return latest && GenieStill(hwnd, rect);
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

            KeepSnapshot(hwnd, new GenieSnapshot { Texture = tex, Srv = srv, Rect = new Native.RECT(l + o.Left, t + o.Top, r + o.Left, b + o.Top) });
            return true;
        }
        catch (Exception ex)
        {
            Log.Write($"Genie capture failed: {ex.Message}");
            return false;
        }
    }

    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(nint hwnd);

    private bool GenieStill(nint hwnd, Native.RECT rect)
    {
        var m = MonitorAt(rect);
        var r = new Native.RECT(Math.Max(rect.Left, m.Left), Math.Max(rect.Top, m.Top), Math.Min(rect.Right, m.Right), Math.Min(rect.Bottom, m.Bottom));
        if (r.Width < 16 || r.Height < 16) return false;
        // Our own glass over the window is in a picture of the screen: ask the window itself then.
        bool covered = _panels.Any(p => p.IsShown && p.View is not MiniView && p.Glass is var g && p.Scale is var k
            && p.Bounds.Left + g.X * k < r.Right && p.Bounds.Left + g.Right * k > r.Left && p.Bounds.Top + g.Y * k < r.Bottom && p.Bounds.Top + g.Bottom * k > r.Top);
        var own = covered && r.Equals(rect) && !IsHungAppWindow(hwnd) ? ScreenGrab.Window(hwnd, rect) : null;
        if ((own ?? ScreenGrab.Screen(r)) is not { } px) return false;
        KeepSnapshot(hwnd, new GenieSnapshot { Pixels = px, W = r.Width, H = r.Height, Format = Format.B8G8R8A8_UNorm, Rect = r });
        return true;
    }

    private void KeepSnapshot(nint hwnd, GenieSnapshot snap)
    {
        if (_snaps.Remove(hwnd, out var old) && !IsRunning(old)) old.Dispose();
        _snapOrder.Remove(hwnd);
        _snaps[hwnd] = snap;
        _snapOrder.Add(hwnd);
        // A few pictures at most: each one is a full window.
        while (_snapOrder.Count > 5)
        {
            nint oldest = _snapOrder[0];
            _snapOrder.RemoveAt(0);
            if (_snaps.Remove(oldest, out var s) && !IsRunning(s)) s.Dispose();
        }
    }

    private bool IsRunning(GenieSnapshot s) => _genie is not null && ReferenceEquals(_genie.Snap, s);

    /// <summary>The window is minimised now: its picture waits in ordinary memory, or goes if it can't.</summary>
    private void ParkOrForget(GenieSnapshot snap)
    {
        bool parked;
        try { parked = Park(snap); }
        catch (Exception ex) { Log.Write($"Genie: could not park a window picture: {ex.Message}"); parked = false; }
        if (parked || snap.Texture is not null) return; // an HDR picture stays on the card
        foreach (var (h, v) in _snaps) if (ReferenceEquals(v, snap)) { _snaps.Remove(h); _snapOrder.Remove(h); break; }
    }

    public bool GenieHasSnapshot(nint hwnd) => _snaps.ContainsKey(hwnd);

    private readonly Dictionary<nint, (GenieSnapshot Snap, IconImage Image)> _previews = new();

    /// <summary>
    /// A small picture of a minimised window, from the one kept for its genie. Windows draws
    /// no live preview of a minimised window, so the hover preview shows this instead.
    /// </summary>
    public IconImage? GeniePreview(nint hwnd, int maxWidth)
    {
        if (!_snaps.TryGetValue(hwnd, out var snap) || snap.Pixels is null || snap.W <= 0 || snap.H <= 0) return null;
        if (_previews.TryGetValue(hwnd, out var cached) && ReferenceEquals(cached.Snap, snap)) return cached.Image;
        int f = Math.Max(1, (int)Math.Ceiling(snap.W / (double)maxWidth));
        int w = Math.Max(1, snap.W / f), h = Math.Max(1, snap.H / f);
        var px = new byte[w * h * 4];
        var src = snap.Pixels;
        int row = snap.W * 4, n = f * f;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int b = 0, g = 0, r = 0;
                for (int dy = 0; dy < f; dy++)
                {
                    int o = (y * f + dy) * row + x * f * 4;
                    for (int dx = 0; dx < f; dx++, o += 4) { b += src[o]; g += src[o + 1]; r += src[o + 2]; }
                }
                int d = (y * w + x) * 4;
                px[d] = (byte)(b / n); px[d + 1] = (byte)(g / n); px[d + 2] = (byte)(r / n); px[d + 3] = 255;
            }
        var image = new IconImage(w, h, px);
        _previews[hwnd] = (snap, image);
        return image;
    }

    /// <summary>The window came back some other way (Alt+Tab, the taskbar…): its picture is stale.</summary>
    public void GenieForget(nint hwnd)
    {
        _previews.Remove(hwnd);
        if (_snaps.Remove(hwnd, out var s) && !IsRunning(s)) s.Dispose();
        _snapOrder.Remove(hwnd);
    }

    /// <summary>Plays the genie into the icon (or, with restore, out of it, calling done at the end).</summary>
    public bool GenieStart(nint hwnd, Native.RECT icon, bool restore, Action? done)
    {
        if (!Ready || !_snaps.TryGetValue(hwnd, out var snap)) return false;
        if (_genie is not null) FinishGenie(); // one at a time: the previous one ends at once
        try { Unpark(snap); }
        catch (Exception ex)
        {
            Log.Write($"Genie: could not bring back a window picture: {ex.Message}");
            GenieForget(hwnd);
            return false;
        }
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
        else ParkOrForget(run.Snap);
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
        // The shader pours downward. For a dock at another edge everything is turned so that
        // the icon is at the bottom, and it turns each pixel back.
        var edge = App.Edge;
        Native.RECT Turn(Native.RECT r)
        {
            r = new Native.RECT(r.Left - gr.Left, r.Top - gr.Top, r.Right - gr.Left, r.Bottom - gr.Top);
            return edge switch
            {
                Edge.Top => new(r.Left, h - r.Bottom, r.Right, h - r.Top),
                Edge.Left => new(r.Top, w - r.Right, r.Bottom, w - r.Left),
                Edge.Right => new(r.Top, r.Left, r.Bottom, r.Right),
                _ => r,
            };
        }
        const float ox = 0, oy = 0;
        var s = Turn(run.Snap.Rect);
        var ic = Turn(run.Icon);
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
            Edge = (float)edge,
            Size = new Vector2(w, h),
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
        SetGenieSeen(StreamingMode);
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
        SetGenieSeen(true);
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

    private bool _genieHidden;

    /// <summary>
    /// Out of our own capture while it shows, but not otherwise: some recorders stop when any
    /// window at all, even a hidden one, asks not to be recorded.
    /// </summary>
    private void SetGenieSeen(bool seen)
    {
        if (_genieHidden == !seen) return;
        _genieHidden = !seen;
        Native.SetWindowDisplayAffinity(_genieWindow, seen ? Native.WDA_NONE : Native.WDA_EXCLUDEFROMCAPTURE);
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
                "Glar.Visual", "Glar Genie", Native.WS_POPUP, 0, 0, 1, 1, 0, 0, instance, 0);
            if (_genieWindow == 0) throw new InvalidOperationException("Could not create the genie window.");
            Native.SetLayeredWindowAttributes(_genieWindow, 0, 255, Native.LWA_ALPHA);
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
        _genie = null;
        // Minimised windows keep their pictures through the rebuild, in ordinary memory.
        foreach (var (hwnd, snap) in _snaps.ToArray())
        {
            bool parked = false;
            if (_genieEnabled && Native.IsWindow(hwnd))
            {
                try { parked = Park(snap); } catch (Exception ex) { Log.Write($"Genie: could not keep a window picture: {ex.Message}"); }
            }
            if (!parked) { snap.Dispose(); _snaps.Remove(hwnd); _snapOrder.Remove(hwnd); }
        }
        if (run is not null && !_snaps.ContainsValue(run.Snap)) run.Snap.Dispose();
        ReleaseGenieSurface();
        _genieVs?.Dispose(); _genieVs = null;
        _geniePs?.Dispose(); _geniePs = null;
        _genieConstants?.Dispose(); _genieConstants = null;
        if (_genieWindow != 0) { Native.ShowWindow(_genieWindow, 0); SetGenieSeen(true); }
        _genieHideAt = 0;
        // A window on its way back out must still come back, animation or not.
        if (run is { Armed: false })
        {
            try { run.Done?.Invoke(); } catch (Exception ex) { Log.Write($"Genie finish: {ex.Message}"); }
        }
        DropOtherScreens();
    }
}
