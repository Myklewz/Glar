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
//   • Style touches: the body can lean toward a colour (smoked or tinted glass), a
//     soft sheen can gloss the top, and a rim light can trace the inside of the edge.
//   • Living glass: the surface swells into a soft lens under the mouse, the rim
//     near the mouse catches light as if the pointer were a lamp, a click sends a
//     ripple through the slab, and each icon spills a little of its colour into
//     the glass around it, like light through stained glass.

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
    // h = T * (1 - a^4)^0.4. The curve flattens out gently where the rim meets the flat
    // middle (a^2.5 bent the light on, then stopped abruptly, which showed as a faint line
    // running all the way round, one bevel in from the edge).
    return Thickness * pow(saturate(1.0 - pow(a, 4.0)), 0.4);
}

float GlassSlope(float inset)
{
    float s = saturate(inset / max(Bevel, 1.0));
    float a = 1.0 - s;
    float inner = max(1.0 - pow(a, 4.0), 0.0005);
    float slope = (Thickness / max(Bevel, 1.0)) * 1.6 * pow(a, 3.0) * pow(inner, -0.6);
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
    float2 tilt = outward * slope;

    // Away from the very edge, so the living effects never tear the rim.
    float inner = smoothstep(2.0 * Scale, 10.0 * Scale, inset);

    // ---- Lens under the mouse: a soft dome on the surface ----
    float2 cp = pixel - Cursor;
    float cr = max(CursorRadius, 1.0);
    float dome = CursorAmount * inner * exp(-dot(cp, cp) / (cr * cr));
    float domeLift = 0.30 * Thickness;
    height += dome * domeLift;
    tilt += dome * domeLift * 2.0 * cp / (cr * cr);

    // ---- Ripple from a click: one ring running outward and dying away ----
    float rippleGlow = 0.0;
    if (RippleAge >= 0.0 && RippleAge < 1.4)
    {
        float2 rp = pixel - RippleAt;
        float rd = max(length(rp), 0.001);
        float w = 22.0 * Scale;
        float x = (rd - RippleAge * 520.0 * Scale) / w;
        float fade = (1.0 - RippleAge / 1.4);
        float env = exp(-x * x * 0.6) * fade * fade * inner;
        float dwdr = (cos(x * 3.14159) * 3.14159 / w) * env;
        tilt -= (rp / rd) * dwdr * 0.24 * Thickness;
        height += sin(x * 3.14159) * env * 0.24 * Thickness;
        // the crest of the ring catches a little light
        rippleGlow = max(sin(x * 3.14159), 0.0) * env;
    }

    // ---- Shapes raised out of the glass (buttons, tiles) or pressed into it (wells).
    // Each is a small slab of the same glass with its own rounded edge, so light bends
    // round it, its rim catches the glint, and it casts a faint contact shadow. ----
    float bumpShade = 0.0;
    float bumpTintAmount = 0.0;
    float3 bumpTint = float3(0.0, 0.0, 0.0);
    for (int j = 0; j < 48; j++)
    {
        if (float(j) >= BumpCount) break;
        float4 brect = BumpRect[j];
        float4 bshape = BumpShape[j];
        float2 bp = pixel - brect.xy;
        float bd = RoundBoxDistance(bp, brect.zw, bshape.x);
        if (bd > 9.0 * Scale) continue; // too far away to cast a shadow here
        if (bd > 0.0)
        {
            // Just outside a raised shape: a soft shadow, a little heavier below it.
            float2 sp = bp - float2(0.0, 1.2 * Scale);
            float sd = max(RoundBoxDistance(sp, brect.zw, bshape.x), 0.0) / (3.0 * Scale);
            bumpShade += max(bshape.y, 0.0) * exp(-sd * sd) * inner;
        }
        else
        {
            float2 bgrad = float2(
                RoundBoxDistance(bp + e, brect.zw, bshape.x) - RoundBoxDistance(bp - e, brect.zw, bshape.x),
                RoundBoxDistance(bp + float2(0.0, 0.5), brect.zw, bshape.x) - RoundBoxDistance(bp - float2(0.0, 0.5), brect.zw, bshape.x));
            float2 bout = bgrad / max(length(bgrad), 0.00001);
            // A soft S-shaped rise: flat at the outline, steepest halfway up the edge, flat on
            // top. No sudden change of slope anywhere, so the bent light never steps.
            float bedge = max(bshape.z, 1.0);
            float bs = saturate(-bd / bedge);
            float ba = 1.0 - bs;
            float binner = max(1.0 - pow(ba, 4.0), 0.0005);
            float bthick = bshape.y * Thickness * 0.5;
            height += bthick * pow(binner, 0.4);
            // Fade the edge in over about a pixel so the outline stays smooth, not stepped.
            float baa = smoothstep(0.0, 1.25 * Scale, -bd);
            tilt += bout * baa * clamp((bthick / bedge) * 1.6 * pow(ba, 3.0) * pow(binner, -0.6), -40.0, 40.0);
            float bt = bshape.w * smoothstep(0.0, 1.5 * Scale, -bd);
            if (bt > bumpTintAmount)
            {
                bumpTintAmount = bt;
                bumpTint = BumpTint[j].rgb;
            }
        }
    }

    float3 normal = normalize(float3(tilt.x, tilt.y, 1.0));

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
    col = lerp(col, TintColor, Tint);
    col *= 1.0 - 0.22 * saturate(bumpShade);
    // Coloured glass: the light through it takes on its colour, a little deeper in tone.
    col = lerp(col, bumpTint * (0.55 + 0.45 * luma), bumpTintAmount);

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
    // Which way the surface faces only counts as much as it is tilted: on the flat middle the
    // direction is meaningless, and a hard switch there drew a faint line one bevel in from
    // the edge, all the way round.
    float reflLen = length(refl.xy);
    float lightSide = dot(refl.xy, l2) / max(reflLen, 0.0001) * smoothstep(0.0, 0.25, reflLen);
    float towardLight = saturate(0.5 + 0.5 * lightSide);
    float3 env = lerp(float3(0.06, 0.06, 0.08), float3(1.0, 1.0, 1.0), towardLight * towardLight);
    col = lerp(col, env, saturate(fresnel * Reflection));

    // ---- Specular glint from a light up and to the side ----
    float3 L = normalize(float3(l2.x, l2.y, 0.35));
    float spec = pow(saturate(dot(refl, L)), 120.0);
    col += float3(spec, spec, spec) * (2.2 * Specular);

    // ---- Colour bleed: each icon tints the glass around it ----
    float3 bleed = float3(0.0, 0.0, 0.0);
    for (int i = 0; i < 16; i++)
    {
        if (float(i) >= GlowCount) break;
        float4 gl = Glow[i];
        float2 gp = pixel - gl.xy;
        float gr = max(gl.z, 1.0);
        bleed += GlowColor[i].rgb * (gl.w * exp(-dot(gp, gp) / (gr * gr)));
    }
    col = col + bleed * 0.30 * (1.0 - 0.45 * col);
    col = lerp(col, float3(1.0, 1.0, 1.0), rippleGlow * 0.18);

    // ---- Light from the mouse: the rim facing the pointer lights up nearby ----
    // Only the rim right next to the pointer: a wider reach lights the far edge too,
    // which reads as a stray reflection.
    float near = CursorAmount * exp(-dot(cp, cp) / (1.2 * cr * cr));
    float toward = saturate(dot(outward, cp / max(length(cp), 0.001)));
    float rimBand = 1.0 - smoothstep(1.5 * Scale, 0.45 * Bevel, inset);
    col += float3(1.0, 1.0, 1.0) * (near * toward * toward * rimBand * 0.32);
    // and a faint glow on the surface right under it
    col = lerp(col, float3(1.0, 1.0, 1.0), dome * 0.06);

    // ---- Sheen: a soft gloss across the top, fading out toward the middle ----
    float top = saturate(0.5 - 0.5 * p.y / max(GlassHalfSize.y, 1.0));
    col = lerp(col, float3(1.0, 1.0, 1.0), Sheen * 0.16 * pow(top, 3.0));

    // ---- Rim light: a thin bright line just inside the edge, strongest where the rim
    // faces the light or faces straight away from it ----
    float ringIn = smoothstep(0.6 * Scale, 1.6 * Scale, inset);
    float ringOut = 1.0 - smoothstep(2.2 * Scale, 3.6 * Scale, inset);
    float facing = abs(dot(outward, l2));
    float ring = ringIn * ringOut * (0.25 + 0.75 * facing * facing);
    col += float3(ring, ring, ring) * (0.5 * RimLight);

    // A hairline where light catches the very edge of the glass.
    float lip = (1.0 - smoothstep(0.0, 1.25 * Scale, inset)) * (0.35 + 0.65 * saturate(dot(outward, l2)));
    col += float3(lip, lip, lip) * (0.38 * Specular);

    col = saturate(col);
    float a = coverage * Opacity;
    float alpha = a + saturate(shadow) * (1.0 - a);
    return float4(col * a, alpha);
}
