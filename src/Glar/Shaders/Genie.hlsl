// Genie.hlsl - the minimise effect: a window's picture warped along a funnel into its dock icon.
cbuffer GenieParams : register(b0)
{
    float4 Src;      // the window: left, top, right, bottom (overlay px)
    float4 Dst;      // the icon
    float2 SnapSize; // the picture's size in px
    float  T;        // 0 = window, 1 = inside the icon
    float  Alpha;
    float4 Mouth;    // the opened icon: left, right, the line the window slips behind, strength
    float  Edge;     // where the dock is: 0 bottom, 1 top, 2 left, 3 right
    float2 Size;     // the overlay in px
    float  Pad;
};
Texture2D Snap : register(t0);
SamplerState Lin : register(s0);

float4 VSMain(uint id : SV_VertexID) : SV_Position
{
    float2 uv = float2((id << 1) & 2, id & 2);
    return float4(uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
}

float4 PSMain(float4 pos : SV_Position) : SV_Target
{
    // Everything below works as if the icon were at the bottom.
    float2 p = pos.xy;
    if (Edge > 2.5) p = p.yx;
    else if (Edge > 1.5) p = float2(p.y, Size.x - p.x);
    else if (Edge > 0.5) p.y = Size.y - p.y;
    // The bottom edge reaches for the icon first, the sides bend into a funnel, and
    // then the top follows everything down into it.
    float bendT = smoothstep(0.0, 0.5, T);
    float botT  = smoothstep(0.0, 0.55, T);
    float topT  = smoothstep(0.30, 1.0, T);
    float top = lerp(Src.y, Dst.y, topT);
    float bot = lerp(Src.w, Dst.w, botT);
    if (p.y < top - 1.0 || p.y > bot + 1.0) discard;
    float v = saturate((p.y - top) / max(bot - top, 1.0));

    float w = saturate((p.y - Src.y) / max(Dst.w - Src.y, 1.0));
    float curve = 0.5 - 0.5 * cos(3.14159 * w);
    float f = saturate(max(bendT * curve, topT));
    float left = lerp(Src.x, Dst.x, f);
    float right = lerp(Src.z, Dst.z, f);
    if (p.x < left - 1.0 || p.x > right + 1.0) discard;
    float u = saturate((p.x - left) / max(right - left, 1.0));

    float2 uv = float2(u, v);
    if (Edge > 2.5) uv = float2(v, u);
    else if (Edge > 1.5) uv = float2(1.0 - v, u);
    else if (Edge > 0.5) uv.y = 1.0 - v;

    // Sharp when large, smooth (no shimmer) when squeezed small.
    float squeezeX = SnapSize.x / max(right - left, 1.0);
    float squeezeY = SnapSize.y / max(bot - top, 1.0);
    float lod = log2(max(max(squeezeX, squeezeY), 1.0));
    float3 c = Snap.SampleLevel(Lin, uv, lod).rgb;

    // Soft one-pixel edges.
    float edge = saturate(min(p.x - left, right - p.x) + 0.5) * saturate(min(p.y - top, bot - p.y) + 0.5);
    // Into the icon, not over it: below the mouth of the opened icon the window is behind
    // its tipped-forward front, so only the part still above the mouth shows.
    float inColumn = saturate(min(p.x - Mouth.x, Mouth.y - p.x) * 0.25 + 1.0);
    float behind = saturate((p.y - Mouth.z) * 0.5 + 0.5) * inColumn * Mouth.w;
    float a = Alpha * edge * (1.0 - behind);
    return float4(c * a, a);
}