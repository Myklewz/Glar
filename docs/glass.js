// The glass on this page. Every [data-glass] element is a real slab: the part of the page behind it
// is painted into a texture, and the same shader that runs in Glar bends it.
(() => {
"use strict";

const FRAG = `#version 300 es
precision highp float;
uniform vec2 WindowSize, CaptureOrigin, CaptureSize, GlassCenter, GlassHalfSize, LightDir;
uniform float CornerRadius, Bevel, Thickness, Ior, Refraction, Dispersion, Frost, Scale, Tint, Saturation, Reflection, Specular, ShadowAlpha, ShadowRadius, Opacity;
uniform float Sheen, RimLight, CursorRadius, CursorAmount, RippleAge, GlowCount;
uniform vec3 TintColor;
uniform vec2 Cursor, RippleAt;
uniform vec4 Glow[16], GlowColor[16];
uniform float BumpCount;
uniform vec4 BumpRect[48], BumpShape[48], BumpTint[48];
uniform sampler2D Backdrop;
out vec4 fragColor;
#define float2 vec2
#define float3 vec3
#define float4 vec4
#define lerp mix
float saturate(float x) { return clamp(x, 0.0, 1.0); }
vec2 saturate(vec2 x) { return clamp(x, 0.0, 1.0); }
vec3 saturate(vec3 x) { return clamp(x, 0.0, 1.0); }
vec3 BackdropAt(vec2 uv, float lod) { return textureLod(Backdrop, uv, lod).rgb; }
// The part between the marks is src/Glar/Shaders/GlassCore.hlsli, copied by tools/sync_preview.py.
// CORE BEGIN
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

// Surface height at 'inset' px from the edge, and its slope.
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
// CORE END
void main() { fragColor = GlassPixel(vec2(gl_FragCoord.x, WindowSize.y - gl_FragCoord.y)); }`;
const VERT = `#version 300 es
void main() { vec2 uv = vec2((gl_VertexID << 1) & 2, gl_VertexID & 2); gl_Position = vec4(uv * 2.0 - 1.0, 0.0, 1.0); }`;

/** The look, as in Glar's settings. Changing it changes all the glass on the page. */
const look = { thickness: 58, refraction: 1.8, frost: 0.4, tint: 0.02, dispersion: 0.45, ior: 1.5 };
/** The colours of the song playing: null, or three [r, g, b] from 0 to 1. */
let album = null;

const canvas = document.createElement("canvas");
const gl = canvas.getContext("webgl2", { alpha: true, premultipliedAlpha: true, antialias: false, preserveDrawingBuffer: true });
let prog, tex;
const loc = {};
const U = n => loc[n] ?? (loc[n] = gl.getUniformLocation(prog, n));

function start() {
  if (!gl) return false;
  const sh = (t, s) => { const o = gl.createShader(t); gl.shaderSource(o, s); gl.compileShader(o); return o; };
  prog = gl.createProgram();
  const f = sh(gl.FRAGMENT_SHADER, FRAG);
  gl.attachShader(prog, sh(gl.VERTEX_SHADER, VERT));
  gl.attachShader(prog, f);
  gl.linkProgram(prog);
  if (!gl.getProgramParameter(prog, gl.LINK_STATUS)) { console.warn("Glass:", gl.getShaderInfoLog(f)); return false; }
  gl.useProgram(prog);
  gl.bindVertexArray(gl.createVertexArray());
  tex = gl.createTexture();
  gl.bindTexture(gl.TEXTURE_2D, tex);
  for (const [k, v] of [[gl.TEXTURE_MIN_FILTER, gl.LINEAR_MIPMAP_LINEAR], [gl.TEXTURE_MAG_FILTER, gl.LINEAR], [gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE], [gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE]]) gl.texParameteri(gl.TEXTURE_2D, k, v);
  return true;
}

// ------------------------------------------------------------------ painting the page

// What is on the page, in the order it is drawn: boxes, pictures and lines of text, in page pixels.
let list = [], stale = true;
const visible = c => c && c !== "transparent" && !/^rgba\(.*, 0\)$/.test(c);

function read() {
  stale = false;
  list = [];
  const sx = scrollX, sy = scrollY;
  const walk = (el, glass, shown) => {
    if (el.hasAttribute("data-over") || el.hidden) return; // lies above the page, never behind glass
    const cs = getComputedStyle(el);
    if (cs.display === "none" || cs.visibility === "hidden") return;
    const alpha = shown * +cs.opacity;
    if (alpha < 0.02) return;
    if (el.hasAttribute("data-glass")) glass = el;
    const r = el.getBoundingClientRect();
    const box = { x: r.left + sx, y: r.top + sy, w: r.width, h: r.height, el, glass, alpha };
    if (/^(CANVAS|IMG|VIDEO)$/.test(el.tagName)) { list.push({ ...box, kind: "picture", radius: parseFloat(cs.borderTopLeftRadius) || 0, fit: cs.objectFit }); return; }
    if (visible(cs.backgroundColor)) list.push({ ...box, kind: "box", color: cs.backgroundColor, radius: Math.min(parseFloat(cs.borderTopLeftRadius) || 0, r.height / 2, r.width / 2) });
    if (el.tagName === "svg") return;
    for (const n of el.childNodes) {
      if (n.nodeType === 1) walk(n, glass, alpha);
      else if (n.nodeType === 3 && n.data.trim()) lines(n, cs, glass, el, alpha, sx, sy);
    }
  };
  walk(document.querySelector("main"), null, 1);
}

/** Splits a text node where the browser broke its lines. */
function lines(node, cs, glass, el, alpha, sx, sy) {
  const range = document.createRange(), text = node.data, words = /\S+/g;
  let m, line = null;
  const font = `${cs.fontWeight} ${cs.fontSize} ${cs.fontFamily}`;
  const push = () => { if (line) list.push({ kind: "text", ...line, font, color: cs.color, spacing: cs.letterSpacing === "normal" ? "0px" : cs.letterSpacing, el, glass, alpha }); };
  while ((m = words.exec(text))) {
    range.setStart(node, m.index);
    range.setEnd(node, m.index + m[0].length);
    const r = range.getClientRects()[0];
    if (!r) continue;
    if (line && Math.abs(r.top + sy - line.y) < 3) { line.text += " " + m[0]; line.w = r.right + sx - line.x; }
    else { push(); line = { text: m[0], x: r.left + sx, y: r.top + sy, w: r.width, h: r.height }; }
  }
  push();
}

const paper = document.createElement("canvas");
const pen = paper.getContext("2d", { willReadFrequently: false });

/** Paints a part of the page (page pixels) as it is behind this piece of glass. */
function paint(x, y, w, h, s, skip) {
  const W = Math.ceil(w * s), H = Math.ceil(h * s);
  if (paper.width !== W || paper.height !== H) { paper.width = W; paper.height = H; }
  pen.setTransform(s, 0, 0, s, -x * s, -y * s);
  pen.globalAlpha = 1;
  pen.fillStyle = getComputedStyle(document.body).backgroundColor;
  pen.fillRect(x, y, w, h);
  for (const o of list) {
    if (o.x > x + w || o.x + o.w < x || o.y > y + h || o.y + o.h < y) continue;
    if (skip && o.glass === skip) continue;
    pen.globalAlpha = o.alpha;
    if (o.kind === "box") {
      pen.fillStyle = o.color;
      if (o.radius) { pen.beginPath(); pen.roundRect(o.x, o.y, o.w, o.h, o.radius); pen.fill(); }
      else pen.fillRect(o.x, o.y, o.w, o.h);
    } else if (o.kind === "picture") {
      const e = o.el, iw = e.videoWidth || e.naturalWidth || e.width, ih = e.videoHeight || e.naturalHeight || e.height;
      if (!iw || !ih) continue;
      pen.save();
      if (o.radius) { pen.beginPath(); pen.roundRect(o.x, o.y, o.w, o.h, o.radius); pen.clip(); }
      try {
        if (o.fit === "cover") {
          const k = Math.max(o.w / iw, o.h / ih), cw = o.w / k, ch = o.h / k;
          pen.drawImage(e, (iw - cw) / 2, (ih - ch) / 2, cw, ch, o.x, o.y, o.w, o.h);
        } else pen.drawImage(e, o.x, o.y, o.w, o.h);
      } catch { /* a clip that hasn't loaded */ }
      pen.restore();
    } else {
      pen.font = o.font;
      if ("letterSpacing" in pen) pen.letterSpacing = o.spacing;
      pen.fillStyle = o.color;
      const t = pen.measureText(o.text), a = t.fontBoundingBoxAscent, d = t.fontBoundingBoxDescent;
      pen.fillText(o.text, o.x, o.y + (o.h - a - d) / 2 + a);
    }
  }
  pen.globalAlpha = 1;
}

// ------------------------------------------------------------------ the pieces of glass

const pieces = new Map();
const ROOM = 26; // around each piece, for its shadow

function piece(el) {
  let p = pieces.get(el);
  if (p) return p;
  const c = document.createElement("canvas");
  c.className = "optic";
  c.setAttribute("aria-hidden", "true");
  c.style.margin = `-${ROOM}px`;
  el.prepend(c);
  p = { el, c, ctx: c.getContext("2d"), dirty: true, cursor: 0, mx: 0, my: 0, inside: false, ripple: -1, rx: 0, ry: 0, glows: null, fixed: getComputedStyle(el).position === "fixed" || !!el.closest("[data-over]"), key: "" };
  el.addEventListener("pointermove", e => { const r = el.getBoundingClientRect(); p.mx = e.clientX - r.left; p.my = e.clientY - r.top; p.inside = true; wake(); });
  el.addEventListener("pointerleave", () => { p.inside = false; wake(); });
  el.addEventListener("pointerdown", e => { const r = el.getBoundingClientRect(); p.rx = e.clientX - r.left; p.ry = e.clientY - r.top; p.ripple = performance.now(); wake(); });
  pieces.set(el, p);
  return p;
}

const hexless = v => v.map(x => Math.max(0, Math.min(1, x)));
const buf = { rect: new Float32Array(192), shape: new Float32Array(192), tint: new Float32Array(192), glow: new Float32Array(64), color: new Float32Array(64) };

function draw(p, now) {
  const el = p.el, r = el.getBoundingClientRect();
  if (r.width < 4 || r.height < 4) return;
  const s = Math.min(devicePixelRatio || 1, 2);
  const w = r.width + 2 * ROOM, h = r.height + 2 * ROOM, W = Math.round(w * s), H = Math.round(h * s);
  const reach = Math.ceil(look.thickness * 1.6 * look.refraction * 1.2) + 8;
  const pad = Math.max(0, reach - ROOM);
  // Whole device pixels, or letters under the glass would shimmer while scrolling.
  const px = Math.round((r.left + scrollX - ROOM - pad) * s) / s, py = Math.round((r.top + scrollY - ROOM - pad) * s) / s;
  paint(px, py, w + 2 * pad, h + 2 * pad, s, el);

  gl.pixelStorei(gl.UNPACK_FLIP_Y_WEBGL, false);
  gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, paper);
  gl.generateMipmap(gl.TEXTURE_2D);
  if (canvas.width < W || canvas.height < H) { canvas.width = Math.max(canvas.width, W); canvas.height = Math.max(canvas.height, H); }
  gl.viewport(0, 0, W, H);
  gl.enable(gl.SCISSOR_TEST);
  gl.scissor(0, 0, W, H);
  gl.clearColor(0, 0, 0, 0);
  gl.clear(gl.COLOR_BUFFER_BIT);

  const gw = r.width * s, gh = r.height * s, radius = Math.min((parseFloat(getComputedStyle(el).borderTopLeftRadius) || 0) * s, gw / 2, gh / 2);
  const bevel = Math.max(1, Math.min(Math.min(gw, gh) / 2 - 1, radius));
  const a = 250 * Math.PI / 180;
  gl.uniform2f(U("WindowSize"), W, H);
  gl.uniform2f(U("CaptureOrigin"), pad * s, pad * s);
  gl.uniform2f(U("CaptureSize"), paper.width, paper.height);
  gl.uniform2f(U("GlassCenter"), W / 2, H / 2);
  gl.uniform2f(U("GlassHalfSize"), gw / 2, gh / 2);
  gl.uniform2f(U("LightDir"), Math.cos(a), Math.sin(a));
  const f = { CornerRadius: radius, Bevel: bevel, Thickness: look.thickness * s, Ior: look.ior, Refraction: look.refraction, Dispersion: look.dispersion, Frost: look.frost + (s > 1 ? 0.4 : 0),
    Scale: s, Tint: look.tint, Saturation: 1.12, Reflection: 1, Specular: 1, ShadowAlpha: 0.22, ShadowRadius: 18 * s, Opacity: 1, Sheen: 0, RimLight: 0,
    CursorRadius: Math.min(40, r.height * 0.6) * s, CursorAmount: p.cursor, RippleAge: p.ripple < 0 ? -1 : (now - p.ripple) / 1000 };
  for (const k in f) gl.uniform1f(U(k), f[k]);
  gl.uniform3f(U("TintColor"), 1, 1, 1);
  gl.uniform2f(U("Cursor"), (p.mx + ROOM) * s, (p.my + ROOM) * s);
  gl.uniform2f(U("RippleAt"), (p.rx + ROOM) * s, (p.ry + ROOM) * s);

  // Controls are raised out of the glass (or pressed in) where the page says so.
  let n = 0;
  for (const b of el.querySelectorAll("[data-lift]")) {
    if (n === 48 || b.offsetParent === null) continue;
    const q = b.getBoundingClientRect(), lift = +b.dataset.lift, rad = Math.min((parseFloat(getComputedStyle(b).borderTopLeftRadius) || 0), q.height / 2, q.width / 2) * s;
    const hw = q.width * s / 2, hh = q.height * s / 2;
    buf.rect.set([(q.left - r.left + ROOM + q.width / 2) * s, (q.top - r.top + ROOM + q.height / 2) * s, hw, hh], n * 4);
    buf.shape.set([rad, lift, Math.max(1, Math.min(hw, hh, Math.max(rad, 4 * s), 10 * s)), +(b.dataset.tint || 0)], n * 4);
    const t = b.dataset.tint ? rgb(getComputedStyle(b).getPropertyValue("--lit") || getComputedStyle(document.documentElement).getPropertyValue("--accent")) : [0, 0, 0];
    buf.tint.set([...t, 0], n * 4);
    n++;
  }
  gl.uniform4fv(U("BumpRect"), buf.rect);
  gl.uniform4fv(U("BumpShape"), buf.shape);
  gl.uniform4fv(U("BumpTint"), buf.tint);
  gl.uniform1f(U("BumpCount"), n);

  const glows = [...(p.glows || [])];
  if (album && !el.hasAttribute("data-plain")) {
    const q = Math.min(260, (r.width + r.height) * 0.27);
    glows.push([r.width * 0.1, r.height * 0.15, q, 0.8, album[0]], [r.width * 0.95, r.height * 0.45, q, 0.6, album[1]], [r.width * 0.45, r.height, q, 0.7, album[2]]);
  }
  glows.slice(0, 16).forEach((g, i) => { buf.glow.set([(g[0] + ROOM) * s, (g[1] + ROOM) * s, g[2] * s, g[3]], i * 4); buf.color.set([...hexless(g[4]), 0], i * 4); });
  gl.uniform4fv(U("Glow"), buf.glow);
  gl.uniform4fv(U("GlowColor"), buf.color);
  gl.uniform1f(U("GlowCount"), Math.min(16, glows.length));
  gl.drawArrays(gl.TRIANGLES, 0, 3);

  if (p.c.width !== W || p.c.height !== H) { p.c.width = W; p.c.height = H; p.c.style.width = w + "px"; p.c.style.height = h + "px"; }
  else p.ctx.clearRect(0, 0, W, H);
  p.ctx.drawImage(canvas, 0, canvas.height - H, W, H, 0, 0, W, H);
}

function rgb(c) {
  c = c.trim();
  if (c[0] === "#") { const v = parseInt(c.slice(1), 16); return [(v >> 16 & 255) / 255, (v >> 8 & 255) / 255, (v & 255) / 255]; }
  return (c.match(/[\d.]+/g) || [0, 0, 0]).slice(0, 3).map(v => v / 255);
}

// ------------------------------------------------------------------ when to draw

let running = false, last = 0, tasks = new Set();
function wake() { if (!running) { running = true; last = performance.now(); requestAnimationFrame(frame); } }

function frame(now) {
  const dt = Math.min(0.05, (now - last) / 1000);
  last = now;
  let busy = false;
  for (const t of [...tasks]) if (t(dt, now) === false) tasks.delete(t); else busy = true;
  if (stale) read();
  if (Glass.ready) {
    for (const el of document.querySelectorAll("[data-glass]")) {
      const r = el.getBoundingClientRect();
      const p = piece(el);
      if (el.offsetParent === null && getComputedStyle(el).display === "none" || r.bottom < -40 || r.top > innerHeight + 40 || !r.width) { p.dirty = true; continue; }
      const want = p.inside ? 1 : 0;
      if (Math.abs(want - p.cursor) > 0.004) { p.cursor += (want - p.cursor) * Math.min(1, dt * 9); p.dirty = busy = true; } else p.cursor = want;
      if (p.ripple >= 0) { if (now - p.ripple > 1400) p.ripple = -1; p.dirty = busy = true; }
      // Where it is over the page decides what it shows; one that scrolls along needs no new picture.
      const key = `${Math.round((r.left + scrollX) * 4)},${Math.round((r.top + scrollY) * 4)},${r.width | 0},${r.height | 0},${p.inside ? p.mx | 0 : 0},${p.inside ? p.my | 0 : 0}`;
      if (key !== p.key) { p.key = key; p.dirty = true; }
      if (p.dirty) { p.dirty = false; draw(p, now); }
    }
  }
  if (busy) requestAnimationFrame(frame); else running = false;
}

const Glass = {
  ready: false, look,
  start() { this.ready = start(); document.documentElement.classList.toggle("no-glass", !this.ready); this.changed(); return this.ready; },
  /** The page has changed: read it again and redraw all the glass. */
  changed() { stale = true; for (const p of pieces.values()) p.dirty = true; wake(); },
  /** Only the pictures behind have changed (a canvas was repainted). */
  repaint(near) { for (const p of pieces.values()) if (!near || p.fixed || near.contains(p.el)) p.dirty = true; wake(); },
  album(c) { album = c; this.repaint(); },
  glows(el, g) { const p = piece(el); p.glows = g; p.dirty = true; wake(); },
  /** Runs every frame until it returns false. */
  run(t) { tasks.add(t); wake(); return () => tasks.delete(t); },
  piece, wake, rgb,
};
addEventListener("scroll", wake, { passive: true });
addEventListener("resize", () => Glass.changed());
window.Glass = Glass;
})();
