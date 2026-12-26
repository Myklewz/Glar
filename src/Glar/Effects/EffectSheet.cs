using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.Direct2D1;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;
using D2DPixelFormat = Vortice.DCommon.PixelFormat;

namespace Glar;

/// <summary>
/// Glar.exe --effects folder [name]: draws every effect, moment by moment, onto a made-up
/// desktop and saves the pictures. For judging how they look without catching them live.
/// </summary>
internal static class EffectSheet
{
    public const int W = 1280, H = 800;
    /// <summary>The dock on the made-up desktop.</summary>
    public static readonly RectF Dock = new(390, 722, 500, 58);

    private sealed class Stage : IDisposable
    {
        public required EffectRenderer Renderer;
        public required ID3D11Texture2D Target, Staging;
        public required ID3D11RenderTargetView Rtv;
        public required byte[] Desk;
        public required EffectPicture DeskPicture;
        public required ID2D1DeviceContext D2D;
        public required DrawContext Pen;

        public byte[] Read()
        {
            var ctx = Renderer.Context;
            ctx.CopyResource(Staging, Target);
            var map = ctx.Map(Staging, 0, MapMode.Read);
            var px = new byte[W * H * 4];
            for (int y = 0; y < H; y++) Marshal.Copy(map.DataPointer + (nint)(y * map.RowPitch), px, y * W * 4, W * 4);
            ctx.Unmap(Staging, 0);
            return px;
        }

        /// <summary>Draws with Direct2D and returns the pixels.</summary>
        public byte[] Paint(Action<DrawContext> draw, byte[]? on = null)
        {
            var ctx = Renderer.Context;
            if (on is null) ctx.ClearRenderTargetView(Rtv, new Color4(0, 0, 0, 0));
            else unsafe { fixed (byte* p = on) ctx.UpdateSubresource(Target, 0, null, (nint)p, W * 4, 0); }
            using (var surface = Target.QueryInterface<IDXGISurface>())
            using (var bmp = D2D.CreateBitmapFromDxgiSurface(surface, new BitmapProperties1(new D2DPixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied), 96, 96, BitmapOptions.Target | BitmapOptions.CannotDraw)))
            {
                D2D.Target = bmp;
                D2D.BeginDraw();
                draw(Pen);
                D2D.EndDraw();
                D2D.Target = null;
            }
            return Read();
        }

        public void Dispose() { Pen.Dispose(); D2D.Dispose(); DeskPicture.Dispose(); Rtv.Dispose(); Staging.Dispose(); Target.Dispose(); Renderer.Dispose(); }
    }

    /// <summary>Every frame of an effect, 24 a second, for the clips on the website.</summary>
    private static void Clip(Stage s, Effect fx, string folder)
    {
        const int Cw = 800, Ch = 500;
        Directory.CreateDirectory(folder);
        for (int i = 0; i / 24f < fx.Length + 0.25f; i++)
        {
            while (i > 0 && fx.Time < MathF.Min(i / 24f, fx.Length - 0.01f) - 1 / 120f) { fx.Time += 1 / 60f; Frame(s, fx); }
            if (i == 0) Frame(s, fx);
            var px = i / 24f > fx.Length ? s.Desk : Over(s.Desk, s.Read());
            var small = new byte[Cw * Ch * 4];
            for (int y = 0; y < Ch; y++)
                for (int x = 0; x < Cw; x++)
                {
                    // Each pixel is the average of the 1.6 x 1.6 it stands for.
                    float x0 = x * 1.6f, y0 = y * 1.6f, sum = 0, a = 0, b = 0, c = 0;
                    for (int yy = (int)y0; yy < MathF.Min(H, y0 + 1.6f); yy++)
                        for (int xx = (int)x0; xx < MathF.Min(W, x0 + 1.6f); xx++)
                        {
                            float w = (MathF.Min(xx + 1, x0 + 1.6f) - MathF.Max(xx, x0)) * (MathF.Min(yy + 1, y0 + 1.6f) - MathF.Max(yy, y0));
                            int o = (yy * W + xx) * 4;
                            a += px[o] * w; b += px[o + 1] * w; c += px[o + 2] * w; sum += w;
                        }
                    int d = (y * Cw + x) * 4;
                    small[d] = (byte)(a / sum); small[d + 1] = (byte)(b / sum); small[d + 2] = (byte)(c / sum); small[d + 3] = 255;
                }
            Png.Write(Path.Combine(folder, $"{i:000}.png"), Cw, Ch, small);
        }
    }

    public static int Run(string folder, string? only, bool film = false)
    {
        Directory.CreateDirectory(folder);
        using var log = new StreamWriter(Path.Combine(folder, "effects.txt")) { AutoFlush = true };
        try
        {
            using var stage = Make();
            foreach (var (name, make) in Demos.All)
            {
                if (only is not null && !name.Contains(only, StringComparison.OrdinalIgnoreCase)) continue;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    using var fx = make(new Demos.Set(stage.Renderer, (d) => stage.Paint(d), stage.DeskPicture));
                    if (film) Clip(stage, fx, Path.Combine(folder, name));
                    else Film(stage, fx, Path.Combine(folder, name));
                    log.WriteLine($"{name}: {fx.Length:0.00} s, drawn in {clock.ElapsedMilliseconds} ms");
                }
                catch (Exception ex) { log.WriteLine($"{name}: FAILED {ex}"); }
            }
            return 0;
        }
        catch (Exception ex) { log.WriteLine($"FAILED {ex}"); return 1; }
    }

    private static void Film(Stage s, Effect fx, string path)
    {
        const int Cols = 4, Rows = 3, Cw = W / 2, Ch = H / 2;
        var sheet = new byte[Cols * Cw * Rows * Ch * 4];
        float len = MathF.Min(fx.Length, 5);
        for (int i = 0; i < Cols * Rows; i++)
        {
            float to = len * (i + 0.15f) / (Cols * Rows);
            // In small steps, as when it runs: some effects keep track of time.
            while (fx.Time < to - 1 / 60f) { fx.Time += 1 / 60f; if (i > 0) Frame(s, fx); }
            Frame(s, fx);
            var px = Over(s.Desk, s.Read());
            if (i is 2 or 5) Png.Write($"{path}-{i}.png", W, H, px);
            for (int y = 0; y < Ch; y++)
                for (int x = 0; x < Cw; x++)
                {
                    int o = (((i / Cols) * Ch + y) * Cols * Cw + (i % Cols) * Cw + x) * 4;
                    for (int c = 0; c < 4; c++)
                        sheet[o + c] = (byte)((px[(y * 2 * W + x * 2) * 4 + c] + px[(y * 2 * W + x * 2 + 1) * 4 + c] + px[((y * 2 + 1) * W + x * 2) * 4 + c] + px[((y * 2 + 1) * W + x * 2 + 1) * 4 + c]) / 4);
                }
        }
        Png.Write(path + ".png", Cols * Cw, Rows * Ch, sheet);
    }

    private static void Frame(Stage s, Effect fx)
    {
        s.Renderer.Begin(s.Rtv);
        fx.Draw(s.Renderer);
        s.Renderer.End();
    }

    /// <summary>The overlay on the desktop, as RGBA.</summary>
    private static byte[] Over(byte[] desk, byte[] fx)
    {
        var o = new byte[desk.Length];
        for (int i = 0; i < o.Length; i += 4)
        {
            int inv = 255 - fx[i + 3];
            for (int c = 0; c < 3; c++) o[i + 2 - c] = (byte)Math.Min(255, fx[i + c] + desk[i + c] * inv / 255);
            o[i + 3] = 255;
        }
        return o;
    }

    private static Stage Make()
    {
        D3D11.D3D11CreateDevice(null, DriverType.Warp, DeviceCreationFlags.BgraSupport, [Vortice.Direct3D.FeatureLevel.Level_11_0, Vortice.Direct3D.FeatureLevel.Level_10_0],
            out ID3D11Device device, out ID3D11DeviceContext context).CheckError();
        var r = new EffectRenderer(device, context) { Width = W, Height = H, Scale = 1 };
        var target = device.CreateTexture2D(new Texture2DDescription
        {
            Width = W, Height = H, MipLevels = 1, ArraySize = 1, Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default, BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
        });
        var staging = device.CreateTexture2D(new Texture2DDescription
        {
            Width = W, Height = H, MipLevels = 1, ArraySize = 1, Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging, CPUAccessFlags = CpuAccessFlags.Read,
        });
        using var dxgi = device.QueryInterface<IDXGIDevice>();
        using var factory = D2D1.D2D1CreateFactory<ID2D1Factory1>(Vortice.Direct2D1.FactoryType.SingleThreaded);
        using var d2dDevice = factory.CreateDevice(dxgi);
        var d2d = d2dDevice.CreateDeviceContext(DeviceContextOptions.None);
        d2d.TextAntialiasMode = Vortice.Direct2D1.TextAntialiasMode.Grayscale;
        var dwrite = DWrite.DWriteCreateFactory<IDWriteFactory>(Vortice.DirectWrite.FactoryType.Shared);
        var stage = new Stage
        {
            Renderer = r, Target = target, Staging = staging, Rtv = device.CreateRenderTargetView(target), Desk = [], DeskPicture = null!,
            D2D = d2d, Pen = new DrawContext(d2d, dwrite),
        };
        stage.Desk = stage.Paint(Demos.Desktop, Wallpaper());
        stage.DeskPicture = r.Upload(stage.Desk, W, H);
        r.Behind = stage.DeskPicture.Srv;
        return stage;
    }

    private static byte[] Wallpaper()
    {
        var px = new byte[W * H * 4];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                float u = x / (float)W, v = y / (float)H;
                float wave = MathF.Exp(-MathF.Pow((v - 0.55f - 0.16f * MathF.Sin(u * 5 + 0.6f)) * 7, 2)), glow = MathF.Exp(-MathF.Pow((v - 0.58f - 0.16f * MathF.Sin(u * 5 + 0.6f)) * 60, 2));
                int o = (y * W + x) * 4;
                px[o + 2] = (byte)Math.Clamp(18 + 40 * u + 190 * wave * (0.3f + 0.7f * u) + 160 * glow, 0, 255);
                px[o + 1] = (byte)Math.Clamp(14 + 20 * v + 50 * wave + 150 * glow, 0, 255);
                px[o] = (byte)Math.Clamp(58 + 60 * (1 - v) + 150 * wave * (1 - 0.5f * u) + 120 * glow, 0, 255);
                px[o + 3] = 255;
            }
        return px;
    }
}

/// <summary>Every effect, set up on the made-up desktop.</summary>
internal static class Demos
{
    public sealed record Set(EffectRenderer R, Func<Action<DrawContext>, byte[]> Paint, EffectPicture Desk)
    {
        public EffectPicture Window(RectF at) => Cut(d => DrawWindow(d, at), at);
        /// <summary>Paints something and cuts it out as a picture.</summary>
        public EffectPicture Cut(Action<DrawContext> draw, RectF at)
        {
            var all = Paint(draw);
            int w = (int)at.W, h = (int)at.H;
            var px = new byte[w * h * 4];
            for (int y = 0; y < h; y++) Buffer.BlockCopy(all, (((int)at.Y + y) * EffectSheet.W + (int)at.X) * 4, px, y * w * 4, w * 4);
            return R.Upload(px, w, h, new Native.RECT((int)at.X, (int)at.Y, (int)at.Right, (int)at.Bottom));
        }
    }

    public static readonly RectF Win = new(330, 130, 620, 430);

    public static readonly (string Name, Func<Set, Effect> Make)[] All =
    [
        ("shatter", s => new Shatter(Flight(new Vector2(596, 16)), s.Window(Win))),
        ("rebuild", s => new Rebuild(Flight(new Vector2(596, 16)), s.Window(Win))),
        ("shatter-middle", s => new Shatter(Flight(new Vector2(300, 240)), s.Window(Win))),
        ("hole", s => new BlackHole(new Vector2(820, 640), [(s.Cut(d => DrawPage(d, new RectF(640, 380, 120, 150)), new RectF(640, 380, 120, 150)), new RectF(600, 400, 120, 150))])),
        ("shutdown", _ => new Drain()),
        ("lockdown", _ => new Lockdown()),
        ("crush", s => new Crush(s.Window(Win), Win)),
        ("stone", s => new Petrify(s.Window(Win), Win, new Vector2(640, 345)) { Ground = EffectSheet.H, Floor = EffectSheet.Dock, DemoEnd = 1.9f }),
        ("dust", s => new Dust(s.Cut(d => DrawIcon(d, Icon(2)), Icon(2)), Icon(2))),
        ("stamp", s => new Stamp(s.Cut(d => DrawIcon(d, Icon(3)), Icon(3)), Icon(3))),
        ("shredder", s => new Shredder(s.Cut(d => DrawPage(d, new RectF(560, 300, 150, 190)), new RectF(560, 300, 150, 190)), new RectF(565, 300, 150, 190), EffectSheet.H)),
        ("compactor", _ => new Compactor(new Vector2(640, 470), EffectSheet.Dock, EffectSheet.W)),
    ];

    private static ShatterFlight Flight(Vector2 hit) =>
        ShatterFlight.Make(new Vector2(Win.X, Win.Y), new Vector2(Win.W, Win.H), hit, EffectSheet.Dock, EffectSheet.H, 1, 7);

    public static void Desktop(DrawContext d)
    {
        var g = EffectSheet.Dock;
        d.FillRound(g, 16, new Color4(0.1f, 0.08f, 0.16f, 0.55f));
        d.StrokeRound(g, 16, new Color4(1, 1, 1, 0.35f), 1);
        Color4[] c = [new(0.36f, 0.6f, 1, 1), new(1, 0.4f, 0.65f, 1), new(1, 0.75f, 0.25f, 1), new(0.5f, 0.42f, 1, 1), new(0.2f, 0.8f, 0.55f, 1)];
        for (int i = 0; i < c.Length; i++) d.FillRound(Icon(i), 10, c[i]);
    }

    public static RectF Icon(int i) => new(EffectSheet.Dock.X + 14 + i * 50, EffectSheet.Dock.Y + 9, 40, 40);

    private static void DrawIcon(DrawContext d, RectF r)
    {
        d.FillRoundGradient(r, 10, (0, new Color4(1, 0.80f, 0.32f, 1)), (1, new Color4(0.95f, 0.52f, 0.15f, 1)));
        d.FillCircle(new Vector2(r.CenterX, r.CenterY), 10, new Color4(1, 1, 1, 1));
        d.FillCircle(new Vector2(r.CenterX, r.CenterY), 4.5f, new Color4(0.95f, 0.45f, 0.2f, 1));
    }

    private static void DrawPage(DrawContext d, RectF r)
    {
        d.FillRect(r, new Color4(0.98f, 0.98f, 0.97f, 1));
        d.FillRoundGradient(new RectF(r.X + 12, r.Y + 12, r.W - 24, r.H * 0.42f), 4, (0, new Color4(0.45f, 0.70f, 0.95f, 1)), (1, new Color4(0.98f, 0.62f, 0.40f, 1)));
        d.FillCircle(new Vector2(r.X + r.W * 0.7f, r.Y + r.H * 0.26f), r.W * 0.09f, new Color4(1, 0.95f, 0.75f, 1));
        for (int i = 0; i < 7; i++) d.FillRect(new RectF(r.X + 12, r.Y + r.H * 0.56f + i * r.H * 0.058f, (r.W - 24) * (i % 3 == 2 ? 0.6f : 1), 3), new Color4(0.35f, 0.38f, 0.45f, 0.8f));
    }

    private static void DrawWindow(DrawContext d, RectF r)
    {
        d.FillRect(r, new Color4(0.96f, 0.97f, 0.98f, 1));
        d.FillRect(r with { H = 34 }, new Color4(0.13f, 0.45f, 0.28f, 1));
        d.Text("Budget 2026.xlsx", new RectF(r.X + 14, r.Y, 300, 34), 13, new Color4(1, 1, 1, 1));
        d.FillRect(new RectF(r.Right - 46, r.Y, 46, 34), new Color4(0.85f, 0.2f, 0.18f, 1));
        d.Text("✕", new RectF(r.Right - 46, r.Y, 46, 34), 13, new Color4(1, 1, 1, 1), HAlign.Center);
        for (int y = 0; y < 15; y++)
            for (int x = 0; x < 7; x++)
            {
                var c = new RectF(r.X + 10 + x * 86, r.Y + 44 + y * 25, 86, 25);
                if (c.Bottom > r.Bottom - 4) continue;
                if (y == 0) d.FillRect(c, new Color4(0.85f, 0.92f, 0.87f, 1));
                if (x == 3 && y > 2 && y < 9) d.FillRect(c, new Color4(1, 0.86f, 0.55f, 1));
                d.StrokeRound(c, 0, new Color4(0, 0, 0, 0.14f), 1);
                d.Text(y == 0 ? "ABCDEFG"[x].ToString() : $"{(x * 37 + y * 113) % 900 + 12},{(x * 7 + y * 3) % 90 + 10}", c.Inflate(-6, 0), 12, new Color4(0.1f, 0.12f, 0.15f, 1), y == 0 ? HAlign.Center : HAlign.Right);
            }
    }
}
