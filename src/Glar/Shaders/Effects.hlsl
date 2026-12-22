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
        float3 rock = (0.17 + 0.47 * g) * (0.84 + 0.28 * rough + 0.05 * grain) * float3(1.0, 0.985, 0.955);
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
    col *= lerp(1.0, 0.84 + 0.28 * saturate(dot(n, light) + 0.35), loose);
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

// A soft point of light: sparks, embers, flashes. It adds light and covers nothing.
float4 PSGlow(V2P i) : SV_Target
{
    float2 d = i.uv * 2.0 - 1.0;
    float r = dot(d, d);
    float g = saturate(1.0 - r);
    float3 c = Heat(i.e.w) * (g * g + 0.8 * pow(g, 12.0)) * i.a.y * i.n.w;
    return float4(saturate(c), 0.0);
}

// A soft puff of dust or smoke. n.w: how light it is.
float4 PSPuff(V2P i) : SV_Target
{
    float2 d = i.uv * 2.0 - 1.0;
    float n = Fbm(i.uv * 3.0 + i.e.xy * 7.0);
    float a = saturate(1.0 - dot(d, d)) * smoothstep(0.15, 0.85, n + 0.35 * saturate(1.0 - dot(d, d))) * i.a.y;
    return float4(float3(0.78, 0.74, 0.70) * i.n.w * (0.7 + 0.5 * n) * a, a);
}

// Brushed steel, bevelled at its edges. P0.xy: size of the piece (px). uv covers the piece.
// P0.z: hazard stripes along the edge at uv.y = 1 (or uv.x = 1 when P0.w is 1).
float4 PSMetal(V2P i) : SV_Target
{
    float2 px = i.uv * P0.xy;
    float edge = min(min(px.x, P0.x - px.x), min(px.y, P0.y - px.y));
    float w = 7.0 * Scale;
    float2 o = float2(px.x < P0.x - px.x ? -1.0 : 1.0, px.y < P0.y - px.y ? -1.0 : 1.0);
    float2 side = min(px.x, P0.x - px.x) < min(px.y, P0.y - px.y) ? float2(o.x, 0.0) : float2(0.0, o.y);
    float bevel = saturate(1.0 - edge / w);
    float brush = 0.5 * Noise(float2(px.x * 0.02, px.y * 1.3) / Scale) + 0.5 * Noise(float2(px.x * 0.05, px.y * 2.9) / Scale + 9.0);
    float worn = Fbm(px / (Scale * 60.0));
    float3 col = lerp(float3(0.21, 0.22, 0.25), float3(0.50, 0.52, 0.56), brush * 0.55 + 0.35 * worn);
    col *= 0.85 + 0.35 * sin(i.uv.x * 3.0 + 0.6);                       // the room it reflects
    col += bevel * 0.30 * dot(side, float2(-0.45, -0.89));
    float along = P0.w > 0.5 ? P0.x - px.x : P0.y - px.y;
    if (P0.z > 0.5 && along > w && along < w + 15.0 * Scale)
    {
        float s = frac((px.x + px.y) / (22.0 * Scale));
        float3 paint = s < 0.5 ? float3(0.93, 0.68, 0.08) : float3(0.07, 0.07, 0.08);
        col = lerp(col, paint * (0.65 + 0.5 * brush), saturate(0.95 - 0.9 * smoothstep(0.55, 0.75, worn)));
    }
    // Bolts near the corners.
    float2 b = min(px, P0.xy - px) - 17.0 * Scale;
    float br = length(b) / (5.0 * Scale);
    if (br < 1.0 && min(P0.x, P0.y) > 50.0 * Scale) col = lerp(col, 0.42 + 0.30 * dot(-b / (5.0 * Scale) * o, float2(-0.5, -0.86)), smoothstep(1.0, 0.85, br));
    col *= i.n.w;
    col += Heat(i.e.w * (0.55 + 0.6 * worn)) * i.e.w;
    float a = i.a.y;
    return float4(saturate(col) * a, a);
}

// The pressed cube: scraps of paper and packaging squeezed flat. One face; P0.x seeds it.
float4 PSScrap(V2P i) : SV_Target
{
    float2 q = i.uv * 3.4 + P0.x * 3.7;
    float2 cell = floor(q + 0.7 * float2(Noise(q * 1.7), Noise(q * 1.7 + 5.0)));
    float h = Hash(cell);
    float3 paper = h < 0.55 ? float3(0.90, 0.89, 0.85) : h < 0.70 ? float3(0.30, 0.55, 0.95) : h < 0.82 ? float3(0.95, 0.55, 0.25) : h < 0.92 ? float3(0.35, 0.72, 0.48) : float3(0.85, 0.30, 0.42);
    float print_ = smoothstep(0.35, 0.65, abs(frac(q.y * 3.0) - 0.5) * 2.0) * step(0.55, Hash(cell + 3.0));
    float fold = Fbm(q * 2.6);
    float2 g = float2(Noise(q * 2.6 + float2(0.12, 0.0)) - Noise(q * 2.6), Noise(q * 2.6 + float2(0.0, 0.12)) - Noise(q * 2.6)) * 2.6;
    float3 col = paper * (0.72 + 0.28 * (1.0 - print_ * 0.5)) * (0.62 + 0.55 * fold + dot(g, float2(0.45, 0.8)));
    float2 e = min(i.uv, 1.0 - i.uv);
    col *= 0.62 + 0.38 * smoothstep(0.0, 0.10, min(e.x, e.y));
    col *= i.n.w;
    return float4(saturate(col) * i.a.y, i.a.y);
}

// The window turning to stone. P0: window rect (px), P1.x: how far (0..1), P1.yz: where it starts (px).
float4 PSStone(V2P i) : SV_Target
{
    float2 p = i.pos.xy;
    float2 size = P0.zw - P0.xy;
    float far = length(size);
    float front = P1.x * 1.25 - length(p - P1.yz) / far - 0.22 * (Fbm(p / (Scale * 38.0)) - 0.5);
    float s = smoothstep(0.0, 0.05, front);
    float3 face = Picture.Sample(Lin, i.uv).rgb;
    float g = dot(face, float3(0.3, 0.59, 0.11));
    float2 q = p / (Scale * 26.0);
    float rough = Fbm(q * 2.0);
    float2 slope = float2(Fbm(q * 2.0 + float2(0.06, 0.0)) - rough, Fbm(q * 2.0 + float2(0.0, 0.06)) - rough) * 3.0;
    // The picture itself becomes relief: letters and lines are cut into the rock.
    float2 px = 1.3 * Scale / size;
    float gx = dot(Picture.Sample(Lin, i.uv + float2(px.x, 0.0)).rgb - Picture.Sample(Lin, i.uv - float2(px.x, 0.0)).rgb, 0.333);
    float gy = dot(Picture.Sample(Lin, i.uv + float2(0.0, px.y)).rgb - Picture.Sample(Lin, i.uv - float2(0.0, px.y)).rgb, 0.333);
    slope += float2(gx, gy) * 0.55;
    float vein = Fbm(q * 0.55 + 4.0) - 0.5;
    float crack = smoothstep(0.028, 0.0, abs(vein)) * smoothstep(0.25, 0.6, front);
    float3 rock = (0.17 + 0.47 * g) * (0.84 + 0.28 * rough + dot(slope, float2(0.5, 0.85))) * float3(1.0, 0.985, 0.955);
    rock *= 1.0 - 0.72 * crack;
    rock += smoothstep(0.045, 0.028, abs(vein - 0.016)) * smoothstep(0.25, 0.6, front) * 0.05;
    float2 e = min(p - P0.xy, P0.zw - p);
    rock *= 0.72 + 0.28 * smoothstep(0.0, 14.0 * Scale, min(e.x, e.y));
    float rim = smoothstep(0.0, 0.02, front) * smoothstep(0.06, 0.02, front);
    float3 col = rock + rim * float3(0.55, 0.50, 0.42);
    float a = saturate(s + rim) * i.a.y;
    return float4(saturate(col) * a, a);
}

// ---------------------------------------------------------------- the black hole

float Rings(float ang, float r, float t)
{
    // Gas on its way round: faster further in.
    float turn = ang * 3.0 / 3.14159 + t * 2.6 / max(r, 0.35);
    float gas = Fbm(float2(turn, r * 5.0)) * 0.65 + 0.35 * Noise(float2(turn * 3.1, r * 14.0));
    // The angle jumps from +pi to -pi on the left. Before it does, blend into what comes after,
    // or the ring looks cut there.
    float back = turn - 6.0;
    float next = Fbm(float2(back, r * 5.0)) * 0.65 + 0.35 * Noise(float2(back * 3.1, r * 14.0));
    return lerp(gas, next, smoothstep(1.4, 3.14159, ang));
}

// The light around a hole at d (px from its middle) with a shadow of radius R. rgb + how black.
float4 HoleLight(float2 d, float R, float t)
{
    float r = length(d) / R;
    float dark = smoothstep(1.06, 0.97, r);
    // The disc, seen from a little above: a flat ring, its far side lifted over the top.
    float2 e = float2(d.x, d.y / 0.30) / R;
    float er = length(e);
    float disc = smoothstep(1.25, 1.65, er) * smoothstep(3.5, 2.0, er);
    float gas = Rings(atan2(e.y, e.x), er, t);
    float side = 1.0 + 0.75 * saturate(-e.x / max(er, 0.001)) - 0.35 * saturate(e.x / max(er, 0.001)); // the side coming towards us is brighter
    float front = d.y > 0.0 ? 1.0 : (1.0 - dark);                                                       // the far half hides behind the shadow
    float hot = disc * pow(gas, 1.6) * side * front * 2.1;
    // Its light bent all the way round the shadow.
    float arc = exp(-pow((r - 1.16) * 9.0, 2.0)) * (0.75 + 0.7 * Rings(atan2(d.y, d.x), 1.4, t)) * side;
    float ring = exp(-pow((r - 1.045) * 30.0, 2.0)) * 1.2;
    float3 amber = float3(1.0, 0.56, 0.20), pale = float3(1.0, 0.88, 0.70);
    float3 c = lerp(amber * 0.8, pale, saturate(hot * 0.75)) * hot * 1.25 + lerp(amber, pale, 0.55) * arc * 0.9 + float3(1.0, 0.94, 0.85) * ring;
    return float4(c, dark);
}

// P0.xy: middle (px), P0.z: radius of the shadow (px), P0.w: how far it bends space (px).
// P1.x: strength 0..1.
float4 PSHole(V2P i) : SV_Target
{
    float2 d = i.pos.xy - P0.xy;
    float r = max(length(d), 0.01);
    float R = max(P0.z, 0.5);
    float reach = saturate(1.0 - r / P0.w);
    reach = reach * reach * (3.0 - 2.0 * reach) * P1.x;
    // Light from behind passes the hole on a bent path; close in it comes from the other side.
    float bent = r - 3.6 * R * R / r * reach;
    float swirl = 1.6 * reach * reach * R / r;
    float2 u = d / r;
    u = float2(u.x * cos(swirl) - u.y * sin(swirl), u.x * sin(swirl) + u.y * cos(swirl));
    float lod = 1.6 * reach * saturate(1.6 - r / (R * 3.0));
    float3 col = Desk(P0.xy + u * bent, lod);
    col *= 1.0 - 0.55 * reach * smoothstep(4.5, 1.0, r / R);
    float4 h = HoleLight(d, R, Time);
    col = col * (1.0 - h.w) + h.rgb * P1.x;
    float a = saturate(reach * 14.0);
    return float4(saturate(col) * a, a);
}

// The end: everything drains into it. P0.xy: middle, P0.z: radius of the shadow, P0.w: how much
// has gone (px squared), P1.x: brightness of the light, P1.y: the last flash, P1.z: turning.
float4 PSDrain(V2P i) : SV_Target
{
    float2 d = i.pos.xy - P0.xy;
    float r = max(length(d), 0.01);
    float R = max(P0.z, 0.5);
    // What is here now started further out: the picture flows in like water into a drain.
    float from = sqrt(r * r + P0.w);
    float turn = P1.z * R * 2.4 / (r + R * 0.6) + 0.35 * P0.w / (r * r + P0.w + 1.0) * P1.z;
    float2 u = d / r;
    u = float2(u.x * cos(turn) - u.y * sin(turn), u.x * sin(turn) + u.y * cos(turn));
    float2 src = P0.xy + u * from;
    float stretch = from / r;
    float3 col = 0.0;
    // Smeared along the fall.
    for (int k = 0; k < 6; k++)
    {
        float2 q = P0.xy + u * from * (1.0 + (k - 2.5) * 0.007 * min(stretch - 1.0, 5.0));
        float2 uv = q / Screen;
        float inside = step(0.0, uv.x) * step(uv.x, 1.0) * step(0.0, uv.y) * step(uv.y, 1.0);
        col += Behind.SampleLevel(Lin, uv, min(log2(stretch) * 0.6, 4.0)).rgb * inside / 6.0;
    }
    float2 e = min(src, Screen - src);
    float tearing = saturate(P0.w / (30000.0 * Scale * Scale));
    float torn = lerp(1.0, smoothstep(0.0, 26.0 * Scale, min(e.x, e.y)), tearing);
    col = col * lerp(0.2, 1.0, torn) + float3(1.0, 0.52, 0.18) * (1.0 - torn) * step(0.0, min(e.x, e.y)) * 0.8 * tearing; // the edge of the world glows
    col *= 1.0 - 0.5 * smoothstep(3.6, 1.0, r / R);
    float4 h = HoleLight(d, R, Time);
    col = col * (1.0 - h.w) + h.rgb * P1.x;
    col += float3(1.0, 0.97, 0.92) * P1.y * (exp(-r / (26.0 * Scale)) * 1.6 + exp(-abs(d.y) / (1.5 * Scale)) * exp(-abs(d.x) / (420.0 * Scale)));
    return float4(saturate(col), 1.0);
}

// Two slabs of armoured glass closing over the screen. P0.x: gap (px, 0 = shut), P0.y: the blow (0..1),
// P0.z: light running along the seam (0..1), P0.w: bolts turned (0..1).
float4 PSSlabs(V2P i) : SV_Target
{
    float2 p = i.pos.xy;
    float mid = Screen.x * 0.5;
    float side = p.x < mid ? -1.0 : 1.0;
    float in_ = side * (p.x - mid) - P0.x * 0.5;                // how far into the slab, from its edge
    if (in_ < 0.0) discard;
    float bevel = saturate(1.0 - in_ / (46.0 * Scale));
    float2 push = float2(side * (bevel * bevel * 120.0 + 16.0) * Scale, 9.0 * Scale * sin(p.y / (190.0 * Scale)));
    float lod = 1.7 + 1.6 * bevel;
    float3 col = float3(Desk(p + push * 0.94, lod).r, Desk(p + push, lod).g, Desk(p + push * 1.07, lod).b);
    col = col * float3(0.62, 0.74, 0.74) + float3(0.020, 0.050, 0.055);
    // Thickness: the green of a deep pane at its edge, a lit rim, long soft reflections.
    col = lerp(col, float3(0.10, 0.42, 0.38), 0.45 * pow(bevel, 3.0));
    col += pow(saturate(1.0 - in_ / (3.0 * Scale)), 2.0) * float3(0.75, 1.0, 0.95) * 0.9;
    float streak = smoothstep(0.30, 0.0, abs(frac((p.x * 0.55 + p.y) / (760.0 * Scale) - side * P0.x / (900.0 * Scale)) - 0.5));
    col += streak * 0.07;
    // Steel bolts along the seam.
    float row = 150.0 * Scale;
    float2 b = float2(in_ - 74.0 * Scale, frac(p.y / row) * row - row * 0.5);
    float br = length(b) / (21.0 * Scale);
    if (br < 1.0)
    {
        float turned = P0.w * 2.2 * side;
        float2 q = float2(b.x * cos(turned) - b.y * sin(turned), b.x * sin(turned) + b.y * cos(turned)) / (21.0 * Scale);
        float3 steel = 0.36 + 0.26 * dot(-b / (21.0 * Scale) * float2(side, 1.0), float2(-0.3, 0.9)) + 0.10 * Noise(b * 0.6 / Scale);
        steel = lerp(steel, 0.10, smoothstep(0.09, 0.05, abs(q.y)) * step(abs(q.x), 0.62));
        steel += smoothstep(0.86, 1.0, br) * 0.18;
        col = lerp(col, steel, smoothstep(1.0, 0.95, br));
    }
    // The lock in the middle: a steel wheel that slides out of the seam and turns home.
    float2 c0 = p - Screen * 0.5;
    float big = 96.0 * Scale * smoothstep(0.0, 0.45, P0.w), cr = length(c0) / max(big, 0.01);
    if (big > 1.0 && cr < 1.0)
    {
        float a0 = atan2(c0.y, c0.x) + P0.w * 3.6652, spoke = abs(frac(a0 / 6.28318 * 3.0) - 0.5) * 2.0;   // three spokes
        float2 dir = c0 / (length(c0) + 0.001);
        float brushed = 0.5 * Noise(float2(cr * 40.0, a0 * 2.0)) + 0.5 * Noise(float2(cr * 90.0, a0 * 3.0 + 7.0));
        float3 steel2 = 0.30 + 0.20 * brushed + 0.16 * sin(a0 * 2.0 + 0.8);
        float rimw = smoothstep(0.80, 0.83, cr), hub = smoothstep(0.30, 0.27, cr), arm = smoothstep(0.80, 0.86, spoke);
        float solid = max(max(rimw, hub), arm);
        float3 well = float3(0.030, 0.045, 0.050);
        steel2 = lerp(well, steel2, solid);
        steel2 += (smoothstep(0.90, 0.99, cr) - smoothstep(0.86, 0.80, cr) * rimw * 0.8) * dot(dir, float2(-0.45, -0.85)) * 0.30;
        steel2 += float3(0.25, 1.0, 0.85) * smoothstep(0.16, 0.0, cr) * smoothstep(0.75, 1.0, P0.w) * 1.2;           // locked: the light in the hub comes on
        steel2 += float3(0.20, 0.85, 0.72) * exp(-pow((cr - 0.565) * 26.0, 2.0)) * (1.0 - solid) * (0.25 + 0.75 * smoothstep(0.75, 1.0, P0.w));
        col = lerp(col, steel2, smoothstep(1.0, 0.985, cr));
    }
    else if (big > 1.0) col *= 1.0 - 0.42 * exp(-(cr - 1.0) * 7.0);
    // The blow: a white line where they meet and cracks of light running out.
    float seam = exp(-abs(p.x - mid) / (5.0 * Scale)) * smoothstep(1.0, 0.0, abs(p.y / Screen.y - 0.5) * 2.0 - P0.z * 2.0 + 1.0);
    if (cr < 1.0 && big > 1.0) seam = 0.0;
    col += seam * float3(0.55, 1.0, 0.92) * (P0.y * 1.6 + 0.35 * P0.z);
    col += P0.y * 0.35 * exp(-in_ / (160.0 * Scale));
    return float4(saturate(col), 1.0);
}

// A shock wave: a thin ring of light that pushes the picture behind it outwards.
float4 PSRing(V2P i) : SV_Target
{
    float2 d = i.uv * 2.0 - 1.0;
    float r = length(d);
    float band = exp(-pow((r - 0.88) * 16.0, 2.0));
    float3 col = Desk(i.pos.xy - d / max(r, 0.001) * band * 26.0 * Scale, 0.0) + band * float3(1.0, 0.9, 0.75) * 0.28;
    float a = saturate(band * 1.6) * i.a.y * step(r, 1.0);
    return float4(saturate(col) * a, a);
}
