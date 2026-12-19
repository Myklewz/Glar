// GlassCore.hlsli - the optics of the glass, shared by the app (Glass.hlsl) and
// the browser preview. tools/sync_preview.py copies this file into
// preview/index.html, so it is written in the subset that HLSL and GLSL share:
// every literal is a float, there are no single-argument vector constructors,
// no scalar swizzles and no globals.
//
// The model is a real slab of glass lying on the screen:
//   • Its edge is a rounded bevel (between a circle and a squircle), wide enough
//     that the lensing band reads as real thickness rather than a thin sheet.
//   • Every pixel sends a view ray down through that surface. The ray bends by
//     Snell's law (index of refraction Ior) and hits the screen at an offset,
//     which is the refraction. Red, green and blue use slightly different
//     indices, which gives dispersion.
//   • The surface reflects a soft environment (Fresnel, F0 = 0.04 as for real
//     glass), so the edge facing the light brightens and the far edge darkens.
//   • A sharp specular glint shows where the rim faces the light.
//   • The body adds only a little frost and colour lift, so the centre stays clear.
//   • Depth cues of a thick slab: the rim is a touch darker (light travels further
//     through the glass there), and the side away from the light glows, where light
//     that entered the lit side leaves through the thickness.

float RoundBoxDistance(float2 p, float2 halfSize, float r)
{
    float2 q = abs(p) - halfSize + float2(r, r);
    return length(max(q, float2(0.0, 0.0))) + min(max(q.x, q.y), 0.0) - r;
}

// Surface height at `inset` px from the edge, and its slope.
float GlassHeight(float inset)
{
    float s = saturate(inset / max(Bevel, 1.0));
    float a = 1.0 - s;
    // h = T * (1 - a^2.5)^0.4
    return Thickness * pow(saturate(1.0 - pow(a, 2.5)), 0.4);
}

float GlassSlope(float inset)
{
    float s = saturate(inset / max(Bevel, 1.0));
    float a = 1.0 - s;
    float inner = max(1.0 - pow(a, 2.5), 0.0005);
    float slope = (Thickness / max(Bevel, 1.0)) * pow(a, 1.5) * pow(inner, -0.6);
    return min(slope, 40.0);
}

float3 BackdropBlur(float2 px, float lod)
{
    float2 uv = (px + CaptureOrigin) / CaptureSize;
    float2 o = exp2(lod) * 0.5 / CaptureSize;
    float3 c = BackdropAt(uv + float2(o.x, o.y), lod);
    c += BackdropAt(uv + float2(-o.x, o.y), lod);
    c += BackdropAt(uv + float2(o.x, -o.y), lod);
    c += BackdropAt(uv + float2(-o.x, -o.y), lod);
    return c * 0.25;
}

// Where the view ray through the surface lands, for one index of refraction.
float2 RefractOffset(float3 normal, float height, float ior)
{
    float3 r = refract(float3(0.0, 0.0, -1.0), normal, 1.0 / ior);
    return r.xy * (height / max(-r.z, 0.08)) * Refraction;
}

// Premultiplied colour of the glass (and its shadow) at a window pixel.
float4 GlassPixel(float2 pixel)
{
    float2 p = pixel - GlassCenter;
    float d = RoundBoxDistance(p, GlassHalfSize, CornerRadius);

    // Soft, faint drop shadow: real glass casts a very light one.
    float2 shadowOffset = float2(0.0, 0.25 * ShadowRadius);
    float ds = RoundBoxDistance(p - shadowOffset, GlassHalfSize, CornerRadius);
    float sdist = max(ds, 0.0) / max(ShadowRadius, 1.0);
    float shadow = ShadowAlpha * exp(-2.5 * sdist * sdist) * Opacity;

    float coverage = saturate(0.5 - d);
    if (coverage <= 0.0)
    {
        return float4(0.0, 0.0, 0.0, saturate(shadow));
    }

    // Outward direction of the rim.
    float2 e = float2(0.5, 0.0);
    float2 g = float2(
        RoundBoxDistance(p + e, GlassHalfSize, CornerRadius) - RoundBoxDistance(p - e, GlassHalfSize, CornerRadius),
        RoundBoxDistance(p + float2(0.0, 0.5), GlassHalfSize, CornerRadius) - RoundBoxDistance(p - float2(0.0, 0.5), GlassHalfSize, CornerRadius));
    float2 outward = g / max(length(g), 0.00001);

    float inset = max(-d, 0.0);
    float height = GlassHeight(inset);
    float slope = GlassSlope(inset);
    float3 normal = normalize(float3(outward.x * slope, outward.y * slope, 1.0));

    // ---- Refraction with dispersion (Cauchy-like spread of the index) ----
    float spread = 0.045 * Dispersion;
    float2 offR = RefractOffset(normal, height, Ior - spread);
    float2 offG = RefractOffset(normal, height, Ior);
    float2 offB = RefractOffset(normal, height, Ior + spread);

    float3 col;
    col.r = BackdropBlur(pixel + offR, Frost).r;
    col.g = BackdropBlur(pixel + offG, Frost).g;
    col.b = BackdropBlur(pixel + offB, Frost).b;

    // ---- Body ----
    float luma = dot(col, float3(0.2126, 0.7152, 0.0722));
    col = lerp(float3(luma, luma, luma), col, Saturation);
    col = lerp(col, float3(1.0, 1.0, 1.0), Tint);

    float2 l2 = normalize(LightDir);

    // ---- Thickness: longer path through the glass near the rim ----
    float path = saturate((1.0 / max(normal.z, 0.2) - 1.0) * 0.35);
    col *= 1.0 - 0.05 * path * Reflection;

    // ---- Light leaving through the far side of the slab ----
    float band = saturate(1.0 - inset / max(0.5 * Bevel, 1.0));
    float far = saturate(dot(outward, -l2));
    col = lerp(col, float3(1.0, 1.0, 1.0), band * band * far * 0.10 * Specular);

    // ---- Reflection of a soft environment (Fresnel) ----
    float3 view = float3(0.0, 0.0, 1.0);
    float3 refl = reflect(-view, normal);
    float cosTheta = saturate(normal.z);
    float fresnel = 0.04 + 0.96 * pow(1.0 - cosTheta, 5.0);
    float towardLight = saturate(0.5 + 0.5 * dot(refl.xy, l2) / max(length(refl.xy), 0.0001));
    float3 env = lerp(float3(0.06, 0.06, 0.08), float3(1.0, 1.0, 1.0), towardLight * towardLight);
    col = lerp(col, env, saturate(fresnel * Reflection));

    // ---- Specular glint from a light up and to the side ----
    float3 L = normalize(float3(l2.x, l2.y, 0.35));
    float spec = pow(saturate(dot(refl, L)), 120.0);
    col += float3(spec, spec, spec) * (2.2 * Specular);

    // A hairline where light catches the very edge of the glass.
    float lip = (1.0 - smoothstep(0.0, 1.25 * Scale, inset)) * (0.35 + 0.65 * saturate(dot(outward, l2)));
    col += float3(lip, lip, lip) * (0.38 * Specular);

    col = saturate(col);
    float a = coverage * Opacity;
    float alpha = a + saturate(shadow) * (1.0 - a);
    return float4(col * a, alpha);
}
