using Vortice;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Glar;

/// <summary>
/// The click-through overlay effects play on: one monitor at a time, above everything. It
/// exists only while something plays (and a few seconds after).
/// </summary>
internal sealed partial class GlassEngine
{
    private readonly List<Effect> _fxRunning = new();
    private EffectRenderer? _fx;
    private nint _fxWindow;
    private IDXGISwapChain1? _fxSwap;
    private IDCompositionTarget? _fxTarget;
    private IDCompositionVisual? _fxVisual;
    private ID3D11Texture2D? _fxBehind;
    private ID3D11ShaderResourceView? _fxBehindSrv;
    private EffectPicture? _fxFrozen;
    private Native.RECT _fxArea;
    private long _fxIdleSince, _fxRaiseAt;
    private bool _fxShown;

    /// <summary>Called when the graphics are rebuilt and every kept picture is gone.</summary>
    public Action? EffectsLost;

    public bool FxBusy => _fxRunning.Count > 0;

    /// <summary>
    /// Starts an effect on this monitor (screen px). With <paramref name="frozen"/> it works on
    /// that picture of the whole screen instead of what is live behind it.
    /// </summary>
    public bool PlayEffect(Effect e, Native.RECT monitor, float scale, byte[]? frozen = null)
    {
        if (!Ready) { e.Dispose(); return false; }
        try
        {
            if (_fxRunning.Count > 0 && !monitor.Equals(_fxArea)) EndEffects();
            _fxArea = monitor;
            var r = Fx;
            r.Width = monitor.Width;
            r.Height = monitor.Height;
            r.Scale = scale;
            r.Warm(e.Shaders);
            // While screen recording is on there is no live picture of the desktop: a still does.
            if (StreamingMode && _fxRunning.Count == 0) frozen ??= ScreenGrab.Screen(monitor);
            if (frozen is not null)
            {
                _fxFrozen?.Dispose();
                _fxFrozen = r.Upload(frozen, monitor.Width, monitor.Height);
            }
            _fxRunning.Add(e);
            // The first frame goes up at once: what it happens to may be vanishing this very moment.
            RenderEffects();
            return true;
        }
        catch (Exception ex)
        {
            Log.Write($"Effect {e.GetType().Name} could not start: {ex.Message}");
            if (!_fxRunning.Remove(e)) e.Dispose();
            Finish(e);
            HideEffects();
            return false;
        }
    }

    /// <summary>The effect renderer, for turning pixels into pictures.</summary>
    public EffectRenderer Fx => _fx ??= new EffectRenderer(_device!, _context!);

    /// <summary>A piece of the screen as a picture: straight from the capture, or by asking Windows.</summary>
    public EffectPicture? GrabScreen(Native.RECT rect)
    {
        if (!Ready || rect.Width < 8 || rect.Height < 8) return null;
        var cap = StreamingMode ? null : CaptureFor(rect);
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
        if (_fxRunning.Count == 0)
        {
            if (_fxShown) HideEffects();
            if (_fxIdleSince != 0 && Environment.TickCount64 - _fxIdleSince > 6000) ReleaseEffectSurface();
            return false;
        }
        try
        {
            foreach (var e in _fxRunning) e.Time += dt;
            for (int i = _fxRunning.Count - 1; i >= 0; i--)
            {
                if (_fxRunning[i].Time < _fxRunning[i].Length) continue;
                var e = _fxRunning[i];
                _fxRunning.RemoveAt(i);
                Finish(e);
            }
            if (_fxRunning.Count > 0) RenderEffects();
            else HideEffects();
        }
        catch (Exception ex)
        {
            Log.Write($"Effects failed: {ex}");
            EndEffects();
        }
        return true;
    }

    /// <summary>Stops everything at once (a game starts, the screen changes).</summary>
    public void EndEffects()
    {
        var all = _fxRunning.ToArray();
        _fxRunning.Clear();
        foreach (var e in all) Finish(e);
        HideEffects();
    }

    private static void Finish(Effect e)
    {
        try { e.Done?.Invoke(); } catch (Exception ex) { Log.Write($"After {e.GetType().Name}: {ex.Message}"); }
        e.Done = null;
        e.Dispose();
    }

    private void RenderEffects()
    {
        EnsureEffectSurface();
        var r = _fx!;
        r.Behind = _fxFrozen?.Srv ?? LiveBehind();
        using (var back = _fxSwap!.GetBuffer<ID3D11Texture2D>(0))
        using (var rtv = _device!.CreateRenderTargetView(back))
        {
            r.Begin(rtv);
            foreach (var e in _fxRunning) e.Draw(r);
            r.End();
        }
        _fxSwap.Present(0, PresentFlags.None);
        long now = Environment.TickCount64;
        if (!_fxShown || now >= _fxRaiseAt)
        {
            // Above the dock too, which puts itself on top every now and then.
            _fxRaiseAt = now + 120;
            _fxShown = true;
            Native.SetWindowPos(_fxWindow, Native.HWND_TOPMOST, _fxArea.Left, _fxArea.Top, _fxArea.Width, _fxArea.Height, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        }
    }

    /// <summary>The desktop as it is now, without this overlay in it; the wallpaper when that can't be had.</summary>
    private ID3D11ShaderResourceView? LiveBehind()
    {
        var cap = StreamingMode ? null : CaptureFor(_fxArea);
        if (cap is not { HasImage: true, Desktop: { } frame }) { EnsureWallpaper(); return _wallpaperSrv; }
        var d = frame.Description;
        if (_fxBehind is null || _fxBehind.Description.Width != d.Width || _fxBehind.Description.Height != d.Height || _fxBehind.Description.Format != d.Format)
        {
            _fxBehindSrv?.Dispose();
            _fxBehind?.Dispose();
            _fxBehind = _device!.CreateTexture2D(new Texture2DDescription
            {
                Width = d.Width, Height = d.Height, MipLevels = 6, ArraySize = 1, Format = d.Format, SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget, MiscFlags = ResourceOptionFlags.GenerateMips,
            });
            _fxBehindSrv = _device.CreateShaderResourceView(_fxBehind);
        }
        _context!.CopySubresourceRegion(_fxBehind, 0, 0, 0, 0, frame, 0, new Box(0, 0, 0, (int)d.Width, (int)d.Height, 1));
        _context.GenerateMips(_fxBehindSrv!);
        return _fxBehindSrv;
    }

    private void EnsureEffectSurface()
    {
        _fxIdleSince = 0;
        if (_fxWindow == 0)
        {
            _fxWindow = Native.CreateWindowExW(
                Native.WS_EX_TOPMOST | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_NOREDIRECTIONBITMAP | Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT,
                "Glar.Visual", "Glar Effects", Native.WS_POPUP, 0, 0, 1, 1, 0, 0, Native.GetModuleHandleW(null), 0);
            if (_fxWindow == 0) throw new InvalidOperationException("Could not create the effects window.");
            Native.SetLayeredWindowAttributes(_fxWindow, 0, 255, Native.LWA_ALPHA);
        }
        int w = _fxArea.Width, h = _fxArea.Height;
        if (_fxSwap is not null && (_fxSwap.Description1.Width != w || _fxSwap.Description1.Height != h)) ReleaseEffectSurface();
        if (_fxSwap is not null) return;
        // In streaming mode people watching should see it; otherwise it must stay out of our own capture.
        Native.SetWindowDisplayAffinity(_fxWindow, StreamingMode || App._tracing ? 0 : Native.WDA_EXCLUDEFROMCAPTURE);
        _fxSwap = _factory!.CreateSwapChainForComposition(_device!, new SwapChainDescription1
        {
            Width = (uint)w, Height = (uint)h, Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
            BufferUsage = Usage.RenderTargetOutput, BufferCount = 2, Scaling = Scaling.Stretch, SwapEffect = SwapEffect.FlipSequential,
            AlphaMode = Vortice.DXGI.AlphaMode.Premultiplied,
        });
        _dcomp!.CreateTargetForHwnd(_fxWindow, true, out _fxTarget).CheckError();
        _dcomp.CreateVisual(out _fxVisual).CheckError();
        _fxVisual.SetContent(_fxSwap).CheckError();
        _fxTarget.SetRoot(_fxVisual).CheckError();
        _dcomp.Commit();
    }

    private void HideEffects()
    {
        _fxShown = false;
        _fxFrozen?.Dispose();
        _fxFrozen = null;
        _fxIdleSince = Environment.TickCount64;
        if (_fxWindow == 0) return;
        Native.ShowWindow(_fxWindow, 0);
        try
        {
            if (_fxSwap is null || _device is null) return;
            using var back = _fxSwap.GetBuffer<ID3D11Texture2D>(0);
            using var rtv = _device.CreateRenderTargetView(back);
            _context!.ClearRenderTargetView(rtv, new Color4(0, 0, 0, 0));
            _fxSwap.Present(0, PresentFlags.None);
        }
        catch (Exception ex)
        {
            Log.Write($"Effects clear: {ex.Message}");
        }
    }

    private void ReleaseEffectSurface()
    {
        _fxIdleSince = 0;
        _fxVisual?.Dispose(); _fxVisual = null;
        _fxTarget?.Dispose(); _fxTarget = null;
        _fxSwap?.Dispose(); _fxSwap = null;
        _fxBehindSrv?.Dispose(); _fxBehindSrv = null;
        _fxBehind?.Dispose(); _fxBehind = null;
    }

    /// <summary>Called from Reset: everything on the graphics card goes.</summary>
    private void ReleaseEffects()
    {
        EndEffects();
        EffectsLost?.Invoke();
        ReleaseEffectSurface();
        _fx?.Dispose();
        _fx = null;
    }
}
