// Glass.hlsl - entry points for drawing one glass panel. The optics live in
// GlassCore.hlsli, which the browser preview shares.

cbuffer GlassParams : register(b0)
{
    float2 WindowSize;     // window size in px
    float2 CaptureOrigin;  // where the window's top-left corner sits in Backdrop, in px
    float2 CaptureSize;    // Backdrop size in px
    float2 GlassCenter;    // centre of the glass, in window px
    float2 GlassHalfSize;  // half the glass size, in px
    float  CornerRadius;   // px
    float  Bevel;          // width of the rounded edge, in px
    float  Thickness;      // glass thickness, in px
    float  Ior;            // index of refraction
    float  Refraction;     // multiplier on the physical refraction
    float  Dispersion;     // 0..1
    float  Frost;          // blur, as a mip level
    float  Scale;          // DPI scale
    float  Tint;           // 0..1, lift toward white
    float  Saturation;     // 1 = unchanged
    float  Reflection;     // strength of the environment reflection
    float  Specular;       // strength of the glint
    float  ShadowAlpha;
    float  ShadowRadius;   // px
    float2 LightDir;       // screen-space direction toward the light (y points down)
    float  Opacity;        // fades the whole panel
    float  Sheen;          // soft gloss across the top of the glass
    float3 TintColor;      // colour the body leans toward (Tint says how far)
    float  RimLight;       // bright line just inside the edge, on the lit and far sides
    float2 Cursor;         // the mouse, in window px
    float  CursorRadius;   // size of the lens under the mouse, px
    float  CursorAmount;   // 0..1, fades the lens and its light in and out
    float2 RippleAt;       // where the last click landed, window px
    float  RippleAge;      // seconds since that click (negative: no ripple)
    float  GlowCount;      // how many of the glows below are in use
    float4 Glow[16];       // xy: centre (px), z: radius (px), w: strength
    float4 GlowColor[16];  // rgb: the colour an icon spills into the glass
    float  BumpCount;      // how many of the shapes below are in use
    float3 BumpPad;
    float4 BumpRect[48];   // xy: centre (px), zw: half size (px)
    float4 BumpShape[48];  // x: corner radius (px), y: lift (negative: a well), z: edge width (px), w: tint amount
    float4 BumpTint[48];   // rgb: colour of the glass in the shape
};

Texture2D    Backdrop      : register(t0);
SamplerState LinearSampler : register(s0);

float3 BackdropAt(float2 uv, float lod)
{
    return Backdrop.SampleLevel(LinearSampler, uv, lod).rgb;
}

#include "GlassCore.hlsli"

struct VSOut
{
    float4 Pos : SV_Position;
};

// One triangle that covers the whole window. No vertex buffer is needed.
VSOut VSMain(uint id : SV_VertexID)
{
    VSOut o;
    float2 uv = float2((id << 1) & 2, id & 2);
    o.Pos = float4(uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
    return o;
}

float4 PSMain(VSOut input) : SV_Target
{
    return GlassPixel(input.Pos.xy);
}
