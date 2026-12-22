using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Glar;

/// <summary>A picture an effect works on, on the graphics card: a window, a file, an icon.</summary>
internal sealed class EffectPicture : IDisposable
{
    public required ID3D11Texture2D Texture;
    public required ID3D11ShaderResourceView Srv;
    public int Width, Height;
    /// <summary>Where it was on the screen (px).</summary>
    public Native.RECT Rect;
    public void Dispose() { Srv.Dispose(); Texture.Dispose(); }
}

[StructLayout(LayoutKind.Sequential)]
internal struct EffectVertex
{
    public Vector4 Pos;
    public Vector2 Uv;
    public Vector4 A, N, E;
}

[StructLayout(LayoutKind.Sequential)]
internal struct EffectConstants
{
    public Vector2 Screen;
    public float Scale, Time;
    public Vector4 P0, P1, P2, P3;
}

/// <summary>
/// Draws effects. It knows nothing about windows or the dock: given a device and somewhere
/// to draw, it draws. That way the same code runs on the overlay and, picture by picture,
/// in <see cref="EffectSheet"/>.
/// </summary>
internal sealed class EffectRenderer : IDisposable
{
    public readonly ID3D11Device Device;
    public readonly ID3D11DeviceContext Context;
    private readonly ID3D11VertexShader _vs;
    private readonly ID3D11InputLayout _layout;
    private readonly ID3D11BlendState _blend;
    private readonly ID3D11RasterizerState _raster;
    private readonly ID3D11SamplerState _sampler;
    private readonly ID3D11Buffer _constants;
    private readonly Dictionary<string, ID3D11PixelShader> _ps = new();
    private ID3D11Buffer? _vb;
    private int _vbSize;

    /// <summary>The desktop behind the effect, with mips.</summary>
    public ID3D11ShaderResourceView? Behind;
    public int Width, Height;
    public float Scale = 1;
    /// <summary>Top left of the drawing area on the screen, px.</summary>
    public Vector2 Origin;

    public EffectRenderer(ID3D11Device device, ID3D11DeviceContext context)
    {
        Device = device;
        Context = context;
        var vs = Code("VSMesh");
        _vs = device.CreateVertexShader(vs.Span);
        _layout = device.CreateInputLayout(new[]
        {
            new InputElementDescription("POSITION", 0, Format.R32G32B32A32_Float, 0, 0),
            new InputElementDescription("TEXCOORD", 0, Format.R32G32_Float, 16, 0),
            new InputElementDescription("TEXCOORD", 1, Format.R32G32B32A32_Float, 24, 0),
            new InputElementDescription("TEXCOORD", 2, Format.R32G32B32A32_Float, 40, 0),
            new InputElementDescription("TEXCOORD", 3, Format.R32G32B32A32_Float, 56, 0),
        }, vs.Span);
        _blend = device.CreateBlendState(new BlendDescription(Blend.One, Blend.InverseSourceAlpha, Blend.One, Blend.InverseSourceAlpha));
        _raster = device.CreateRasterizerState(new RasterizerDescription(CullMode.None, FillMode.Solid));
        _sampler = device.CreateSamplerState(new SamplerDescription
        {
            Filter = Filter.MinMagMipLinear,
            AddressU = TextureAddressMode.Clamp, AddressV = TextureAddressMode.Clamp, AddressW = TextureAddressMode.Clamp,
            MaxAnisotropy = 1, ComparisonFunc = ComparisonFunction.Never, MaxLOD = float.MaxValue,
        });
        _constants = device.CreateBuffer(new BufferDescription((uint)Marshal.SizeOf<EffectConstants>(), BindFlags.ConstantBuffer, ResourceUsage.Default));
    }

    /// <summary>Compiles shaders ahead of time, so the first effect doesn't stutter.</summary>
    public void Warm(params string[] shaders) { foreach (var s in shaders) Shader(s); }

    private ID3D11PixelShader Shader(string name)
    {
        if (_ps.TryGetValue(name, out var ps)) return ps;
        return _ps[name] = Device.CreatePixelShader(Code(name).Span);
    }

    // Compiling takes a while for the larger shaders, so it happens once, ahead of time and in
    // the background; what is needed sooner is waited for.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<ReadOnlyMemory<byte>>> _code = new();
    private static readonly Lazy<string> Source = new(() =>
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Effects.hlsl") ?? throw new InvalidOperationException("Effects.hlsl is missing from the build.");
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    });

    private static ReadOnlyMemory<byte> Code(string name) => _code.GetOrAdd(name, n => new Lazy<ReadOnlyMemory<byte>>(() =>
        Compiler.Compile(Source.Value, n, "Effects.hlsl", n.StartsWith("VS", StringComparison.Ordinal) ? "vs_4_0" : "ps_4_0", ShaderFlags.OptimizationLevel3))).Value;

    /// <summary>Compiles every shader on a quiet background thread.</summary>
    public static void CompileAhead()
    {
        var t = new Thread(() =>
        {
            try
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                Code("VSMesh");
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(Source.Value, @"float4 (PS\w+)\(")) Code(m.Groups[1].Value);
                Log.Write($"Effects ready ({clock.ElapsedMilliseconds} ms)");
            }
            catch (Exception ex)
            {
                Log.Write($"Effect shaders: {ex.Message}");
            }
        })
        { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Effect shaders" };
        t.Start();
    }

    /// <summary>Starts a frame on a cleared target.</summary>
    public void Begin(ID3D11RenderTargetView target)
    {
        Context.ClearRenderTargetView(target, new Color4(0, 0, 0, 0));
        Context.OMSetRenderTargets(target);
        Context.OMSetBlendState(_blend);
        Context.RSSetState(_raster);
        Context.RSSetViewport(new Viewport(0, 0, Width, Height));
        Context.IASetInputLayout(_layout);
        Context.VSSetShader(_vs);
        Context.PSSetSampler(0, _sampler);
        Context.PSSetConstantBuffer(0, _constants);
        Context.PSSetShaderResource(1, Behind!);
    }

    public void End()
    {
        Context.PSSetShaderResource(0, null!);
        Context.PSSetShaderResource(1, null!);
        Context.OMSetRenderTargets((ID3D11RenderTargetView)null!);
        // The panels and the genie draw with the plain defaults.
        Context.OMSetBlendState(null);
        Context.RSSetState(null);
        Context.IASetInputLayout(null);
    }

    /// <summary>Draws triangles with one of the shaders in Effects.hlsl.</summary>
    public unsafe void Draw(string shader, ReadOnlySpan<EffectVertex> v, EffectPicture? picture, float time,
        Vector4 p0 = default, Vector4 p1 = default, Vector4 p2 = default, Vector4 p3 = default)
    {
        if (v.Length == 0) return;
        if (_vb is null || _vbSize < v.Length)
        {
            _vb?.Dispose();
            _vbSize = Math.Max(4096, v.Length * 3 / 2);
            _vb = Device.CreateBuffer(new BufferDescription((uint)(_vbSize * sizeof(EffectVertex)), BindFlags.VertexBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write));
        }
        var map = Context.Map(_vb, 0, MapMode.WriteDiscard);
        v.CopyTo(new Span<EffectVertex>((void*)map.DataPointer, v.Length));
        Context.Unmap(_vb, 0);
        var c = new EffectConstants { Screen = new Vector2(Width, Height), Scale = Scale, Time = time, P0 = p0, P1 = p1, P2 = p2, P3 = p3 };
        Context.UpdateSubresource(in c, _constants);
        Context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        Context.IASetVertexBuffer(0, _vb, (uint)sizeof(EffectVertex));
        Context.PSSetShader(Shader(shader));
        Context.PSSetShaderResource(0, picture?.Srv!);
        Context.Draw((uint)v.Length, 0);
    }

    /// <summary>A rectangle on the overlay (px): for shaders that work everything out per pixel.</summary>
    public void Quad(string shader, float left, float top, float right, float bottom, EffectPicture? picture, float time,
        Vector4 p0 = default, Vector4 p1 = default, Vector4 p2 = default, Vector4 p3 = default, float opacity = 1, float shade = 1, float heat = 0)
    {
        EffectVertex V(float x, float y, float u, float w) => new()
        {
            Pos = Clip(x, y), Uv = new Vector2(u, w), A = new Vector4(999, opacity, 0, 0), N = new Vector4(0, 0, 1, shade), E = new Vector4(0, 0, 0, heat),
        };
        var a = V(left, top, 0, 0); var b = V(right, top, 1, 0); var c = V(right, bottom, 1, 1); var d = V(left, bottom, 0, 1);
        Draw(shader, [a, b, c, a, c, d], picture, time, p0, p1, p2, p3);
    }

    /// <summary>Overlay pixels to clip space; w above 1 is further away (for perspective).</summary>
    public Vector4 Clip(float x, float y, float w = 1) => new((x / Width * 2 - 1) * w, (1 - y / Height * 2) * w, 0.5f * w, w);

    public EffectPicture Upload(byte[] bgra, int width, int height, Native.RECT rect = default)
    {
        var tex = Device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)width, Height = (uint)height, MipLevels = 0, ArraySize = 1, Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget, MiscFlags = ResourceOptionFlags.GenerateMips,
        });
        unsafe { fixed (byte* p = bgra) Context.UpdateSubresource(tex, 0, null, (nint)p, (uint)(width * 4), 0); }
        var srv = Device.CreateShaderResourceView(tex);
        Context.GenerateMips(srv);
        return new EffectPicture { Texture = tex, Srv = srv, Width = width, Height = height, Rect = rect };
    }

    public void Dispose()
    {
        foreach (var p in _ps.Values) p.Dispose();
        _vb?.Dispose(); _constants.Dispose(); _sampler.Dispose(); _raster.Dispose(); _blend.Dispose(); _layout.Dispose(); _vs.Dispose();
    }
}

/// <summary>One thing that happens on the overlay.</summary>
internal abstract class Effect : IDisposable
{
    public float Time;
    /// <summary>Called on the UI thread when it is over (or cut short).</summary>
    public Action? Done;
    /// <summary>How long it runs, in seconds.</summary>
    public abstract float Length { get; }
    /// <summary>The shaders it uses, compiled ahead of time.</summary>
    public virtual string[] Shaders => [];
    /// <summary>Draws the moment <see cref="Time"/>. Positions are screen px minus the renderer's origin.</summary>
    public abstract void Draw(EffectRenderer r);
    public virtual void Dispose() { }

    protected static float Ease(float t) { t = Math.Clamp(t, 0, 1); return t * t * (3 - 2 * t); }
    protected static float Out(float t) => 1 - MathF.Pow(1 - Math.Clamp(t, 0, 1), 3);
    protected static float In(float t) { t = Math.Clamp(t, 0, 1); return t * t * t; }
    protected static float Step(float a, float b, float t) => Ease((t - a) / (b - a));
}
