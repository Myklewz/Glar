using Vortice;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Glar;

/// <summary>
/// The click-through overlays effects play on, one for each monitor something plays on, above
/// everything. They exist only while something plays (and a few seconds after).
/// </summary>
internal sealed partial class GlassEngine
{
    private sealed class Stage
    {
        public required Native.RECT Area;
        public required float Scale;
        public readonly List<Effect> Running = new();
        public nint Window;
        public IDXGISwapChain1? Swap;
        public IDCompositionTarget? Target;
        public IDCompositionVisual? Visual;
        public ID3D11Texture2D? Behind;
        public ID3D11ShaderResourceView? BehindSrv;
        public EffectPicture? Frozen;
        public long IdleSince, RaiseAt;
        public bool Shown;
    }

    private readonly List<Stage> _stages = new();
    private EffectRenderer? _fx;

    /// <summary>Called when the graphics are rebuilt and every kept picture is gone.</summary>
    public Action? EffectsLost;

    public bool FxBusy => _stages.Any(s => s.Running.Count > 0);

    /// <summary>
    /// Starts an effect on this monitor (screen px). With <paramref name="frozen"/> it works on
    /// that picture of the whole monitor instead of what is live behind it.
    /// </summary>
    public bool PlayEffect(Effect e, Native.RECT monitor, float scale, byte[]? frozen = null)
    {
        if (!Ready) { e.Dispose(); return false; }
        var stage = _stages.FirstOrDefault(s => s.Area.Equals(monitor));
        if (stage is null) _stages.Add(stage = new Stage { Area = monitor, Scale = scale });
        try
        {
            stage.Scale = scale;
            Fx.Warm(e.Shaders);
            // Where there is no live picture of the desktop, a still does.
            if (stage.Running.Count == 0 && (StreamingMode || Held || CaptureFor(monitor) is not { HasImage: true })) frozen ??= ScreenGrab.Screen(monitor);
            if (frozen is not null)
            {
                stage.Frozen?.Dispose();
                stage.Frozen = Fx.Upload(frozen, monitor.Width, monitor.Height);
            }
            stage.Running.Add(e);
            // The first frame goes up at once: what it happens to may be vanishing this very moment.
            Render(stage);
            return true;
        }
        catch (Exception ex)
        {
            Log.Write($"Effect {e.GetType().Name} could not start: {ex.Message}");
            if (!stage.Running.Remove(e)) e.Dispose();
            Finish(e);
            Hide(stage);
            return false;
        }
    }

    /// <summary>The effect renderer, for turning pixels into pictures.</summary>
    public EffectRenderer Fx => _fx ??= new EffectRenderer(_device!, _context!);

    /// <summary>A piece of the screen as a picture: straight from the capture, or by asking Windows.</summary>
    public EffectPicture? GrabScreen(Native.RECT rect)
    {
        if (!Ready || rect.Width < 8 || rect.Height < 8) return null;
        var cap = StreamingMode || Held ? null : CaptureFor(rect);
        if (cap is { HasImage: true, Desktop: { } frame })
        {
            var o = cap.Bounds;
            if (rect.Left >= o.Left && rect.Top >= o.Top && rect.Right <= o.Right && rect.Bottom <= o.Bottom)
            {
                var tex = _device!.CreateTexture2D(new Texture2DDescription
                {
                    Width = (uint)rect.Width, Height = (uint)rect.Height, MipLevels = 0, ArraySize = 1, Format = frame.Description.Format,
                    SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget, MiscFlags = ResourceOptionFlags.GenerateMips,
                });
                _context!.CopySubresourceRegion(tex, 0, 0, 0, 0, frame, 0, new Box(rect.Left - o.Left, rect.Top - o.Top, 0, rect.Right - o.Left, rect.Bottom - o.Top, 1));
                var srv = _device.CreateShaderResourceView(tex);
                _context.GenerateMips(srv);
                return new EffectPicture { Texture = tex, Srv = srv, Width = rect.Width, Height = rect.Height, Rect = rect };
            }
        }
        var px = ScreenGrab.Screen(rect);
        return px is null ? null : Fx.Upload(px, rect.Width, rect.Height, rect);
    }

    /// <summary>Advances and draws the effects. True while any runs.</summary>
    public bool EffectStep(float dt)
    {
        bool busy = false;
        foreach (var s in _stages.ToArray())
        {
            if (s.Running.Count == 0)
            {
                if (s.Shown) Hide(s);
                if (s.IdleSince == 0) s.IdleSince = Environment.TickCount64;
                if (Environment.TickCount64 - s.IdleSince > 6000) Drop(s);
                continue;
            }
            busy = true;
            try
            {
                foreach (var e in s.Running) e.Time += dt;
                for (int i = s.Running.Count - 1; i >= 0; i--)
                {
                    if (i >= s.Running.Count || s.Running[i].Time < s.Running[i].Length) continue;
                    var e = s.Running[i];
                    s.Running.RemoveAt(i);
                    Finish(e);
                }
                if (s.Running.Count > 0) Render(s);
                else Hide(s);
            }
            catch (Exception ex)
            {
                Log.Write($"Effects failed: {ex}");
                End(s);
            }
        }
        return busy;
    }

    /// <summary>Stops everything at once (a game starts, the screen changes).</summary>
    public void EndEffects()
    {
        foreach (var s in _stages.ToArray()) End(s);
    }

    private void End(Stage s)
    {
        var all = s.Running.ToArray();
        s.Running.Clear();
        foreach (var e in all) Finish(e);
        Hide(s);
    }

    private static void Finish(Effect e)
    {
        try { e.Done?.Invoke(); } catch (Exception ex) { Log.Write($"After {e.GetType().Name}: {ex.Message}"); }
        e.Done = null;
        e.Dispose();
    }

    private void Render(Stage s)
    {
        EnsureSurface(s);
        var r = Fx;
        r.Width = s.Area.Width;
        r.Height = s.Area.Height;
        r.Scale = s.Scale;
        r.Behind = s.Frozen?.Srv ?? LiveBehind(s);
        using (var back = s.Swap!.GetBuffer<ID3D11Texture2D>(0))
        using (var rtv = _device!.CreateRenderTargetView(back))
        {
            r.Begin(rtv);
            foreach (var e in s.Running) e.Draw(r);
            r.End();
        }
        s.Swap.Present(0, PresentFlags.None);
        long now = Environment.TickCount64;
        if (!s.Shown || now >= s.RaiseAt)
        {
            // In streaming mode people watching should see it; otherwise it must stay out of our own capture.
            if (!s.Shown) Native.SetWindowDisplayAffinity(s.Window, StreamingMode || App._tracing ? Native.WDA_NONE : Native.WDA_EXCLUDEFROMCAPTURE);
            // Above the dock too, which puts itself on top every now and then.
            s.RaiseAt = now + 120;
            s.Shown = true;
            Native.SetWindowPos(s.Window, Native.HWND_TOPMOST, s.Area.Left, s.Area.Top, s.Area.Width, s.Area.Height, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        }
    }

    /// <summary>The desktop as it is now, without this overlay in it; the wallpaper when that can't be had.</summary>
    private ID3D11ShaderResourceView? LiveBehind(Stage s)
    {
        var cap = StreamingMode ? null : CaptureFor(s.Area);
        if (cap is not { HasImage: true, Desktop: { } frame }) return WallFor(s.Area)?.Srv;
        var d = frame.Description;
        if (s.Behind is null || s.Behind.Description.Width != d.Width || s.Behind.Description.Height != d.Height || s.Behind.Description.Format != d.Format)
        {
            s.BehindSrv?.Dispose();
            s.Behind?.Dispose();
            s.Behind = _device!.CreateTexture2D(new Texture2DDescription
            {
                Width = d.Width, Height = d.Height, MipLevels = 6, ArraySize = 1, Format = d.Format, SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget, MiscFlags = ResourceOptionFlags.GenerateMips,
            });
            s.BehindSrv = _device.CreateShaderResourceView(s.Behind);
        }
        _context!.CopySubresourceRegion(s.Behind, 0, 0, 0, 0, frame, 0, new Box(0, 0, 0, (int)d.Width, (int)d.Height, 1));
        _context.GenerateMips(s.BehindSrv!);
        return s.BehindSrv;
    }

    private void EnsureSurface(Stage s)
    {
        s.IdleSince = 0;
        if (s.Window == 0)
        {
            s.Window = Native.CreateWindowExW(
                Native.WS_EX_TOPMOST | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_NOREDIRECTIONBITMAP | Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT,
                "Glar.Visual", "Glar Effects", Native.WS_POPUP, 0, 0, 1, 1, 0, 0, Native.GetModuleHandleW(null), 0);
            if (s.Window == 0) throw new InvalidOperationException("Could not create the effects window.");
            Native.SetLayeredWindowAttributes(s.Window, 0, 255, Native.LWA_ALPHA);
        }
        if (s.Swap is not null) return;
        s.Swap = _factory!.CreateSwapChainForComposition(_device!, new SwapChainDescription1
        {
            Width = (uint)s.Area.Width, Height = (uint)s.Area.Height, Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
            BufferUsage = Usage.RenderTargetOutput, BufferCount = 2, Scaling = Scaling.Stretch, SwapEffect = SwapEffect.FlipSequential,
            AlphaMode = Vortice.DXGI.AlphaMode.Premultiplied,
        });
        _dcomp!.CreateTargetForHwnd(s.Window, true, out s.Target).CheckError();
        _dcomp.CreateVisual(out s.Visual).CheckError();
        s.Visual.SetContent(s.Swap).CheckError();
        s.Target.SetRoot(s.Visual).CheckError();
        _dcomp.Commit();
    }

    private void Hide(Stage s)
    {
        s.Shown = false;
        s.Frozen?.Dispose();
        s.Frozen = null;
        s.IdleSince = Environment.TickCount64;
        if (s.Window == 0) return;
        Native.ShowWindow(s.Window, 0);
        Native.SetWindowDisplayAffinity(s.Window, Native.WDA_NONE);
        try
        {
            if (s.Swap is null || _device is null) return;
            using var back = s.Swap.GetBuffer<ID3D11Texture2D>(0);
            using var rtv = _device.CreateRenderTargetView(back);
            _context!.ClearRenderTargetView(rtv, new Color4(0, 0, 0, 0));
            s.Swap.Present(0, PresentFlags.None);
        }
        catch (Exception ex)
        {
            Log.Write($"Effects clear: {ex.Message}");
        }
    }

    private void Drop(Stage s)
    {
        s.Visual?.Dispose();
        s.Target?.Dispose();
        s.Swap?.Dispose();
        s.BehindSrv?.Dispose();
        s.Behind?.Dispose();
        s.Frozen?.Dispose();
        if (s.Window != 0) Native.DestroyWindow(s.Window);
        _stages.Remove(s);
    }

    /// <summary>Called from Reset: everything on the graphics card goes.</summary>
    private void ReleaseEffects()
    {
        EndEffects();
        EffectsLost?.Invoke();
        foreach (var s in _stages.ToArray()) Drop(s);
        _fx?.Dispose();
        _fx = null;
    }
}
