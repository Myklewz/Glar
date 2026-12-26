using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.Direct2D1;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;

namespace Glar;

internal enum MouseButton { Left, Right, Middle }

/// <summary>What a glass panel shows and how it reacts. Coordinates are DIPs relative to the panel window.</summary>
/// <summary>
/// What makes the glass feel alive, in window DIPs: a lens that follows the mouse,
/// the ripple of the last click and the colours icons spill into the glass.
/// </summary>
internal sealed class GlassFx
{
    public const int MaxGlows = 16;
    public Vector2 Cursor;
    public float CursorRadius = 34;
    public float CursorAmount;
    public Vector2 RippleAt;
    /// <summary>Seconds since the last click; negative when there is no ripple.</summary>
    public float RippleAge = -1;
    public readonly List<(Vector2 Center, float Radius, float Strength, Vector3 Color)> Glows = new();

    public void Ripple(Vector2 at)
    {
        RippleAt = at;
        RippleAge = 0;
    }

    /// <summary>Ages the ripple. True while it is still running.</summary>
    public bool Step(float dt)
    {
        if (RippleAge < 0) return false;
        RippleAge += dt;
        if (RippleAge > 1.4f) RippleAge = -1;
        return RippleAge >= 0;
    }
}

internal abstract class PanelView
{
    public GlassPanel Panel { get; internal set; } = null!;
    protected static App App => App.Current;

    /// <summary>Frosted panels (launcher, menus) blur more, so text stays readable. The dock is clear.</summary>
    public virtual bool Frosted => true;

    /// <summary>This glass takes the album colours like everything else; the dock, the player and the notch have their own way with them.</summary>
    public virtual bool TakesAlbum => false;

    /// <summary>The ink for glass that brings its own colour: 0 white, 1 dark. Null: whatever reads best on what is behind it.</summary>
    public virtual float? OwnInk => null;

    /// <summary>Living-glass state the shader reads: lens under the mouse, click ripple, icon colours.</summary>
    public GlassFx Fx { get; } = new();

    public abstract void Draw(DrawContext dc);

    /// <summary>Advance animations. Return true while anything still moves.</summary>
    public virtual bool Update(float dt) => false;

    public virtual void OnMouseMove(Vector2 p) { }
    public virtual void OnMouseLeave() { }
    public virtual void OnMouseDown(Vector2 p, MouseButton button) { }
    public virtual void OnMouseUp(Vector2 p, MouseButton button) { }
    public virtual void OnMouseWheel(Vector2 p, float notches) { }
    public virtual void OnKeyDown(int vk) { }
    public virtual void OnChar(char c) { }
    public virtual void OnDeactivated() { }
    public virtual void OnHidden() { }
    public virtual nint CursorAt(Vector2 p) => 0;

    public void Invalidate()
    {
        if (Panel is not null) Panel.Dirty = true;
    }
}

/// <summary>
/// One piece of glass on screen. Each panel is made of two windows, both left out
/// of screen capture:
///   • the visual window, which is click-through and shows the rendered glass
///     through DirectComposition (it is larger than the glass, to leave room for
///     the shadow and for things that pop out above it);
///   • the input window, the same size, invisible (alpha 1/255) and cut by a
///     window region to the exact glass shape, so only the glass takes clicks.
/// </summary>
internal sealed class GlassPanel : IDisposable
{
    private const string VisualClass = "Glar.Visual";
    private const string InputClass = "Glar.Input";
    private static readonly Dictionary<nint, GlassPanel> ByInputHandle = new();
    private static Native.WndProc? _visualProc, _inputProc;

    public PanelView View { get; }
    public string Name { get; }
    public nint VisualHandle { get; }
    public nint InputHandle { get; }
    public bool Activatable { get; }

    /// <summary>Window rectangle on screen, in physical pixels.</summary>
    public Native.RECT Bounds { get; private set; }
    /// <summary>Where the glass sits inside the window, in DIPs.</summary>
    public RectF Glass { get; private set; }
    public float Radius { get; private set; }
    /// <summary>Pixels per DIP on the monitor it is on: set for docks and when a popup is placed.</summary>
    public float Scale { get => _scale ?? App.Current.Scale; set => _scale = value; }
    private float? _scale;

    public bool IsShown { get; private set; }
    /// <summary>When the panel was last hidden (TickCount64), so idle panels can hand back their GPU memory.</summary>
    public long HiddenAt { get; private set; }
    public bool Wanted { get; private set; }
    public bool Dirty { get; set; } = true;
    public Smooth Opacity = new(0, 16);
    public Spring Zoom = new(1, 380, 26);
    /// <summary>The point (DIP, window-relative) the panel grows from when it opens.</summary>
    public Vector2 ZoomOrigin;
    /// <summary>Smoothed brightness of what's behind the panel (0..1); picks the ink colour.</summary>
    public Smooth Ink = new(0, 4);
    /// <summary>
    /// Where the background is partly bright and partly dark, no ink reads everywhere: the glass
    /// itself then turns a little darker (or lighter, under dark ink), as far as this says.
    /// </summary>
    public Smooth Veil = new(0, 5);

    private bool _tracking;
    private nint _capture;

    // GPU resources, owned by GlassEngine.
    internal IDXGISwapChain1? SwapChain;
    internal ID3D11RenderTargetView? Rtv;
    internal ID2D1Bitmap1? D2DTarget;
    internal int SwapWidth, SwapHeight;
    internal ID3D11Texture2D? Backdrop;
    internal ID3D11ShaderResourceView? BackdropSrv;
    internal int BackdropWidth, BackdropHeight;
    internal IDCompositionTarget? CompTarget;
    internal IDCompositionVisual? CompVisual;
    internal IDCompositionEffectGroup? CompEffect;
    internal IDCompositionScaleTransform? CompScale;
    internal long NextLumaTicks;

    public GlassPanel(PanelView view, string name, bool activatable)
    {
        View = view;
        Name = name;
        Activatable = activatable;
        view.Panel = this;
        RegisterClasses();

        nint instance = Native.GetModuleHandleW(null);
        const uint common = Native.WS_EX_TOPMOST | Native.WS_EX_TOOLWINDOW;
        VisualHandle = Native.CreateWindowExW(
            common | Native.WS_EX_NOACTIVATE | Native.WS_EX_NOREDIRECTIONBITMAP | Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT,
            VisualClass, "Glar " + name, Native.WS_POPUP, 0, 0, 1, 1, 0, 0, instance, 0);
        InputHandle = Native.CreateWindowExW(
            common | Native.WS_EX_LAYERED | (activatable ? 0 : Native.WS_EX_NOACTIVATE),
            InputClass, "Glar " + name, Native.WS_POPUP, 0, 0, 1, 1, 0, 0, instance, 0);
        if (VisualHandle == 0 || InputHandle == 0)
        {
            throw new InvalidOperationException($"CreateWindowEx failed ({Marshal.GetLastWin32Error()}).");
        }

        // A layered window stays invisible until its alpha is set. 255 here; the real
        // transparency comes from the DirectComposition content.
        Native.SetLayeredWindowAttributes(VisualHandle, 0, 255, Native.LWA_ALPHA);
        // 1/255 is invisible to the eye but still takes mouse input (0 would not).
        Native.SetLayeredWindowAttributes(InputHandle, 0, 1, Native.LWA_ALPHA);

        if (!Native.SetWindowDisplayAffinity(VisualHandle, Native.WDA_EXCLUDEFROMCAPTURE) ||
            !Native.SetWindowDisplayAffinity(InputHandle, Native.WDA_EXCLUDEFROMCAPTURE))
        {
            throw new PlatformNotSupportedException(
                "This Windows version can't leave a window out of screen capture. " +
                "Glar needs Windows 10 version 2004 (May 2020 Update) or newer.");
        }
        SetSeen(true); // until it shows
        ByInputHandle[InputHandle] = this;
    }

    /// <summary>
    /// Whether screen capture and streaming apps see the panels. Off by default: the glass
    /// reads the live screen, and would see itself.
    /// </summary>
    public static volatile bool SeenByCapture;

    /// <summary>
    /// Brings what capture apps see of it up to date. Only a panel on show is ever left out:
    /// some game recorders stop when any window at all, even a hidden one, asks for that.
    /// Works from any thread.
    /// </summary>
    public void ApplySeen() => SetSeen(SeenByCapture || !IsShown);

    private void SetSeen(bool seen)
    {
        uint mode = seen ? Native.WDA_NONE : Native.WDA_EXCLUDEFROMCAPTURE;
        Native.SetWindowDisplayAffinity(VisualHandle, mode);
        Native.SetWindowDisplayAffinity(InputHandle, mode);
    }

    private static void RegisterClasses()
    {
        if (_visualProc is not null) return;
        _visualProc = (h, m, w, l) => m switch
        {
            Native.WM_NCHITTEST => Native.HTTRANSPARENT,
            Native.WM_MOUSEACTIVATE => Native.MA_NOACTIVATE,
            _ => Native.DefWindowProcW(h, m, w, l),
        };
        _inputProc = InputProc;
        nint instance = Native.GetModuleHandleW(null);
        foreach (var (name, proc) in new[] { (VisualClass, _visualProc), (InputClass, _inputProc) })
        {
            var wc = new Native.WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf<Native.WNDCLASSEX>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(proc),
                hInstance = instance,
                hCursor = Native.LoadCursorW(0, Native.IDC_ARROW),
                lpszClassName = name,
            };
            Native.RegisterClassExW(ref wc);
        }
    }

    /// <summary>Moves and sizes the window (physical pixels).</summary>
    public void SetBounds(Native.RECT bounds)
    {
        if (bounds.Equals(Bounds)) return;
        Bounds = bounds;
        Native.SetWindowPos(InputHandle, Native.HWND_TOPMOST, bounds.Left, bounds.Top, bounds.Width, bounds.Height, Native.SWP_NOACTIVATE);
        Native.SetWindowPos(VisualHandle, InputHandle, bounds.Left, bounds.Top, bounds.Width, bounds.Height, Native.SWP_NOACTIVATE);
        Dirty = true;
        UpdateRegion();
    }

    /// <summary>Sets the glass shape inside the window (DIPs).</summary>
    public void SetGlass(RectF glass, float radius)
    {
        if (glass == Glass && radius == Radius) return;
        bool regionChanged = PxRect(glass) != PxRect(Glass) || (int)(radius * Scale) != (int)(Radius * Scale);
        Glass = glass;
        Radius = radius;
        Dirty = true;
        if (regionChanged) UpdateRegion();
    }

    private (int, int, int, int) PxRect(RectF r) =>
        ((int)MathF.Floor(r.X * Scale), (int)MathF.Floor(r.Y * Scale), (int)MathF.Ceiling(r.Right * Scale), (int)MathF.Ceiling(r.Bottom * Scale));

    private void UpdateRegion()
    {
        var (l, t, r, b) = PxRect(Glass);
        int d = (int)MathF.Round(Radius * Scale * 2);
        Native.SetWindowRgn(InputHandle, Native.CreateRoundRectRgn(l, t, r + 1, b + 1, d, d), true);
    }

    public void Show(bool animate = true)
    {
        Wanted = true;
        if (!IsShown)
        {
            IsShown = true;
            ApplySeen();
            Dirty = true;
            if (animate)
            {
                Opacity.Value = 0;
                Zoom.Snap(0.94f);
            }
            Native.ShowWindow(VisualHandle, Native.SW_SHOWNOACTIVATE);
            Native.ShowWindow(InputHandle, Native.SW_SHOWNOACTIVATE);
            Native.SetWindowPos(InputHandle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            Native.SetWindowPos(VisualHandle, InputHandle, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }
        else if (!Native.IsWindowVisible(InputHandle))
        {
            // Shown again while still fading out: Hide took the input window away at
            // once, so bring it back, or the glass would be there but let clicks through.
            Native.ShowWindow(InputHandle, Native.SW_SHOWNOACTIVATE);
            Native.SetWindowPos(InputHandle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            Native.SetWindowPos(VisualHandle, InputHandle, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }
        Opacity.Target = 1;
        Zoom.Target = 1;
        if (!animate) { Opacity.Snap(1); Zoom.Snap(1); }
        if (Activatable)
        {
            Activate();
        }
    }

    public void Activate()
    {
        Native.NudgeInput();
        Native.SetForegroundWindow(InputHandle);
        Native.SetFocus(InputHandle);
    }

    public void Hide(bool animate = true)
    {
        if (!Wanted && !IsShown) return;
        Wanted = false;
        Opacity.Target = 0;
        Zoom.Target = 0.97f;
        // Stop taking clicks right away, even while fading out.
        Native.ShowWindow(InputHandle, Native.SW_HIDE);
        ReleaseMouse();
        if (!animate) Opacity.Snap(0);
        View.OnHidden();
    }

    /// <summary>Advances the open/close animation. Returns true while it is moving.</summary>
    public bool StepTransition(float dt)
    {
        if (!IsShown) return false;
        bool moving = Opacity.Step(dt) | Zoom.Step(dt);
        if (Ink.Step(dt) | Veil.Step(dt)) moving = Dirty = true; // over a still picture nothing else would redraw it
        if (!Wanted && Opacity.Value <= 0.001f)
        {
            IsShown = false;
            HiddenAt = Environment.TickCount64;
            Native.ShowWindow(VisualHandle, Native.SW_HIDE);
            ApplySeen();
            return false;
        }
        return moving;
    }

    /// <summary>
    /// If the pointer is over the glass but another app's window would get the click
    /// (it climbed above us in the topmost band), puts the panel back on top.
    /// </summary>
    private long _nextOnTopLog;

    public void Raise()
    {
        Native.SetWindowPos(InputHandle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        Native.SetWindowPos(VisualHandle, InputHandle, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    /// <summary>The window is where it was put. Windows moves windows itself when monitors change or wake up.</summary>
    public void KeepInPlace()
    {
        if (!Native.GetWindowRect(InputHandle, out var a) || !Native.GetWindowRect(VisualHandle, out var b) || a.Equals(Bounds) && b.Equals(Bounds)) return;
        Log.Write($"{Name}: found at {a}, belongs at {Bounds}: put back");
        var want = Bounds;
        Bounds = default;
        SetBounds(want);
    }

    public void KeepOnTop()
    {
        if (!IsShown || !Wanted || !Native.GetCursorPos(out var pt) || !ContainsScreenPoint(pt.X, pt.Y)) return;
        nint root = Native.GetAncestor(Native.WindowFromPoint(pt), Native.GA_ROOT);
        if (root == 0 || root == InputHandle) return;
        Native.GetWindowThreadProcessId(root, out uint pid);
        if (pid == Environment.ProcessId) return; // one of our own popups or menus
        if (Environment.TickCount64 >= _nextOnTopLog)
        {
            _nextOnTopLog = Environment.TickCount64 + 10_000;
            Log.Write($"{Name}: {Native.GetClassName(root)} was above the glass, taking clicks; back on top");
        }
        if (!Native.IsWindowVisible(InputHandle)) Native.ShowWindow(InputHandle, Native.SW_SHOWNOACTIVATE);
        Native.SetWindowPos(InputHandle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        Native.SetWindowPos(VisualHandle, InputHandle, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    public bool ContainsScreenPoint(int x, int y)
    {
        if (!IsShown || !Wanted) return false;
        float px = (x - Bounds.Left) / Scale, py = (y - Bounds.Top) / Scale;
        return Glass.Inflate(2).Contains(new Vector2(px, py));
    }

    /// <summary>Converts a screen point (px) to this panel's DIP coordinates.</summary>
    public Vector2 FromScreen(int x, int y) => new((x - Bounds.Left) / Scale, (y - Bounds.Top) / Scale);

    /// <summary>Converts a DIP point in this panel to screen pixels.</summary>
    public Native.POINT ToScreen(Vector2 p) => new(Bounds.Left + (int)(p.X * Scale), Bounds.Top + (int)(p.Y * Scale));

    public void CaptureMouse()
    {
        _capture = Native.SetCapture(InputHandle);
    }

    public void ReleaseMouse()
    {
        if (_capture != 0 || true) Native.ReleaseCapture();
        _capture = 0;
    }

    private static nint InputProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        if (!ByInputHandle.TryGetValue(hwnd, out var panel))
        {
            return Native.DefWindowProcW(hwnd, msg, wParam, lParam);
        }
        try
        {
            return panel.HandleInput(hwnd, msg, wParam, lParam);
        }
        catch (Exception ex)
        {
            Log.Write($"{panel.Name}: message 0x{msg:X4} failed: {ex}");
            return Native.DefWindowProcW(hwnd, msg, wParam, lParam);
        }
    }

    private nint HandleInput(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        Vector2 Point() => new(Native.LoWordSigned(lParam) / Scale, Native.HiWordSigned(lParam) / Scale);
        if (msg is >= Native.WM_MOUSEMOVE and <= Native.WM_MOUSEWHEEL) App.PointerOn(this, pressed: msg != Native.WM_MOUSEMOVE);

        switch (msg)
        {
            case Native.WM_MOUSEACTIVATE:
                return Activatable ? Native.DefWindowProcW(hwnd, msg, wParam, lParam) : Native.MA_NOACTIVATE;

            case Native.WM_MOUSEMOVE:
                if (!_tracking)
                {
                    var tme = new Native.TRACKMOUSEEVENT { cbSize = (uint)Marshal.SizeOf<Native.TRACKMOUSEEVENT>(), dwFlags = Native.TME_LEAVE, hwndTrack = hwnd };
                    Native.TrackMouseEvent(ref tme);
                    _tracking = true;
                }
                View.OnMouseMove(Point());
                return 0;

            case Native.WM_MOUSELEAVE:
                _tracking = false;
                View.OnMouseLeave();
                return 0;

            case Native.WM_LBUTTONDOWN:
            case Native.WM_LBUTTONDBLCLK:
                View.OnMouseDown(Point(), MouseButton.Left);
                return 0;
            case Native.WM_LBUTTONUP:
                View.OnMouseUp(Point(), MouseButton.Left);
                return 0;
            case Native.WM_RBUTTONDOWN:
                View.OnMouseDown(Point(), MouseButton.Right);
                return 0;
            case Native.WM_RBUTTONUP:
                View.OnMouseUp(Point(), MouseButton.Right);
                return 0;
            case Native.WM_MBUTTONDOWN:
                View.OnMouseDown(Point(), MouseButton.Middle);
                return 0;
            case Native.WM_MBUTTONUP:
                View.OnMouseUp(Point(), MouseButton.Middle);
                return 0;

            case Native.WM_MOUSEWHEEL:
            {
                var pt = new Native.POINT(Native.LoWordSigned(lParam), Native.HiWordSigned(lParam));
                View.OnMouseWheel(FromScreen(pt.X, pt.Y), Native.HiWordSigned(wParam) / 120f);
                return 0;
            }

            case Native.WM_CONTEXTMENU:
                return 0; // right clicks are handled in OnMouseUp

            case Native.WM_KEYDOWN:
            case Native.WM_SYSKEYDOWN:
                View.OnKeyDown((int)wParam);
                return 0;

            case Native.WM_CHAR:
                View.OnChar((char)wParam);
                return 0;

            case Native.WM_ACTIVATE:
                if ((wParam & 0xFFFF) == Native.WA_INACTIVE)
                {
                    View.OnDeactivated();
                }
                break;

            case Native.WM_SETCURSOR:
            {
                Native.GetCursorPos(out var pt);
                nint cursor = View.CursorAt(FromScreen(pt.X, pt.Y));
                Native.SetCursor(cursor != 0 ? cursor : Native.LoadCursorW(0, Native.IDC_ARROW));
                return 1;
            }
        }
        return Native.DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        ByInputHandle.Remove(InputHandle);
        Native.DestroyWindow(InputHandle);
        Native.DestroyWindow(VisualHandle);
    }
}
