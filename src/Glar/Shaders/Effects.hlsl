// Effects.hlsl - everything that happens to windows and files: shards, stone, metal, warps.
// Vertices arrive in clip space, already placed in perspective by the effect.
cbuffer EffectParams : register(b0)
{
    float2 Screen;   // size of the overlay, px
    float  Scale;    // px per DIP
    float  Time;     // seconds since the effect began
    float4 P0;       // free for each effect
    float4 P1;
    float4 P2;
    float4 P3;
};
Texture2D Picture : register(t0);   // the window, file or icon it happens to
Texture2D Behind  : register(t1);   // the desktop, with mips
SamplerState Lin  : register(s0);

struct VIn
{
    float4 pos    : POSITION;   // clip space
    float2 uv     : TEXCOORD0;  // into Picture
    float4 a      : TEXCOORD1;  // x: distance to the nearest edge (px), y: opacity, z: how glassy, w: how loose (0 = still whole)
    float4 n      : TEXCOORD2;  // xyz: the way it faces, w: shade
    float4 e      : TEXCOORD3;  // xy: outward direction of the nearest edge, z: stone, w: heat
};
struct V2P
{
    float4 pos : SV_Position;
    float2 uv  : TEXCOORD0;
    float4 a   : TEXCOORD1;
    float4 n   : TEXCOORD2;
    float4 e   : TEXCOORD3;
};

V2P VSMesh(VIn i)
{
    V2P o;
    o.pos = i.pos; o.uv = i.uv; o.a = i.a; o.n = i.n; o.e = i.e;
    return o;
}

float Hash(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
float Noise(float2 p)
{
    float2 i = floor(p), f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(Hash(i), Hash(i + float2(1, 0)), f.x), lerp(Hash(i + float2(0, 1)), Hash(i + float2(1, 1)), f.x), f.y);
}
float Fbm(float2 p)
{
    float v = 0.0, a = 0.5;
    for (int k = 0; k < 5; k++) { v += a * Noise(p); p = p * 2.03 + 17.1; a *= 0.5; }
    return v;
}
// The colours of hot metal: dark red, orange, yellow, white.
float3 Heat(float t)
{
    t = saturate(t);
    return float3(saturate(t * 2.2), saturate(t * 1.9 - 0.45), saturate(t * 2.4 - 1.5));
}
float3 Desk(float2 px, float lod) { return Behind.SampleLevel(Lin, px / Screen, lod).rgb; }

// A piece of a window: its picture on a pane of glass, or turned to stone.
float4 PSShard(V2P i) : SV_Target
{
    float loose = saturate(i.a.w);
    float edge = max(i.a.x, 0.0);
    float width = 5.0 * Scale;
    float bevel = saturate(1.0 - edge / width) * loose;
    float3 n = normalize(i.n.xyz);
    float3 nb = normalize(n + float3(i.e.xy * bevel * 1.5, 0.0));

    // What shows through, bent by the way the pane faces, a little more for blue than for red.
    float2 bend = -nb.xy * 46.0 * Scale;
    float lod = 0.6 + 1.2 * bevel;
    float3 through = float3(Desk(i.pos.xy + bend * 0.92, lod).r, Desk(i.pos.xy + bend, lod).g, Desk(i.pos.xy + bend * 1.09, lod).b);
    through = through * float3(0.93, 0.985, 0.975) + float3(0.012, 0.022, 0.024);

    float3 face = Picture.Sample(Lin, i.uv).rgb;
    float stone = i.e.z;
    if (stone > 0.001)
    {
        float2 q = i.uv * Screen / (Scale * 26.0);
        float g = dot(face, float3(0.3, 0.59, 0.11));
        float rough = Fbm(q * 2.0), grain = Hash(floor(i.uv * Screen / Scale));
        float vein = smoothstep(0.035, 0.0, abs(Fbm(q * 0.55 + 4.0) - 0.5));
        float3 rock = (0.30 + 0.34 * g) * (0.72 + 0.5 * rough + 0.06 * grain) * float3(1.0, 0.985, 0.955);
        rock *= 1.0 - 0.45 * vein;
        face = lerp(face, rock, stone);
    }
    float glassy = saturate(lerp(i.a.z, 0.94, bevel * 0.9)) * (1.0 - stone);
    float3 col = lerp(face, through, glassy);

    // Light from the upper left: a moving glint on each pane, a bright line along its edges.
    float3 light = normalize(float3(-0.45, -0.70, 0.62));
    float3 half_ = normalize(light + float3(0.0, 0.0, 1.0));
    float shine = (1.0 - 0.8 * stone) * loose;
    col += shine * (pow(saturate(dot(nb, half_)), 70.0) * 0.85 * saturate(length(n.xy) * 6.0) + pow(1.0 - saturate(nb.z), 2.0) * 0.35);
    float lit = saturate(dot(normalize(i.e.xy + 0.0001), light.xy) * 0.5 + 0.5);
    col += loose * pow(saturate(1.0 - edge / (1.6 * Scale)), 1.5) * lerp(0.10, 0.75, lit) * float3(0.86, 1.0, 0.97) * (1.0 - 0.7 * stone);
    col *= lerp(1.0, 0.62 + 0.48 * saturate(dot(n, light) + 0.35), loose);
    col *= i.n.w;
    col += Heat(i.e.w) * i.e.w * 1.4;

    float aa = lerp(1.0, saturate(edge / max(fwidth(i.a.x), 0.0001)), saturate(loose * 6.0));
    float a = saturate(i.a.y) * aa;
    return float4(saturate(col) * a, a);
}

// The shadow a piece drops on what is behind it.
float4 PSShadow(V2P i) : SV_Target
{
    float a = saturate(i.a.y) * smoothstep(0.0, 9.0 * Scale, i.a.x) * 0.34 * saturate(i.a.w);
    return float4(0.0, 0.0, 0.0, a);
}

// A sprite: the picture as it is (premultiplied), shaded and heated.
float4 PSSprite(V2P i) : SV_Target
{
    float4 c = Picture.Sample(Lin, i.uv);
    c.rgb = c.rgb * i.n.w + Heat(i.e.w) * i.e.w * c.a * 1.3;
    return saturate(c) * saturate(i.a.y);
}
